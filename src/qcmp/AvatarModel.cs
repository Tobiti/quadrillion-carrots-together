namespace Qcmp;

/// <summary>
/// One farm animal as Unity objects. The meshes are made the first time an avatar needs them and shared by all from then
/// on; each avatar has a texture and a material of its own, which a change of look only repaints. Main thread only.
/// </summary>
internal sealed unsafe class AvatarModel(int layer)
{
    private const string Core = "UnityEngine.CoreModule";

    private static AvatarData? _data;
    private static nint[] _meshes = []; // gchandles, 0 = not made yet
    private static nint _pixels; // gchandle of the byte[] every texture is painted in, on its way to the graphics card
    private static nint _meshClass, _meshFilterClass, _meshRendererClass, _vector2, _vector3,
        _ctor, _setVertices, _setNormals, _setUv, _setTriangles, _setSharedMesh, _setLayer, _loadPixels, _apply;

    private nint _texture, _material; // gchandles
    private AvatarData.Animal _animal = null!;
    private static readonly Dictionary<(int Mesh, int Step, int Thumb), nint> Bent = new(); // gchandles, as _meshes; step 0 is that one
    private readonly int[] _bends = new int[4]; // the step each of Limbs is shown in
    private int _thumb; // and the right thumb, in AvatarArm.ThumbSteps
    private static readonly string[] Limbs = ["LegL", "LegR", "ArmL", "ArmR"];
    private nint[] _pieces = []; // gchandles of game objects, 0 = never shown yet; they live as long as the body

    /// <summary>Transforms; good until the next Build, or Destroy.</summary>
    public readonly Dictionary<string, nint> Joints = new();
    private readonly List<nint> _held = new(); // a gchandle of each, as the garbage collector doesn't look in there
    public float Height => _animal.Height;
    /// <summary>How high above the neck a hand on the head lies.</summary>
    public float Crown { get; private set; }
    /// <summary>The room it takes as it is dressed now.</summary>
    public AvatarShape Shape { get; private set; } = null!;

    /// <summary>Makes the joints under root, with their meshes. Throws if anything is missing: then call Destroy.</summary>
    public void Build(Look look, Unity.Color player, nint root)
    {
        if (_data == null) Init();
        _animal = _data!.Animals[look.Model];
        Forget();
        _pieces = new nint[_animal.Pieces.Length];
        foreach (var (name, parent, at) in _animal.Joints)
        {
            var t = Joints[name] = Unity.GameObjectTransform(Unity.NewGameObject(name));
            _held.Add(Il2Cpp.Pin(t));
            Unity.SetParent(t, parent == "" ? root : Joints[parent], false);
            Unity.SetLocalPosition(t, at);
        }
        Paint(look, player);
        Dress(look);
    }

    /// <summary>What it wears is painted too, so this goes with every Dress.</summary>
    public void Paint(Look look, Unity.Color player)
    {
        if (_material == 0) MakeMaterial();
        if (_pixels == 0) _pixels = Il2Cpp.Pin(Unity.NewArray<byte>(Il2Cpp.Class("mscorlib", "System", "Byte"), AvatarPaint.Bytes(_data!.Atlas), []));
        var pixels = Il2Cpp.Target(_pixels);
        AvatarPaint.Paint(_data!, look, player, (byte*)(pixels + 0x20)); // where an array's elements start
        byte no = 0;
        var texture = Il2Cpp.Target(_texture);
        Il2Cpp.Invoke(_loadPixels, texture, pixels);
        Il2Cpp.Invoke(_apply, texture, (nint)(&no), (nint)(&no));
    }

    /// <summary>Shows the look's hair, coat, clothes and accessory, and makes those that weren't needed so far.</summary>
    public void Dress(Look look)
    {
        Crown = 0;
        Shape = new AvatarShape(_data!, look);
        for (int i = 0; i < _pieces.Length; i++)
        {
            ref readonly var piece = ref _animal.Pieces[i];
            bool on = look.Shows(piece, _animal.Covers);
            if (on) Crown = Math.Max(Crown, piece.Crown);
            if (_pieces[i] != 0) Unity.SetActive(Il2Cpp.Target(_pieces[i]), on);
            else if (on) _pieces[i] = Il2Cpp.Pin(Add(piece));
        }
        for (int limb = 0; limb < Limbs.Length; limb++) ShowBent(limb, 0);
    }

    /// <summary>Bends the knees, in steps of AvatarLeg.</summary>
    public void BendKnees(int left, int right)
    {
        if (left != _bends[0]) ShowBent(0, left);
        if (right != _bends[1]) ShowBent(1, right);
    }

    /// <summary>Bends an elbow, in steps of AvatarArm; thumb: how far the right one sticks out, 0 to 1.</summary>
    public void BendElbow(bool left, int step, float thumb)
    {
        int limb = left ? 2 : 3, steps = left ? _thumb : (int)MathF.Round(thumb * AvatarArm.ThumbSteps);
        if (step == _bends[limb] && steps == _thumb) return;
        _thumb = steps;
        ShowBent(limb, step);
    }

    private void ShowBent(int limb, int step)
    {
        _bends[limb] = step;
        for (int i = 0; i < _pieces.Length; i++)
        {
            ref readonly var piece = ref _animal.Pieces[i];
            if (_pieces[i] == 0 || _animal.Joints[piece.Joint].Name != Limbs[limb]) continue;
            int thumb = limb == 3 && _data!.Meshes[piece.Mesh].ThumbOut != null ? _thumb : 0;
            Bent.TryGetValue((piece.Mesh, step, thumb), out var mesh);
            if (step == 0 && thumb == 0) mesh = _meshes[piece.Mesh];
            else if (Dead(ref mesh))
            {
                var made = _data!.Meshes[piece.Mesh];
                var (vertices, normals) = limb < 2 ? AvatarLeg.Bend(made, step) : AvatarArm.Bend(made, step, limb == 2 != piece.Mirrored, thumb);
                Bent[(piece.Mesh, step, thumb)] = mesh = Mesh(made with { Vertices = vertices, Normals = normals });
            }
            Il2Cpp.Invoke(_setSharedMesh, Unity.GetComponent(Il2Cpp.Target(_pieces[i]), _meshFilterClass), Il2Cpp.Target(mesh));
        }
    }

    private void Forget()
    {
        foreach (var handle in _pieces.Concat(_held)) Il2Cpp.Free(handle);
        _pieces = [];
        _held.Clear();
        Joints.Clear();
    }

    /// <summary>What the game objects don't take with them.</summary>
    public void Destroy()
    {
        Forget();
        foreach (var handle in new[] { _material, _texture })
        {
            if (handle == 0) continue;
            if (Unity.Alive(Il2Cpp.Target(handle))) Unity.Destroy(Il2Cpp.Target(handle));
            Il2Cpp.Free(handle);
        }
        _material = _texture = 0;
    }

    private nint Add(in AvatarData.Piece piece)
    {
        if (Dead(ref _meshes[piece.Mesh])) _meshes[piece.Mesh] = Mesh(_data!.Meshes[piece.Mesh]);
        var go = Unity.NewGameObject("Mesh");
        int l = layer;
        if (l != 0) Il2Cpp.Invoke(_setLayer, go, (nint)(&l));
        Unity.SetParent(Unity.GameObjectTransform(go), Joints[_animal.Joints[piece.Joint].Name], false);
        if (piece.Mirrored) Unity.SetLocalScale(Unity.GameObjectTransform(go), new Vec3(-1, 1, 1));
        Il2Cpp.Invoke(_setSharedMesh, Unity.AddComponent(go, _meshFilterClass), Il2Cpp.Target(_meshes[piece.Mesh]));
        Unity.AddComponent(go, _meshRendererClass);
        Unity.SetMaterial(go, Il2Cpp.Target(_material));
        return go;
    }

    private static void Init()
    {
        _meshClass = Il2Cpp.Class(Core, "UnityEngine", "Mesh");
        _meshFilterClass = Il2Cpp.Class(Core, "UnityEngine", "MeshFilter");
        _meshRendererClass = Il2Cpp.Class(Core, "UnityEngine", "MeshRenderer");
        _vector2 = Il2Cpp.Class(Core, "UnityEngine", "Vector2");
        _vector3 = Il2Cpp.Class(Core, "UnityEngine", "Vector3");
        _setSharedMesh = Il2Cpp.Method(_meshFilterClass, "set_sharedMesh", "UnityEngine.Mesh");
        _ctor = Il2Cpp.Method(_meshClass, ".ctor", 0);
        _setVertices = Il2Cpp.Method(_meshClass, "set_vertices", "UnityEngine.Vector3[]");
        _setNormals = Il2Cpp.Method(_meshClass, "set_normals", "UnityEngine.Vector3[]");
        _setUv = Il2Cpp.Method(_meshClass, "set_uv", "UnityEngine.Vector2[]");
        _setTriangles = Il2Cpp.Method(_meshClass, "set_triangles", "System.Int32[]"); // also sets the bounds
        _setLayer = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "GameObject"), "set_layer", 1);
        var texture = Il2Cpp.Class(Core, "UnityEngine", "Texture2D");
        _loadPixels = Il2Cpp.Method(texture, "LoadRawTextureData", "System.Byte[]");
        _apply = Il2Cpp.Method(texture, "Apply", "System.Boolean", "System.Boolean");
        var data = new AvatarData();
        _meshes = new nint[data.Meshes.Length];
        _data = data;
    }

    private static nint Mesh(AvatarData.Mesh m)
    {
        var mesh = Il2Cpp.New(_meshClass);
        Il2Cpp.Invoke(_ctor, mesh);
        var handle = Keep(mesh);
        Il2Cpp.Invoke(_setVertices, mesh, Unity.NewArray(_vector3, m.Vertices.Length / 3, m.Vertices));
        Il2Cpp.Invoke(_setNormals, mesh, Unity.NewArray(_vector3, m.Normals.Length / 3, m.Normals));
        Il2Cpp.Invoke(_setUv, mesh, Unity.NewArray(_vector2, m.Uvs.Length / 2, m.Uvs));
        Il2Cpp.Invoke(_setTriangles, mesh, Il2Cpp.NewIntArray(m.Triangles));
        return handle;
    }

    private void MakeMaterial()
    {
        var klass = Il2Cpp.Class(Core, "UnityEngine", "Texture2D");
        var texture = Il2Cpp.New(klass);
        int size = _data!.Atlas, rgba32 = 4;
        byte mipmaps = 1;
        Il2Cpp.Invoke(Il2Cpp.Method(klass, ".ctor", "System.Int32", "System.Int32", "UnityEngine.TextureFormat", "System.Boolean"),
            texture, (nint)(&size), (nint)(&size), (nint)(&rgba32), (nint)(&mipmaps));
        _texture = Keep(texture);
        klass = Il2Cpp.Class(Core, "UnityEngine", "Material");
        var material = Unity.MakeMaterial(new Unity.Color(1f, 1f, 1f));
        _material = Keep(material);
        Il2Cpp.Invoke(Il2Cpp.Method(klass, "SetTexture", "System.String", "UnityEngine.Texture"), material,
            Il2Cpp.NewString("_BaseMap"), Il2Cpp.Target(_texture));
        float smoothness = 0.15f; // matt, like the game's own props
        Il2Cpp.Invoke(Il2Cpp.Method(klass, "SetFloat", "System.String", "System.Single"), material,
            Il2Cpp.NewString("_Smoothness"), (nint)(&smoothness));
    }

    /// <summary>A gchandle, and the flag that keeps Unity from unloading the asset when a scene loads.</summary>
    private static nint Keep(nint asset)
    {
        int dontUnloadUnusedAsset = 32;
        Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Object"), "set_hideFlags", "UnityEngine.HideFlags"),
            asset, (nint)(&dontUnloadUnusedAsset));
        return Il2Cpp.Pin(asset);
    }

    /// <summary>Not made yet, or destroyed by the game: to be made again.</summary>
    private static bool Dead(ref nint handle)
    {
        if (handle != 0 && Unity.Alive(Il2Cpp.Target(handle))) return false;
        Il2Cpp.Free(handle);
        handle = 0;
        return true;
    }
}
