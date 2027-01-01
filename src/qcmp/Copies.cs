namespace Qcmp;

/// <summary>
/// What another player has in the air is shown with copies of the game's own things that are only their looks (Shots.cs, Throws.cs). Without
/// scripts, bodies and colliders they can't go off, dig up, hit, push or be told of. One of these has all copies of one thing. A copy that
/// isn't needed any more is kept for the next. What is in the air also needs rays, splashes and sounds: see below. Main thread only.
/// </summary>
/// <param name="name">For the log.</param>
/// <param name="part">A child of it that moves by itself, "" if none does.</param>
internal sealed unsafe class Copies(string name, string part = "")
{
    /// <summary>All but the last are gchandles; 0: it has none of these. Sound: one that goes on as long as it is there. Volume: how loud that is.</summary>
    private readonly record struct Body(nint Object, nint Transform, nint Trail, nint Part, nint Sound, float Volume);

    private nint _prefab, _root, _workshop; // gchandles
    private readonly List<Body> _bodies = new();
    private readonly Stack<int> _idle = new();

    /// <summary>The layers that the real one touches.</summary>
    public int Solid { get; private set; }
    public int Made => _bodies.Count;

    /// <summary>Start was called in this scene.</summary>
    public bool Ready => Unity.Alive(Il2Cpp.Target(_root));

    public nint Object(int body) => Il2Cpp.Target(_bodies[body].Object);
    public nint Transform(int body) => Il2Cpp.Target(_bodies[body].Transform);
    public nint Part(int body) => Il2Cpp.Target(_bodies[body].Part);

    /// <summary>What to copy, and a place for the copies.</summary>
    public void Start(nint prefab)
    {
        Forget();
        if (!Unity.Alive(prefab)) throw new InvalidOperationException($"the game has no {name} to copy");
        _prefab = Il2Cpp.Pin(prefab);
        int layer = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_getLayer, prefab));
        Solid = 0;
        for (int other = 0; other < 32; other++)
            if (!Il2Cpp.Flag(_layersIgnore, 0, (nint)(&layer), (nint)(&other))) Solid |= 1 << other;
        var root = Unity.NewGameObject($"QCMP_{name}");
        var workshop = Unity.NewGameObject("Workshop"); // nothing awakes in here
        Unity.SetActive(workshop, false);
        Unity.SetParent(Unity.GameObjectTransform(workshop), Unity.GameObjectTransform(root), false);
        (_root, _workshop) = (Il2Cpp.Pin(root), Il2Cpp.Pin(workshop));
    }

    /// <summary>One more is seen from now on.</summary>
    public int Take(Vec3 at, Quat turn)
    {
        if (!_idle.TryPop(out int body)) body = Make();
        Unity.SetPosition(Transform(body), at);
        Unity.SetRotation(Transform(body), turn);
        Unity.SetActive(Object(body), true);
        if (_bodies[body].Trail != 0) Il2Cpp.Invoke(_trailClear, Il2Cpp.Target(_bodies[body].Trail)); // or it comes from where this one was before
        return body;
    }

    public void Put(int body)
    {
        _idle.Push(body);
        if (Object(body) is var go && Unity.Alive(go)) Unity.SetActive(go, false);
    }

    public void Forget()
    {
        if (Il2Cpp.Target(_root) is var root && Unity.Alive(root)) Unity.Destroy(root);
        foreach (var b in _bodies)
            foreach (var handle in new[] { b.Object, b.Transform, b.Trail, b.Part, b.Sound }) Il2Cpp.Free(handle);
        foreach (var handle in new[] { _prefab, _root, _workshop }) Il2Cpp.Free(handle);
        (_prefab, _root, _workshop) = (0, 0, 0);
        _bodies.Clear();
        _idle.Clear();
    }

    /// <summary>For a sound that doesn't begin by itself.</summary>
    public void StartSound(int body) { if (Il2Cpp.Target(_bodies[body].Sound) is not 0 and var s) Il2Cpp.Invoke(_soundPlay, s); }

    /// <summary>1: as loud as the game has it.</summary>
    public void SetVolume(int body, float part)
    {
        part *= _bodies[body].Volume;
        if (Il2Cpp.Target(_bodies[body].Sound) is not 0 and var s) Il2Cpp.Invoke(_soundSetVolume, s, (nint)(&part));
    }

    public bool OnlyLooks(int body) => OnlyLooks(Object(body));

    private static bool OnlyLooks(nint go) => !_notForShow.Any(klass => PartsOf(go, klass).Any());

    private int Make()
    {
        byte keepWorld = 0;
        var go = Il2Cpp.Invoke(_cloneInto, 0, Il2Cpp.Target(_prefab), Unity.GameObjectTransform(Il2Cpp.Target(_workshop)), (nint)(&keepWorld));
        foreach (var klass in _notForShow)
            foreach (var one in PartsOf(go, klass)) Il2Cpp.Invoke(_destroyNow, 0, one);
        if (!OnlyLooks(go)) throw new InvalidOperationException($"the copy of a {name} kept more than its looks");
        var trail = PartsOf(go, _trailClass).FirstOrDefault();
        byte on = 1;
        if (trail != 0) Il2Cpp.Invoke(_trailEmits, trail, (nint)(&on)); // its script does that otherwise
        Unity.SetActive(go, false);
        var t = Unity.GameObjectTransform(go);
        Unity.SetParent(t, Unity.GameObjectTransform(Il2Cpp.Target(_root)), false);
        var sound = PartsOf(go, _soundClass).FirstOrDefault();
        float volume = sound == 0 ? 0 : Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_soundVolume, sound));
        _bodies.Add(new(Il2Cpp.Pin(go), Il2Cpp.Pin(t), Pin(trail), Pin(part.Length == 0 ? 0 : Unity.Find(t, part)), Pin(sound), volume));
        return _bodies.Count - 1;
    }

    private static nint Pin(nint o) => o == 0 ? 0 : Il2Cpp.Pin(o);

    private static IEnumerable<nint> PartsOf(nint go, nint klass) => Il2Cpp.HeldItems(Probe.GetComponents(go, Il2Cpp.TypeObject(klass), recursive: true));

    // ---------------------------------------------------------------- what all of them need

    private static nint _clone, _cloneInto, _destroyNow, _setName, _getLocalPosition, _getParent, _getLayer, _layersIgnore, _trailClass, _trailClear, _trailEmits,
        _soundClass, _soundPlay, _soundVolume, _soundSetVolume, _getWorld, _getAudio, _playAt, _sound3dOff, _soundNearOff, _soundFarOff, _splash, _waterMaskOff;
    private static delegate* unmanaged<Vec3*, Vec3*, void*, float, int, int, nint, byte> _ray;
    private static nint[] _notForShow = [];

    /// <summary>Each part of the mod that shows something with them calls this first: the others may be missing (Groups.cs).</summary>
    public static void Init()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots", core = "UnityEngine.CoreModule", physics = "UnityEngine.PhysicsModule", ue = "UnityEngine";
        var obj = Il2Cpp.Class(core, ue, "Object");
        _clone = Il2Cpp.Method(obj, "Instantiate", "UnityEngine.Object");
        _cloneInto = Il2Cpp.Method(obj, "Instantiate", "UnityEngine.Object", "UnityEngine.Transform", "System.Boolean");
        _destroyNow = Il2Cpp.Method(obj, "DestroyImmediate", "UnityEngine.Object");
        _setName = Il2Cpp.Method(obj, "set_name", 1);
        _getLocalPosition = Il2Cpp.Method(Il2Cpp.Class(core, ue, "Transform"), "get_localPosition", 0);
        _getParent = Il2Cpp.Method(Il2Cpp.Class(core, ue, "Transform"), "get_parent", 0);
        _getLayer = Il2Cpp.Method(Il2Cpp.Class(core, ue, "GameObject"), "get_layer", 0);
        var world = Il2Cpp.Class(physics, ue, "Physics");
        _layersIgnore = Il2Cpp.Method(world, "GetIgnoreLayerCollision", 2);
        // Straight through its pointer, as in Unity.cs: for each copy twice a frame, and it never throws.
        _ray = (delegate* unmanaged<Vec3*, Vec3*, void*, float, int, int, nint, byte>)Il2Cpp.MethodPointer(Il2Cpp.Method(world, "Raycast",
            "UnityEngine.Vector3", "UnityEngine.Vector3", "UnityEngine.RaycastHit&", "System.Single", "System.Int32", "UnityEngine.QueryTriggerInteraction"));
        _trailClass = Il2Cpp.Class(core, ue, "TrailRenderer");
        _trailClear = Il2Cpp.Method(_trailClass, "Clear", 0);
        _trailEmits = Il2Cpp.Method(_trailClass, "set_emitting", 1);
        _soundClass = Il2Cpp.Class("UnityEngine.AudioModule", ue, "AudioSource");
        _soundPlay = Il2Cpp.Method(_soundClass, "Play", 0);
        _soundVolume = Il2Cpp.Method(_soundClass, "get_volume", 0);
        _soundSetVolume = Il2Cpp.Method(_soundClass, "set_volume", 1);
        var game = Il2Cpp.Class(asm, ns, "Game");
        _getWorld = Il2Cpp.Method(game, "get_World", 0);
        _getAudio = Il2Cpp.Method(game, "get_Audio", 0);
        _playAt = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "AudioService"), "PlayAt", "QuadrillionCarrots.SoundEffect", "UnityEngine.Vector3", "System.Boolean", "System.Single");
        var sound = Il2Cpp.Class(asm, ns, "SoundEffect");
        _sound3dOff = Il2Cpp.FieldOffset(sound, "Is3D");
        _soundNearOff = Il2Cpp.FieldOffset(sound, "MinDistance");
        _soundFarOff = Il2Cpp.FieldOffset(sound, "MaxDistance");
        var service = Il2Cpp.Class(asm, ns, "WorldService");
        _waterMaskOff = Il2Cpp.FieldOffset(service, "<ProjectileWaterMask>k__BackingField");
        _splash = Il2Cpp.Method(service, "PlayProjectileWaterSplash", 3);
        // The scripts first: they can need the others.
        _notForShow = [Il2Cpp.Class(core, ue, "MonoBehaviour"), Il2Cpp.Class(physics, ue, "Collider"), Il2Cpp.Class(physics, ue, "Rigidbody")];
    }

    /// <summary>The first thing in these layers on the straight way from a to b: where that is, and which way it faces there.</summary>
    public static bool Meets(Vec3 a, Vec3 b, int layers, bool triggers, out (Vec3 At, Vec3 Faces) hit)
    {
        var way = new Vec3(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        byte* found = stackalloc byte[128]; // a RaycastHit, which starts with these two
        float far = a.DistanceTo(b);
        bool any = far > 0 && _ray(&a, &way, found, far, layers, triggers ? 2 : 1, 0) != 0;
        hit = any ? (((Vec3*)found)[0], ((Vec3*)found)[1]) : default;
        return any;
    }

    /// <summary>The layers of what things splash into. 0: there is no world.</summary>
    public static int Water => Il2Cpp.Invoke(_getWorld, 0) is not 0 and var world ? *(int*)(world + _waterMaskOff) : 0;

    /// <param name="radius">m. How big; 0: as the game does it for something small.</param>
    public static void Splash(Vec3 at, float radius)
    {
        var world = Il2Cpp.Invoke(_getWorld, 0);
        var size = stackalloc float[2]; // a float? : a byte that says it is there, and the number
        *(int*)size = radius > 0 ? 1 : 0;
        size[1] = radius;
        if (world != 0) Il2Cpp.Invoke(_splash, world, 0, (nint)(&at), (nint)size); // no collider: then it is where we say
    }

    /// <summary>One of the game's sounds, somewhere in the world. handle: a gchandle.</summary>
    public static void Play(nint handle, Vec3 at)
    {
        var audio = Il2Cpp.Invoke(_getAudio, 0);
        byte rumble = 0;
        float volume = 1;
        if (audio != 0 && Il2Cpp.Target(handle) is var sound && Unity.Alive(sound)) Il2Cpp.Invoke(_playAt, audio, sound, (nint)(&at), (nint)(&rumble), (nint)(&volume));
    }

    /// <summary>The game plays some of its sounds just as loud wherever they come from, as it is always the player's own that make them. This makes one that fades
    /// with the distance: full up to near, nothing from far on. Returns a gchandle; the game's sound service keeps it, too, once it was played.</summary>
    public static nint InWorld(nint sound, float near, float far)
    {
        if (!Unity.Alive(sound)) return 0;
        var copy = Il2Cpp.Invoke(_clone, 0, sound);
        *(byte*)(copy + _sound3dOff) = 1;
        *(float*)(copy + _soundNearOff) = near;
        *(float*)(copy + _soundFarOff) = far;
        return Il2Cpp.Pin(copy);
    }

    /// <summary>A part of a thing in a player's hands, for the figure that holds a copy of that thing: moved with the rest of it.</summary>
    public static void AddPart(nint original, string name, nint copy, Vec3 moved)
    {
        byte keepWorld = 0;
        var go = Il2Cpp.Invoke(_cloneInto, 0, Unity.ComponentGameObject(original), Il2Cpp.Invoke(_getParent, Unity.ComponentTransform(original)), (nint)(&keepWorld));
        Il2Cpp.Invoke(_setName, go, Il2Cpp.NewString(name));
        var t = Unity.GameObjectTransform(go);
        Unity.SetParent(t, copy, true);
        var at = Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(_getLocalPosition, t));
        Unity.SetLocalPosition(t, new(at.X + moved.X, at.Y + moved.Y, at.Z + moved.Z));
    }
}
