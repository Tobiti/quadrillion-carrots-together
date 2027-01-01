namespace Qcmp;

/// <summary>
/// Another player's body. The game is first person and has no player model (only tool viewmodels under
/// Player/Body/PlayerCamera/Hands), so this is a farm animal (AvatarModel; a plain figure of primitives if that fails),
/// one rigid mesh per pivot, animated procedurally (AvatarPose) from the synced state (walk/sprint cycle, crouch, jump
/// pose, head pitch, digging) and by emotes, holding a copy of the game's own mesh for the tool that player has selected,
/// turned as it is in their first-person view.
/// </summary>
internal sealed unsafe partial class RemoteAvatar
{
    private const string Core = "UnityEngine.CoreModule";

    private nint _rootHandle;
    // The game's garbage collector doesn't look in here, and drops a Transform's managed object when nothing it sees uses
    // it. So _kept has a gchandle of each of these, or _model for the joints of an animal. It never moves an object: the
    // pointers stay good without asking the handle every frame.
    private readonly List<nint> _kept = new();
    private nint _root, _body, _head, _armL, _armR, _legL, _legR, _view, _torso, _grip, _tail;
    private nint _earL, _earR, _skirt, _openEyes, _happyEyes, _sadEyes; // only the animals have these; _skirt: some
    private nint _toolHandle; // gchandle of the cloned tool holder
    public int Tool = -1;     // what _toolHandle shows (-1 = nothing built yet; 254 is the propeller)
    public int ToolParts;
    public nint ToolObject => Il2Cpp.Target(_toolHandle);
    private bool _toolHidden;
    public bool ToolHidden => _toolHidden;
    private bool _figure;     // the plain figure, not an animal
    private AvatarModel? _model;
    private int _layer;
    private static bool _modelsBroken;

    public Vec3 Pos;
    public bool Placed;
    public float Speed;       // smoothed horizontal speed, m/s
    private readonly AvatarMover _mover = new();
    public string Pose = "idle";

    // ---------------------------------------------------------------- building

    private static nint _skin, _dark, _orange, _pants;
    private static readonly Dictionary<int, nint> ShirtMats = new();

    private static nint Mat(ref nint cache, Unity.Color c)
    {
        if (cache == 0) cache = Il2Cpp.Pin(Unity.MakeMaterial(c));
        return Il2Cpp.Target(cache);
    }

    /// <summary>For a pointer that is used for as long as this avatar is there.</summary>
    private nint Keep(nint obj)
    {
        _kept.Add(Il2Cpp.Pin(obj));
        return obj;
    }

    private nint Pivot(string name, nint parent, Vec3 local)
    {
        var t = Keep(Unity.GameObjectTransform(Unity.NewGameObject(name)));
        Unity.SetParent(t, parent, false);
        Unity.SetLocalPosition(t, local);
        return t;
    }

    private nint Part(Unity.Primitive kind, string name, nint parent, Vec3 local, Vec3 scale, nint mat)
    {
        var go = Unity.CreatePrimitive(kind, name);
        var t = Unity.GameObjectTransform(go);
        Unity.SetParent(t, parent, false);
        Unity.SetLocalPosition(t, local);
        Unity.SetLocalScale(t, scale);
        if (mat != 0) Unity.SetMaterial(go, mat);
        int layer = _layer;
        if (layer != 0) Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "GameObject"), "set_layer", 1), go, (nint)(&layer));
        return t;
    }

    public Look Look { get; private set; }
    public long DressedMs { get; private set; }
    private bool _hidden;

    /// <summary>Out of sight for a moment, but kept as it is.</summary>
    public void SetHidden(bool hidden)
    {
        if (hidden == _hidden) return;
        _hidden = hidden;
        Unity.SetActive(Il2Cpp.Target(_rootHandle), !hidden);
    }

    /// <summary>
    /// Dresses a live avatar otherwise, at once; its pose, emote, held tool and name stay. The look may come from another
    /// player: anything unknown in it is shown as its default.
    /// </summary>
    public void SetLook(Look look)
    {
        look = look.Clamp();
        var was = Look;
        if (look == was) return;
        Look = look;
        DressedMs = Environment.TickCount64;
        if (_figure || !Alive) return;
        try
        {
            if (look.Model != was.Model)
            {
                var tool = _toolHandle != 0 ? Unity.GameObjectTransform(Il2Cpp.Target(_toolHandle)) : 0;
                if (tool != 0) Unity.SetParent(tool, _root, false); // out of the hand that goes away
                Unity.Destroy(Unity.ComponentGameObject(_body));
                BuildBody();
                if (tool != 0) Unity.SetParent(tool, _grip, false);
                Apply(_pose, _emote != 0 || _blend < 1);
                return;
            }
            _model!.Paint(look, PlayerColors.For(_id));
            _model.Dress(look);
        }
        catch (Exception e) { Log.Error("avatar look", e); }
    }

    public static RemoteAvatar Create(byte id, Look look = default)
    {
        var a = Make(id, look, 0);
        try { a.BuildTag(); }
        catch (Exception e) { _tagBroken = true; Log.Error("avatar name tag (names hidden)", e); }
        MapMarks.Add(id, a.Object);
        Log.Info($"spawned avatar for player {id}");
        return a;
    }

    /// <summary>The body alone, without a name tag. A layer other than 0 is for a preview.</summary>
    public static RemoteAvatar Make(byte id, Look look, int layer)
    {
        var rootGo = Unity.NewGameObject(layer == 0 ? $"QCMP_Player_{id}" : "QCMP_Preview");
        var a = new RemoteAvatar { _rootHandle = Il2Cpp.Pin(rootGo), _id = id, _layer = layer, Look = look.Clamp() };
        a._root = a.Keep(Unity.GameObjectTransform(rootGo));
        a.BuildBody();
        return a;
    }

    private void BuildBody()
    {
        (_eyesShown, _skirtShown) = (0, 1);
        if (!_modelsBroken)
        {
            _model ??= new AvatarModel(_layer);
            try
            {
                _model.Build(Look, PlayerColors.For(_id), _root);
                var joints = _model.Joints;
                (_body, _head, _view, _tail) = (joints["Body"], joints["Head"], joints["View"], joints["Tail"]);
                (_armL, _armR, _legL, _legR, _grip) = (joints["ArmL"], joints["ArmR"], joints["LegL"], joints["LegR"], joints["Grip"]);
                (_earL, _earR, _skirt) = (joints["EarL"], joints["EarR"], joints.GetValueOrDefault("Skirt"));
                (_openEyes, _happyEyes, _sadEyes) = (joints["Eyes"], joints["HappyEyes"], joints["SadEyes"]);
                foreach (var t in new[] { _happyEyes, _sadEyes }) Show(t, false);
                return;
            }
            catch (Exception e)
            {
                _modelsBroken = _layer == 0; // a preview that fails in the main menu says nothing about the game
                if (_model.Joints.TryGetValue("Body", out var half) && Unity.Alive(half)) Unity.Destroy(Unity.ComponentGameObject(half));
                _model.Destroy();
                _model = null;
                Log.Error("avatar model (using the plain figure)", e);
            }
        }
        _figure = true;
        BuildFigure();
    }

    private static void Show(nint transform, bool shown) => Unity.SetActive(Unity.ComponentGameObject(transform), shown);

    /// <summary>The plain figure, from Unity's own primitives.</summary>
    private void BuildFigure()
    {
        var a = this;
        byte id = _id;
        nint skin = 0, dark = 0, orange = 0, pants = 0, shirt = 0;
        try
        {
            skin = Mat(ref _skin, new Unity.Color(1f, 0.8f, 0.62f));
            dark = Mat(ref _dark, new Unity.Color(0.08f, 0.08f, 0.1f));
            orange = Mat(ref _orange, new Unity.Color(1f, 0.5f, 0.08f));
            pants = Mat(ref _pants, new Unity.Color(0.22f, 0.27f, 0.4f));
            int ci = PlayerColors.Index(id);
            if (!ShirtMats.TryGetValue(ci, out var sh)) ShirtMats[ci] = sh = Il2Cpp.Pin(Unity.MakeMaterial(PlayerColors.For(id)));
            shirt = Il2Cpp.Target(sh);
        }
        catch (Exception e) { Log.Error("avatar materials", e); }

        // Feet at the root; about 1.8 m tall like the player's capsule.
        a._body = Pivot("Body", a._root, new Vec3(0, 0, 0));
        a._legL = Pivot("LegL", a._body, new Vec3(-0.12f, 0.86f, 0));
        a._legR = Pivot("LegR", a._body, new Vec3(0.12f, 0.86f, 0));
        foreach (var leg in new[] { a._legL, a._legR })
        {
            Part(Unity.Primitive.Capsule, "Leg", leg, new Vec3(0, -0.42f, 0), new Vec3(0.2f, 0.43f, 0.2f), pants);
            Part(Unity.Primitive.Cube, "Shoe", leg, new Vec3(0, -0.82f, 0.05f), new Vec3(0.18f, 0.08f, 0.3f), dark);
        }
        a._torso = Keep(Part(Unity.Primitive.Capsule, "Torso", a._body, new Vec3(0, 1.2f, 0), new Vec3(0.5f, 0.38f, 0.32f), shirt));
        a._armL = Pivot("ArmL", a._body, new Vec3(-0.31f, 1.46f, 0));
        a._armR = Pivot("ArmR", a._body, new Vec3(0.31f, 1.46f, 0));
        foreach (var arm in new[] { a._armL, a._armR })
        {
            Part(Unity.Primitive.Capsule, "Sleeve", arm, new Vec3(0, -0.2f, 0), new Vec3(0.15f, 0.21f, 0.15f), shirt);
            Part(Unity.Primitive.Sphere, "Hand", arm, new Vec3(0, -0.52f, 0), new Vec3(0.12f, 0.12f, 0.12f), skin);
            Part(Unity.Primitive.Capsule, "Forearm", arm, new Vec3(0, -0.42f, 0), new Vec3(0.12f, 0.12f, 0.12f), skin);
        }
        a._grip = Pivot("Grip", a._armR, new Vec3(0, -0.55f, 0));
        a._head = Pivot("Head", a._body, new Vec3(0, 1.6f, 0));
        Part(Unity.Primitive.Sphere, "Skull", a._head, new Vec3(0, 0.14f, 0), new Vec3(0.34f, 0.36f, 0.34f), skin);
        Part(Unity.Primitive.Sphere, "EyeL", a._head, new Vec3(-0.07f, 0.17f, 0.155f), new Vec3(0.055f, 0.07f, 0.04f), dark);
        Part(Unity.Primitive.Sphere, "EyeR", a._head, new Vec3(0.07f, 0.17f, 0.155f), new Vec3(0.055f, 0.07f, 0.04f), dark);
        // A carrot nose: the game is about carrots, and it shows which way they face.
        Rotate(Part(Unity.Primitive.Capsule, "Nose", a._head, new Vec3(0, 0.11f, 0.2f), new Vec3(0.05f, 0.06f, 0.05f), orange), 90, 0, 0);
        // A cap in the player's colour.
        Part(Unity.Primitive.Sphere, "Cap", a._head, new Vec3(0, 0.25f, -0.01f), new Vec3(0.36f, 0.2f, 0.36f), shirt);
        Part(Unity.Primitive.Cube, "Brim", a._head, new Vec3(0, 0.26f, 0.17f), new Vec3(0.3f, 0.03f, 0.16f), shirt);
        // Where that player's first-person camera is: the held tool is posed relative to it.
        a._view = Pivot("View", a._head, new Vec3(0, 0.12f, 0));
    }

    private static nint Rotate(nint t, float x, float y, float z)
    {
        Unity.SetLocalRotation(t, Unity.Euler(x, y, z));
        return t;
    }

    public nint Object => Il2Cpp.Target(_rootHandle);
    public bool Alive => Unity.Alive(Il2Cpp.Target(_rootHandle));

    public void Destroy()
    {
        var go = Il2Cpp.Target(_rootHandle);
        if (Unity.Alive(go)) Unity.Destroy(go);
        _model?.Destroy();
        _model = null;
        Il2Cpp.Free(_rootHandle);
        Il2Cpp.Free(_toolHandle);
        _rootHandle = _toolHandle = 0;
        DropWhirl();
        foreach (var handle in _kept) Il2Cpp.Free(handle);
        _kept.Clear();
    }

    // ---------------------------------------------------------------- name above the head

    private float TagHeight => _figure ? 2.2f : _model!.Height + 0.25f / _scale; // above the feet: a little over the ears, or the cap
    private byte _id;
    private nint _tag, _tagText;            // the tag's transform and its TextMeshPro
    private string _tagName = "";
    private static bool _tagBroken;
    private bool _tagShown = true;          // name_tags
    /// <summary>The name shown above the head ("" if the tag couldn't be made).</summary>
    public string TagText => _tagText != 0 && !_tagBroken && _tagShown ? _tagName : "";
    private static nint _tmp3dClass, _tmpSetText, _tmpSetSize, _tmpSetAlign, _tmpSetFont, _tmpSetWrap, _tmpSetStyle, _tmpSetOutline;

    private static void InitTag()
    {
        const string asm = "Unity.TextMeshPro";
        var text = Il2Cpp.Class(asm, "TMPro", "TMP_Text");
        _tmpSetText = Il2Cpp.Method(text, "set_text", 1);
        _tmpSetSize = Il2Cpp.Method(text, "set_fontSize", 1);
        _tmpSetAlign = Il2Cpp.Method(text, "set_alignment", 1);
        _tmpSetFont = Il2Cpp.Method(text, "set_font", 1);
        _tmpSetWrap = Il2Cpp.Method(text, "set_textWrappingMode", 1);
        _tmpSetStyle = Il2Cpp.Method(text, "set_fontStyle", 1);
        _tmpSetOutline = Il2Cpp.Method(text, "set_outlineWidth", 1);
        _tmp3dClass = Il2Cpp.Class(asm, "TMPro", "TextMeshPro"); // the world-space one (not the UI one)
    }

    private void BuildTag()
    {
        if (_tagBroken) return;
        if (_tmp3dClass == 0) InitTag();
        var go = Unity.NewGameObject("NameTag");
        var t = Unity.GameObjectTransform(go);
        Unity.SetParent(t, _root, false);
        Unity.SetLocalPosition(t, new Vec3(0, TagHeight, 0));
        var tmp = Unity.AddComponent(go, _tmp3dClass);
        _tag = Keep(Unity.GameObjectTransform(go)); // TextMeshPro swaps in a RectTransform
        var font = Menu.TextFont();
        if (font != 0) Il2Cpp.Invoke(_tmpSetFont, tmp, font);
        float size = 2.4f;    // about a quarter of a metre tall
        Il2Cpp.Invoke(_tmpSetSize, tmp, (nint)(&size));
        int align = 514;      // Center
        Il2Cpp.Invoke(_tmpSetAlign, tmp, (nint)(&align));
        int wrap = 0;         // NoWrap
        Il2Cpp.Invoke(_tmpSetWrap, tmp, (nint)(&wrap));
        int bold = 1;
        Il2Cpp.Invoke(_tmpSetStyle, tmp, (nint)(&bold));
        try { float outline = 0.25f; Il2Cpp.Invoke(_tmpSetOutline, tmp, (nint)(&outline)); } // dark rim: readable on sky and grass
        catch (Exception e) { Log.Error("avatar name tag outline", e); }
        _tagText = Keep(tmp);
    }

    /// <summary>Every frame after Update: shows the player's name in their colour, turned to face our camera.</summary>
    public void UpdateTag(string name, nint camera)
    {
        if (_tagBroken || _tagText == 0) return;
        try
        {
            if (Tweaks.NameTags != _tagShown) Unity.SetActive(Unity.ComponentGameObject(_tagText), _tagShown = Tweaks.NameTags);
            if (!_tagShown) return;
            if (name != _tagName)
            {
                _tagName = name;
                var shown = name.Length > 0 ? name : Trf($"Player {_id}");
                Il2Cpp.Invoke(Il2Cpp.Virtual(_tagText, _tmpSetText), _tagText,
                    Il2Cpp.NewString($"<color={PlayerColors.Hex(_id)}>{Menu.Plain(shown)}</color>"));
            }
            // Comes down with a crouch, or an emote that sits or bows, but doesn't bob along with each step.
            float drop = (_figure ? AvatarPose.FigureCrouchDrop : AvatarPose.CrouchDrop) * _mover.Crouch;
            Unity.SetLocalPosition(_tag, new Vec3(0, TagHeight - drop + Math.Min(0, _pose.At.Y + drop + 0.1f), 0));
            if (camera == 0) return;
            Unity.SetRotation(_tag, Unity.GetRotation(camera)); // face the screen
            // Grow with distance so a far away name can still be read.
            float k = Math.Clamp(Unity.GetPosition(camera).DistanceTo(Unity.GetPosition(_tag)) / 12f, 1f, 6f);
            k /= _scale;
            Unity.SetLocalScale(_tag, new Vec3(k, k, k));
        }
        catch (Exception e)
        {
            _tagBroken = true;
            Log.Error("avatar name tag (names hidden)", e);
        }
    }

    // ---------------------------------------------------------------- tool copy

    private static nint _toolSelectorClass, _selectorAll, _toolGetType, _meshRendererClass, _meshFilterClass, _smrClass,
        _rendererClass, _getSharedMaterials, _setSharedMaterials, _mfGetMesh, _mfSetMesh, _smrGetMesh;

    private static void InitTools()
    {
        if (_toolSelectorClass != 0) return;
        _toolSelectorClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "ToolSelector");
        _selectorAll = Il2Cpp.Method(_toolSelectorClass, "get_All", 0);
        _toolGetType = Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "Tool"), "get_Type", 0);
        _meshRendererClass = Il2Cpp.Class(Core, "UnityEngine", "MeshRenderer");
        _meshFilterClass = Il2Cpp.Class(Core, "UnityEngine", "MeshFilter");
        _smrClass = Il2Cpp.Class(Core, "UnityEngine", "SkinnedMeshRenderer");
        _rendererClass = Il2Cpp.Class(Core, "UnityEngine", "Renderer");
        _getSharedMaterials = Il2Cpp.Method(_rendererClass, "get_sharedMaterials", 0);
        _setSharedMaterials = Il2Cpp.Method(_rendererClass, "set_sharedMaterials", 1);
        _mfGetMesh = Il2Cpp.Method(_meshFilterClass, "get_sharedMesh", 0);
        _mfSetMesh = Il2Cpp.Method(_meshFilterClass, "set_sharedMesh", 1);
        _smrGetMesh = Il2Cpp.Method(_smrClass, "get_sharedMesh", 0);
    }

    private static IEnumerable<nint> ComponentsInChildren(nint go, nint klass) =>
        Il2Cpp.HeldItems(Probe.GetComponents(go, Il2Cpp.TypeObject(klass), recursive: true));

    /// <summary>
    /// Copy the meshes of the local player's tool of this type (renderers only, no game scripts), keeping their
    /// pose relative to the first-person camera, and hang them on this avatar's View node.
    /// </summary>
    private void SetTool(byte type, nint localPlayer)
    {
        Il2Cpp.Free(_toolHandle);
        _toolHandle = 0;
        _toolHidden = false;
        DropWhirl();
        var old = Unity.Find(_grip, "Tool");
        if (old != 0) Unity.Destroy(Unity.ComponentGameObject(old));
        Tool = type;
        ToolParts = 0;
        if (type == 255 || localPlayer == 0) return;
        InitTools();
        nint sourceGo, cam;
        if (type == Sync.ToolPropeller)
        {
            // Carrying a propeller: copy a robot's mounted one, posed as it is on the robot.
            sourceGo = Sync.PropellerModel();
            if (sourceGo == 0) return;
            cam = Unity.GameObjectTransform(sourceGo);
        }
        else
        {
            var selector = Unity.GetComponent(Unity.ComponentGameObject(localPlayer), _toolSelectorClass);
            if (selector == 0) return;
            var tool = Il2Cpp.ListItems(Il2Cpp.Invoke(_selectorAll, selector))
                .FirstOrDefault(t => t != 0 && Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_toolGetType, t)) == type);
            cam = Unity.Find(Unity.ComponentTransform(localPlayer), "Body/PlayerCamera");
            if (tool == 0 || cam == 0) return;
            sourceGo = Unity.ComponentGameObject(tool);
        }

        var holderGo = Unity.NewGameObject("Tool");
        var holder = Unity.GameObjectTransform(holderGo);
        Unity.SetParent(holder, cam, false);
        var renderers = ComponentsInChildren(sourceGo, _meshRendererClass)
            .Concat(ComponentsInChildren(sourceGo, _smrClass));
        foreach (var r in renderers)
        {
            if (r == 0) continue;
            var rGo = Unity.ComponentGameObject(r);
            bool skinned = Il2Cpp.IsSubclass(Il2Cpp.ObjectClass(r), _smrClass);
            nint mesh;
            if (skinned) mesh = Il2Cpp.Invoke(_smrGetMesh, r);
            else
            {
                var mf = Unity.GetComponent(rGo, _meshFilterClass);
                mesh = mf != 0 ? Il2Cpp.Invoke(_mfGetMesh, mf) : 0;
            }
            if (mesh == 0) continue;
            var part = Unity.NewGameObject("Part");
            var pt = Unity.GameObjectTransform(part);
            Unity.SetParent(pt, Unity.ComponentTransform(r), false);
            Unity.SetParent(pt, holder, true);
            part = ForMesh(rGo, part);
            Il2Cpp.Invoke(_mfSetMesh, Unity.AddComponent(part, _meshFilterClass), mesh);
            Il2Cpp.Invoke(_setSharedMaterials, Unity.AddComponent(part, _meshRendererClass), Il2Cpp.Invoke(_getSharedMaterials, r));
            ToolParts++;
        }
        // Centre the copy on the right hand (it was posed around the camera), keeping its camera-relative
        // orientation: the hand node cancels the arm's raise so the tool points where the player looks.
        if (ToolParts > 0)
        {
            if (type == 2) AddWhirl(holder); // the vacuum. It moves with the parts, but doesn't count for where the middle is
            int n = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Transform"), "get_childCount", 0), holder));
            var getChild = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Transform"), "GetChild", 1);
            var getLocal = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Transform"), "get_localPosition", 0);
            float cx = 0, cy = 0, cz = 0;
            for (int i = 0; i < ToolParts; i++)
            {
                var ct = Il2Cpp.Invoke(getChild, holder, (nint)(&i));
                var lp = Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(getLocal, ct));
                cx += lp.X; cy += lp.Y; cz += lp.Z;
            }
            cx /= ToolParts; cy /= ToolParts; cz /= ToolParts;
            for (int i = 0; i < n; i++)
            {
                var ct = Il2Cpp.Invoke(getChild, holder, (nint)(&i));
                var lp = Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(getLocal, ct));
                Unity.SetLocalPosition(ct, new Vec3(lp.X - cx, lp.Y - cy, lp.Z - cz + 0.15f));
            }
            Sync.CopyMuzzle(sourceGo, holder, new Vec3(-cx, -cy, 0.15f - cz));
        }
        Unity.SetParent(holder, _grip, false);
        Unity.SetLocalScale(holder, new Vec3(1 / _scale, 1 / _scale, 1 / _scale)); // as big as it is for its player
        _toolHandle = Il2Cpp.Pin(holderGo);
        Log.Info($"avatar tool {type}: {ToolParts} mesh parts");
    }

    // ---------------------------------------------------------------- emotes

    private byte _emote;        // 0 = none
    private float _emoteTime;
    private AvatarPose _pose = new() { Skirt = 1 }; // as last shown
    private Vec3 _ground; // smoothed: how far the body is moved onto it, and the left and the right foot above that
    private readonly AvatarSway _sway = new();
    private AvatarPose.Kept _turned; // the arms, to keep clear of the clothes
    private AvatarPose _from;   // what an emote starting or ending blends away from
    private float _blend = 1;   // 0 = still _from, 1 = done
    private const float BlendSeconds = 0.2f;

    private int _eyesShown;     // AvatarPose.Eyes
    private float _skirtShown;

    /// <summary>The emote being played, 0 = none.</summary>
    public byte Emote => _emote;

    /// <summary>Whether an emote goes on until stopped (dance, sit, sad) rather than playing once.</summary>
    public static bool EmoteLoops(byte id) => AvatarPose.Loops(id);

    /// <summary>
    /// 1 wave, 2 dance, 3 clap, 4 laugh, 5 sit, 6 sad, 7 thumbs up, 8 high five, 9 pat someone's head, 10 hug, 11 give
    /// something, 12 being patted; 0 stops; anything else is ignored. 8, 9 with 12, and 10 are made for two avatars 1.2 m
    /// apart at the size they are made (1.7 m in the game), face to face, started together. Walking or jumping ends the ones that loop.
    /// </summary>
    public void PlayEmote(byte id)
    {
        if (id == 0) StopEmote();
        else if (AvatarPose.Known(id)) SwitchEmote(id);
    }

    public void StopEmote()
    {
        if (_emote != 0) SwitchEmote(0);
    }

    private void SwitchEmote(byte id)
    {
        (_emote, _emoteTime, _from, _blend) = (id, 0, _pose, 0);
    }

    // ---------------------------------------------------------------- animation

    private static void Turn(nint t, Vec3 euler) => Unity.SetLocalRotation(t, Unity.Euler(euler.X, euler.Y, euler.Z));

    public void Update(in PlayerState s, float dt, nint localPlayer)
    {
        var target = s.Pos;
        Pos = Placed && Pos.DistanceTo(target) < 20f ? Vec3.Lerp(Pos, target, Math.Min(1f, dt * 12f)) : target;
        Placed = true;
        var f = (Mod.StateFlags)s.Flags;
        bool airborne = (f & Mod.StateFlags.Airborne) != 0;
        if (_layer == 0 && !_figure && _scale == 1) Unity.SetLocalScale(_root, new Vec3(_scale = OwnBody.StandingEye / EyeHeight, _scale, _scale));
        var (under, footL, footR) = Ground(s.Yaw, airborne, dt);
        Unity.SetPosition(_root, new Vec3(Pos.X, Pos.Y + under, Pos.Z));
        Unity.SetRotation(_root, Unity.Euler(0, s.Yaw, 0));
        if (s.Tool != Tool)
        {
            try { SetTool(s.Tool, localPlayer); }
            catch (Exception e) { Log.Error("avatar tool", e); Tool = s.Tool; }
        }
        var motion = _mover.Step(Pos, s.Yaw, airborne, (f & Mod.StateFlags.Crouched) != 0, (f & Mod.StateFlags.UsingTool) != 0, _emote != 0, _scale, dt, Swing);
        Speed = _mover.Speed;
        (motion.Pitch, motion.Tool, motion.Holding, motion.Figure) = (s.Pitch, s.Tool, Tool is not (-1 or 255 or 0) && ToolParts > 0, _figure);
        var pose = AvatarPose.Moving(motion);
        bool emoting = Emoting(ref pose, f, dt);
        (pose.FootL, pose.FootR) = (pose.FootL + footL / _scale, pose.FootR + footR / _scale);
        if (!_figure && _model != null)
        {
            _sway.Step(ref pose, _model.Shape, new Vec3(Pos.X, Pos.Y + under, Pos.Z), s.Yaw, _scale, dt);
            pose.KeepClear(_model.Shape, ref _turned, dt);
        }
        else pose.Stiffen();
        _pose = pose;
        Apply(pose, emoting);

        Pose = _emote != 0 ? "emote" : (f & Mod.StateFlags.Airborne) != 0 ? "air" : _mover.Use > 0.5f ? "use" : _mover.Crouch > 0.5f ? "crouch"
            : Speed > 6 ? "sprint" : Speed > 0.5f ? "walk" : "idle";
    }

    /// <summary>
    /// The ground under each foot. A player's position can be a hand above it: the game's capsule rests on the edge of
    /// something, or on a slope. Returns how far to move the body, and how much higher than that each foot stands.
    /// </summary>
    private (float Body, float L, float R) Ground(float yaw, bool airborne, float dt)
    {
        const float above = 0.12f, below = 0.45f;
        float l = 0, r = 0;
        if (_layer == 0 && !airborne) // the preview stands on nothing
        {
            var (sin, cos) = MathF.SinCos(yaw * (MathF.PI / 180f));
            float hip = AvatarPose.Hip.X * _scale, x = hip * cos, z = -hip * sin;
            float? At(float side) => Unity.GroundBelow(new Vec3(Pos.X + x * side, Pos.Y + above, Pos.Z + z * side), above + below) - Pos.Y;
            float? left = At(-1), right = At(1);
            (l, r) = (left ?? right ?? 0, right ?? left ?? 0); // over an edge, both on the side that has ground
        }
        float low = Math.Max(Math.Min(l, r), Math.Max(l, r) - 0.15f);
        float k = dt > 0 ? Math.Min(1, dt * 14f) : 1;
        _ground = new Vec3(_ground.X + (low - _ground.X) * k, _ground.Y + (Math.Max(0, l - low) - _ground.Y) * k, _ground.Z + (Math.Max(0, r - low) - _ground.Z) * k);
        return (_ground.X, _ground.Y, _ground.Z);
    }

    /// <summary>Goes on with the emote being played, or the change from one, and puts it on the pose. False without any.</summary>
    private bool Emoting(ref AvatarPose pose, Mod.StateFlags f, float dt)
    {
        if (_emote != 0)
        {
            _emoteTime += dt;
            // The first moments don't count: the last steps before standing still are still being smoothed out.
            bool moved = _emoteTime > 0.4f && (Speed > 0.5f || (f & Mod.StateFlags.Airborne) != 0);
            if (AvatarPose.Loops(_emote) ? moved : _emoteTime >= AvatarPose.Seconds(_emote)) StopEmote();
        }
        if (_emote == 0 && _blend >= 1) return false;
        if (_emote != 0) pose = pose.With(_emote, _emoteTime, _model?.Crown ?? 0.55f, _figure);
        _blend = Math.Min(1, _blend + dt / BlendSeconds);
        pose = AvatarPose.Blend(_from, pose, _blend * _blend * (3 - 2 * _blend));
        return true;
    }

    private void Apply(in AvatarPose pose, bool emoting)
    {
        Unity.SetLocalPosition(_body, pose.At);
        Turn(_body, pose.Body);
        Turn(_legL, pose.LegL);
        Turn(_legR, pose.LegR);
        Turn(_head, pose.Head);
        Turn(_view, pose.View);
        Unity.SetLocalRotation(_armL, pose.ArmL);
        Unity.SetLocalRotation(_armR, pose.ArmR);
        Unity.SetLocalRotation(_grip, pose.Grip());
        bool empty = emoting || Tool == Sync.ToolBoomerang && Sync.HasThrownAll(_id);
        if (_toolHandle != 0 && _toolHidden != empty) Unity.SetActive(Il2Cpp.Target(_toolHandle), !(_toolHidden = empty));
        if (!_figure)
        {
            Turn(_tail, pose.Tail);
            var ((bendL, slideL), (bendR, slideR)) = (AvatarLeg.For(pose.RiseL), AvatarLeg.For(pose.RiseR));
            _model!.BendKnees(bendL, bendR);
            BendElbow(true, pose.ElbowL);
            BendElbow(false, pose.ElbowR);
            Unity.SetLocalPosition(_legL, new Vec3(-AvatarPose.Hip.X, AvatarPose.Hip.Y + slideL, 0));
            Unity.SetLocalPosition(_legR, new Vec3(AvatarPose.Hip.X, AvatarPose.Hip.Y + slideR, 0));
            if (_skirt != 0 && pose.Skirt != _skirtShown) Unity.SetLocalScale(_skirt, new Vec3(pose.SkirtWidth, _skirtShown = pose.Skirt, pose.SkirtWidth));
            Turn(_earL, pose.EarL);
            Turn(_earR, pose.EarR);
            int eyes = AvatarPose.Eyes(_emote);
            if (eyes != _eyesShown)
            {
                _eyesShown = eyes;
                Show(_openEyes, eyes == 0);
                Show(_happyEyes, eyes == 1);
                Show(_sadEyes, eyes == 2);
            }
        }
    }

    private void BendElbow(bool left, float elbow)
    {
        _model!.BendElbow(left, AvatarArm.Step(elbow), _pose.Thumb);
        if (!left) Unity.SetLocalPosition(_grip, AvatarArm.Paw(elbow, false));
    }
}
