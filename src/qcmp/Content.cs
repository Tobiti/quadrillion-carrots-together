using System.Diagnostics;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Puts what mods bring (ContentFiles) in the place of the game's own pictures, models and sounds of the same name, each
/// time the game has loaded a scene. Pictures, and models the game left writable (its carrots), are changed themselves
/// after a copy is made; for the others whatever uses the game's gets the mod's. Either can be undone while the game
/// runs. Nothing here reaches the saves. Main thread only.
/// </summary>
internal static unsafe class Content
{
    private const string Core = "UnityEngine.CoreModule";

    /// <summary>Where a game object keeps a sound: a reference at Offset, an array of them, or objects that do (Inner).</summary>
    private sealed record Slot(int Offset, bool Array, List<Slot>? Inner);

    private static ContentFiles.Pack _files = new();
    private static readonly HashSet<nint> _ours = new(), _seen = new();    // our own assets; the game's that were looked at; pinned
    private static readonly Dictionary<nint, nint> _instead = new();       // the game's model or sound -> ours; all pinned
    private static readonly Dictionary<(nint, object), nint> _made = new(); // the same, for every file in use
    private static readonly Dictionary<nint, Picture> _pictures = new();   // the game's changed pictures -> what they were
    private static readonly Dictionary<nint, nint[]> _shapes = new();      // the game's changed models -> their arrays, pinned
    private static int _stuck;                                             // changes that only a restart undoes
    private static readonly Dictionary<nint, nint> _pinned = new();         // the game's -> its handle
    private static readonly List<nint> _held = new();                       // what All returned, kept alive until the pass is over
    private static readonly HashSet<string> _done = new(), _failed = new(); // "textures/NAME"...
    private static List<(nint klass, List<Slot> slots)>? _holders;
    private static nint _findAll, _getName, _sceneCount, _texture, _mesh, _clip, _filter, _skinned, _source, _loadImage, _isReadable,
        _filterGet, _filterSet, _skinnedGet, _sourceGet, _sourceSet, _playing, _play, _trial;
    private static string _scene = "";
    private static int _scenes, _uses, _limit;
    private static float _again = float.MaxValue;
    private static bool _broken;

    /// <summary>Every frame.</summary>
    public static void Tick()
    {
        if (_broken || _files.Count == 0) return;
        try
        {
            if (_findAll == 0) Init();
            int scenes = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_sceneCount, 0));
            bool changed = scenes != _scenes || Mod.Scene != _scene;
            if (_pictures.Count > 0 && Limit != _limit)
            {
                // Unity has just loaded the game's own pictures again: ours have to follow.
                foreach (var (texture, _) in _pictures.Where(p => p.Value.Pixels.Length == 0).ToList()) { _pictures.Remove(texture); _seen.Remove(texture); }
                changed = true;
            }
            _limit = Limit;
            if (!changed && Unity.RealTime < _again) return;
            (_scenes, _scene) = (scenes, Mod.Scene);
            _again = changed ? Unity.RealTime + 3 : float.MaxValue; // once more for what comes just after a scene
            try { Replace(); }
            finally { LetGo(); Mods.Tried(); } // doesn't run if a mod's file takes the game down
        }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("content mods (stopped)", e);
        }
    }

    /// <summary>From now on these files, and nothing of the ones before. False: some of those stay until a restart.</summary>
    public static bool Use(ContentFiles.Pack files)
    {
        _files = files;
        _scene = ""; // the next Tick starts afresh
        _uses = 0;
        _done.Clear();
        _failed.Clear();
        if (_findAll == 0) return true; // nothing was changed yet
        try { Undo(); Drop(); }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("content mods: undoing (stopped)", e);
        }
        finally { LetGo(); }
        return !_broken && _stuck == 0;
    }

    private static void Init()
    {
        var obj = Il2Cpp.Class(Core, "UnityEngine", "Object");
        _getName = Il2Cpp.Method(obj, "get_name", 0);
        _sceneCount = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine.SceneManagement", "SceneManager"), "get_sceneCount", 0);
        _texture = Il2Cpp.Class(Core, "UnityEngine", "Texture2D");
        _mesh = Il2Cpp.Class(Core, "UnityEngine", "Mesh");
        _isReadable = Il2Cpp.Method(_mesh, "get_isReadable", 0);
        _filter = Il2Cpp.Class(Core, "UnityEngine", "MeshFilter");
        _filterGet = Il2Cpp.Method(_filter, "get_sharedMesh", 0);
        _filterSet = Il2Cpp.Method(_filter, "set_sharedMesh", 1);
        _skinned = Il2Cpp.Class(Core, "UnityEngine", "SkinnedMeshRenderer");
        _skinnedGet = Il2Cpp.Method(_skinned, "get_sharedMesh", 0);
        _loadImage = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.ImageConversionModule", "UnityEngine", "ImageConversion"), "LoadImage", "UnityEngine.Texture2D", "System.Byte[]");
        _clip = Il2Cpp.Class("UnityEngine.AudioModule", "UnityEngine", "AudioClip");
        _source = Il2Cpp.Class("UnityEngine.AudioModule", "UnityEngine", "AudioSource");
        _sourceGet = Il2Cpp.Method(_source, "get_clip", 0);
        _sourceSet = Il2Cpp.Method(_source, "set_clip", 1);
        _playing = Il2Cpp.Method(_source, "get_isPlaying", 0);
        _play = Il2Cpp.Method(_source, "Play", 0);
        _findAll = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Resources"), "FindObjectsOfTypeAll", "System.Type");
    }

    /// <summary>Every loaded object of a type, in scenes or not (prefabs, assets).</summary>
    private static List<nint> All(nint klass)
    {
        var array = Il2Cpp.Invoke(_findAll, 0, Il2Cpp.TypeObject(klass));
        _held.Add(Il2Cpp.Pin(array)); // the collector doesn't see our list
        return Il2Cpp.ArrayItems(array);
    }

    private static void LetGo()
    {
        foreach (var h in _held) Il2Cpp.Free(h);
        _held.Clear();
    }

    private static string Name(nint o) => Il2Cpp.ReadString(Il2Cpp.Invoke(_getName, o)) ?? "";

    private static void Replace()
    {
        long began = Stopwatch.GetTimestamp();
        int uses = 0;
        Forget();

        if (_files.Textures.Count > 0)
            Each(_texture, "textures", _files.Textures, (texture, _, file) =>
            {
                if (_trial == 0)
                {
                    int side = 2;
                    Il2Cpp.Pin(_trial = Il2Cpp.New(_texture));
                    Il2Cpp.Invoke(Il2Cpp.Method(_texture, ".ctor", 2), _trial, (nint)(&side), (nint)(&side));
                    _ours.Add(_trial);
                }
                if (!Load(_trial, file)) throw new InvalidOperationException("Unity can't read that picture"); // a bad one would wipe the game's
                _pictures[texture] = Copy(texture);
                Load(texture, file);
                uses++;
            });

        if (_files.Models.Count > 0)
        {
            All(_mesh); // held, so that the ones found below stay the same objects
            var moving = All(_skinned).Select(r => Il2Cpp.Invoke(_skinnedGet, r)).ToHashSet();
            Each(_mesh, "models", _files.Models, (mesh, name, model) =>
            {
                if (moving.Contains(mesh)) throw new InvalidOperationException("the game bends that model with bones, which an OBJ hasn't got");
                if (Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_isReadable, mesh)) != 0) { _shapes[mesh] = Shape(mesh); Fill(mesh, model); uses++; return; }
                if (!_made.TryGetValue((mesh, model), out var ours))
                {
                    ours = Il2Cpp.New(_mesh);
                    Il2Cpp.Invoke(Il2Cpp.Method(_mesh, ".ctor", 0), ours);
                    Keep(mesh, model, name, ours);
                    Fill(ours, model);
                }
                Stand(mesh, ours);
            });
        }

        if (_files.Sounds.Count > 0)
        {
            Each(_clip, "sounds", _files.Sounds, (clip, name, sound) =>
            {
                if (!_made.TryGetValue((clip, sound), out var ours)) Keep(clip, sound, name, ours = MakeClip(name, sound));
                Stand(clip, ours);
            });
        }
        if (_instead.Count > 0)
        {
            Mods.Trying(null);
            uses += SwapAll(_instead, _files.Models.Count > 0, _files.Sounds.Count > 0);
        }
        _uses += uses;
        Log.Info($"content: {_scene}: {uses} places changed, {_done.Count} files in use, in {Stopwatch.GetElapsedTime(began).TotalMilliseconds:F0} ms");
        if (_scene != "World") return;
        var unused = Files().Where(f => !_done.Contains(f) && !_failed.Contains(f)).ToList();
        if (unused.Count > 0) Log.Warn($"content: nothing here has the name of {string.Join(", ", unused.Take(20))}");
    }

    /// <summary>Gives whatever uses a model or sound of the first kind the one it stands for.</summary>
    private static int SwapAll(Dictionary<nint, nint> swaps, bool models, bool sounds)
    {
        int uses = 0;
        if (models)
            foreach (var f in All(_filter))
                if (swaps.TryGetValue(Il2Cpp.Invoke(_filterGet, f), out var other)) { Il2Cpp.Invoke(_filterSet, f, other); uses++; }
        if (!sounds) return uses;
        foreach (var s in All(_source))
        {
            if (!swaps.TryGetValue(Il2Cpp.Invoke(_sourceGet, s), out var other)) continue;
            bool playing = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_playing, s)) != 0;
            Il2Cpp.Invoke(_sourceSet, s, other); // stops it
            if (playing) Il2Cpp.Invoke(_play, s);
            uses++;
        }
        _holders ??= FindHolders();
        foreach (var (klass, slots) in _holders)
            foreach (var o in All(klass)) uses += Swap(o, slots, swaps);
        return uses;
    }

    /// <summary>What was made from files that are no longer in use.</summary>
    private static void Drop()
    {
        var used = _files.Models.Values.Concat<object>(_files.Sounds.Values).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var (key, asset) in _made.Where(m => !used.Contains(m.Key.Item2)).ToList())
        {
            Destroy(asset); // its empty shell stays pinned, so the address isn't used again (_ours)
            _made.Remove(key);
        }
    }

    /// <summary>What went away with its scene is read from the game's files when it's needed again, as another object. Our copies
    /// of it would add up with every change of world.</summary>
    private static void Forget()
    {
        foreach (var (o, handle) in _pinned) // removing the current one while walking is allowed
        {
            if (Unity.Alive(o) || _made.Keys.Any(k => k.Item1 == o)) continue;
            if (_shapes.Remove(o, out var arrays)) foreach (var a in arrays) Il2Cpp.Free(a);
            _pictures.Remove(o);
            _seen.Remove(o);
            _pinned.Remove(o);
            Il2Cpp.Free(handle); // last: from here on the address can be another object's
        }
    }

    private static void Undo()
    {
        long began = Stopwatch.GetTimestamp();
        Forget();
        int uses = _instead.Count == 0 ? 0 : SwapAll(_instead.ToDictionary(p => p.Value, p => p.Key), true, true);
        foreach (var (mesh, shape) in _shapes) Reshape(mesh, shape);
        PutBack();
        Log.Info($"content: undone: {uses + _shapes.Count + _pictures.Count} places, in {Stopwatch.GetElapsedTime(began).TotalMilliseconds:F0} ms");
        foreach (var o in _instead.Keys) Unload(o, true);
        _instead.Clear();
        _shapes.Clear();
        _pictures.Clear();
        _seen.Clear();
    }

    // ---------------------------------------------------------------- the game's own, to put back

    /// <summary>Pixels: RGBA, from the bottom; empty if Unity can read the picture from the game's files again.</summary>
    private sealed record Picture(int Width, int Height, byte[] Pixels);

    private static nint Native(nint o) => *(nint*)(o + Il2Cpp.FieldOffset(Il2Cpp.Class(Core, "UnityEngine", "Object"), "m_CachedPtr"));

    private static nint Engine(string call) => Il2Cpp.ResolveICall("UnityEngine." + call) is var p and not 0 ? p
        : throw new InvalidOperationException($"the engine has no {call}");

    private static int Get(nint texture, string property) => Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(Il2Cpp.Method(_texture, "get_" + property, 0), texture));

    /// <summary>The "texture quality" of the game's settings: how many of the largest sizes aren't loaded.</summary>
    private static int Limit => ((delegate* unmanaged<int>)Engine("QualitySettings::get_globalTextureMipmapLimit"))();

    /// <summary>What it takes to get a picture back. It can't be read as it is, as most only exist on the graphics card.</summary>
    private static Picture Copy(nint texture)
    {
        int width = Get(texture, "width"), height = Get(texture, "height");
        bool Flag(string call) => ((delegate* unmanaged<nint, byte>)Engine(call))(Native(texture)) != 0;
        bool writable = Flag("Texture2D::get_isReadable_Injected");
        if (writable && Get(texture, "format") == 1) throw new InvalidOperationException("the game writes letters in that picture"); // Alpha8: fonts
        // The ones with smaller sizes in them, which Unity loads again when the texture quality changes.
        if (Get(texture, "mipmapCount") > 1 && !writable && !Flag("Texture2D::IgnoreMipmapLimit_Injected")) return new(width, height, []);
        int format = Get(texture, "graphicsFormat");
        var utility = Il2Cpp.Class(Core, "UnityEngine.Experimental.Rendering", "GraphicsFormatUtility");
        bool srgb = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(Il2Cpp.Method(utility, "IsSRGBFormat", "UnityEngine.Experimental.Rendering.GraphicsFormat"), 0, (nint)(&format))) != 0;
        var read = Il2Cpp.New(_texture);
        nint hold = Il2Cpp.Pin(read);
        Il2Cpp.Invoke(Il2Cpp.Method(_texture, ".ctor", 2), read, (nint)(&width), (nint)(&height));
        float* whole = stackalloc float[4] { 1, 1, 0, 0 };
        var pixels = Read(texture, read, width, height, srgb, whole);
        Destroy(read);
        Il2Cpp.Free(hold);
        return new(width, height, pixels);
    }

    /// <summary>Draws a part of a picture (scale, then offset) at that size and reads it back, as RGBA from the bottom.</summary>
    private static byte[] Read(nint texture, nint into, int width, int height, bool srgb, float* part)
    {
        var target = Il2Cpp.Class(Core, "UnityEngine", "RenderTexture");
        int zero = 0, space = srgb ? 2 : 1;
        var active = Il2Cpp.Method(target, "set_active", 1);
        var rt = Il2Cpp.Invoke(Il2Cpp.Method(target, "GetTemporary", 5), 0, (nint)(&width), (nint)(&height), (nint)(&zero), (nint)(&zero), (nint)(&space));
        nint hold = Il2Cpp.Pin(rt);
        Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Graphics"), "Blit", "UnityEngine.Texture", "UnityEngine.RenderTexture", "UnityEngine.Vector2", "UnityEngine.Vector2"),
            0, texture, rt, (nint)part, (nint)(part + 2));
        Il2Cpp.Invoke(active, 0, rt);
        float* rect = stackalloc float[4] { 0, 0, width, height };
        Il2Cpp.Invoke(Il2Cpp.Method(_texture, "ReadPixels", 3), into, (nint)rect, (nint)(&zero), (nint)(&zero));
        Il2Cpp.Invoke(active, 0, 0);
        Il2Cpp.Invoke(Il2Cpp.Method(target, "ReleaseTemporary", 1), 0, rt);
        Il2Cpp.Free(hold);
        var colours = Il2Cpp.Invoke(Il2Cpp.Method(_texture, "GetPixels32", 1), into, (nint)(&zero));
        return System.Runtime.InteropServices.MemoryMarshal.AsBytes(Il2Cpp.ArraySpan<uint>(colours)).ToArray();
    }

    private static void Destroy(nint o) => Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Object"), "Destroy", 1), 0, o);

    private static void PutBack()
    {
        if (_pictures.Values.Any(p => p.Pixels.Length == 0))
        {
            var set = (delegate* unmanaged<int, void>)Engine("QualitySettings::set_globalTextureMipmapLimit");
            int limit = Limit;
            set(limit + 1);
            set(limit);
        }
        foreach (var (texture, p) in _pictures)
            if (p.Pixels.Length > 0) Load(texture, ContentFiles.Png(p.Width, p.Height, p.Pixels));
        foreach (var (texture, p) in _pictures)
            if (Get(texture, "width") != p.Width || Get(texture, "height") != p.Height)
            {
                _stuck++;
                Log.Warn($"content: textures/{Name(texture)} only comes back after a restart");
            }
    }

    private static bool Load(nint texture, byte[] file) =>
        Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_loadImage, 0, texture, Il2Cpp.NewArray(Il2Cpp.Class("mscorlib", "System", "Byte"), file.Length, file))) != 0;

    private static readonly string[] Channels = ["vertices", "normals", "tangents", "uv", "uv2", "colors32"];

    /// <summary>A writable model's arrays: the channels, then the triangles of each part.</summary>
    private static nint[] Shape(nint mesh)
    {
        int parts = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "get_subMeshCount", 0), mesh));
        var arrays = new nint[Channels.Length + 1 + parts];
        for (int i = 0; i < Channels.Length; i++) arrays[i] = Il2Cpp.Pin(Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "get_" + Channels[i], 0), mesh));
        arrays[Channels.Length] = Il2Cpp.Pin(Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "get_bounds", 0), mesh));
        for (int i = 0; i < parts; i++)
            arrays[Channels.Length + 1 + i] = Il2Cpp.Pin(Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "GetTriangles", "System.Int32"), mesh, (nint)(&i)));
        return arrays;
    }

    private static void Reshape(nint mesh, nint[] arrays)
    {
        int first = Channels.Length + 1, parts = arrays.Length - first, wide = Il2Cpp.ArrayData(Il2Cpp.Target(arrays[0])).count > 65535 ? 1 : 0;
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "Clear", 0), mesh);
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_indexFormat", 1), mesh, (nint)(&wide));
        for (int i = 0; i < Channels.Length; i++) Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_" + Channels[i], 1), mesh, Il2Cpp.Target(arrays[i]));
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_subMeshCount", 1), mesh, (nint)(&parts));
        for (int i = 0; i < parts; i++)
            Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "SetTriangles", "System.Int32[]", "System.Int32"), mesh, Il2Cpp.Target(arrays[first + i]), (nint)(&i));
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_bounds", 1), mesh, (nint)Il2Cpp.Unbox(Il2Cpp.Target(arrays[first - 1])));
        foreach (var a in arrays) Il2Cpp.Free(a);
    }

    private static IEnumerable<string> Files() => _files.Textures.Keys.Select(n => "textures/" + n)
        .Concat(_files.Models.Keys.Select(n => "models/" + n)).Concat(_files.Sounds.Keys.Select(n => "sounds/" + n));

    /// <summary>Calls change for each of the game's assets that a mod's file is for and that wasn't seen before.</summary>
    private static void Each<T>(nint klass, string folder, Dictionary<string, T> files, Action<nint, string, T> change)
    {
        foreach (var o in All(klass))
        {
            if (_ours.Contains(o) || _seen.Contains(o)) continue;
            var name = Name(o).Replace('|', '_'); // no file can be called that
            var file = $"{folder}/{name}";
            if (!files.TryGetValue(name, out var item) || _failed.Contains(file)) continue;
            if (!_pinned.ContainsKey(o)) _pinned[o] = Il2Cpp.Pin(o);
            _seen.Add(o);
            Mods.Trying(item);
            try { change(o, name, item); _done.Add(file); }
            catch (Exception e)
            {
                _failed.Add(file);
                Log.Error($"content: {file} isn't replaced", e);
            }
        }
    }

    /// <summary>Ours: named like the game's, never collected or unloaded.</summary>
    private static void Keep(nint original, object file, string name, nint asset)
    {
        Il2Cpp.Pin(asset);
        _ours.Add(asset);
        _made[(original, file)] = asset;
        Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Object"), "set_name", 1), asset, Il2Cpp.NewString(name));
        Unload(asset, false);
    }

    /// <summary>Ours for the game's, which has to stay in memory now that nothing uses it: it may have to come back.</summary>
    private static void Stand(nint original, nint ours)
    {
        Unload(original, false);
        _instead[original] = ours;
    }

    /// <summary>Whether Unity may drop an asset when a scene goes and nothing uses it.</summary>
    private static void Unload(nint asset, bool may)
    {
        int flags = may ? 0 : 32; // HideFlags.DontUnloadUnusedAsset
        Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Object"), "set_hideFlags", 1), asset, (nint)(&flags));
    }

    private static void Fill(nint mesh, ContentFiles.Model m)
    {
        nint Of(string name) => Il2Cpp.Class(Core, "UnityEngine", name);
        int points = m.Vertices.Length / 3, wide = points > 65535 ? 1 : 0, parts = m.Parts.Length;
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "Clear", 0), mesh);
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_indexFormat", 1), mesh, (nint)(&wide));
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_vertices", 1), mesh, Il2Cpp.NewArray(Of("Vector3"), points, m.Vertices));
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_normals", 1), mesh, Il2Cpp.NewArray(Of("Vector3"), points, m.Normals));
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_uv", 1), mesh, Il2Cpp.NewArray(Of("Vector2"), points, m.Uvs));
        if (m.Colours != null) Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_colors", 1), mesh, Il2Cpp.NewArray(Of("Color"), points, m.Colours));
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "set_subMeshCount", 1), mesh, (nint)(&parts));
        for (int i = 0; i < parts; i++)
            Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "SetTriangles", "System.Int32[]", "System.Int32"), mesh, Il2Cpp.NewIntArray(m.Parts[i]), (nint)(&i));
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "RecalculateTangents", 0), mesh); // for normal maps
        Il2Cpp.Invoke(Il2Cpp.Method(_mesh, "RecalculateBounds", 0), mesh);
    }

    // ---------------------------------------------------------------- sounds

    private struct Span { public void* Begin; public int Length; } // UnityEngine.Bindings.ManagedSpanWrapper

    /// <summary>A sound that replaces none of the game's; Unity keeps it until it's destroyed.</summary>
    public static nint OwnClip(string name, ContentFiles.Sound s)
    {
        var clip = MakeClip(name, s);
        Il2Cpp.Pin(clip);
        _ours.Add(clip);
        Unload(clip, false);
        return clip;
    }

    /// <summary>The game was built without AudioClip.Create and SetData, but the engine still has what they call.</summary>
    private static nint MakeClip(string name, ContentFiles.Sound s)
    {
        var construct = (delegate* unmanaged<nint>)Engine("AudioClip::Construct_Internal_Injected");
        var create = (delegate* unmanaged<nint, Span*, int, int, int, byte, void>)Engine("AudioClip::CreateUserSound_Injected");
        var set = (delegate* unmanaged<nint, Span*, int, byte>)Engine("AudioClip::SetData_Injected");
        nint handle = construct();
        var clip = Il2Cpp.Target(handle);
        if (clip == 0) throw new InvalidOperationException("Unity made no sound");
        nint native = Native(clip);
        fixed (char* n = name)
        {
            var text = new Span { Begin = n, Length = name.Length };
            create(native, &text, s.Samples.Length / s.Channels, s.Channels, s.Rate, 0);
        }
        fixed (float* d = s.Samples)
        {
            var data = new Span { Begin = d, Length = s.Samples.Length };
            if (set(native, &data, 0) == 0) throw new InvalidOperationException("Unity refused the sound's data");
        }
        return clip;
    }

    /// <summary>The game's classes that keep sounds in their fields (sound effects, zones' music...).</summary>
    private static List<(nint, List<Slot>)> FindHolders()
    {
        var result = new List<(nint, List<Slot>)>();
        var count = (delegate* unmanaged<nint, nuint>)Il2Cpp.Export("il2cpp_image_get_class_count");
        var get = (delegate* unmanaged<nint, nuint, nint>)Il2Cpp.Export("il2cpp_image_get_class");
        var generic = (delegate* unmanaged<nint, byte>)Il2Cpp.Export("il2cpp_class_is_generic");
        var obj = Il2Cpp.Class(Core, "UnityEngine", "Object");
        foreach (var known in new[] { Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "SoundEffect"), Il2Cpp.Class("TryMyGames.UIManager", "TryMyGames.UI", "UIManagerSettings") })
        {
            nint image = ((delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_class_get_image"))(known);
            for (nuint i = 0; i < count(image); i++)
            {
                var k = get(image, i);
                if (generic(k) == 0 && Il2Cpp.IsSubclass(k, obj) && Slots(k, 0) is { Count: > 0 } slots) result.Add((k, slots));
            }
        }
        Log.Info($"content: {result.Count} of the game's classes keep sounds");
        return result;
    }

    private static List<Slot> Slots(nint klass, int depth)
    {
        var fields = (delegate* unmanaged<nint, nint*, nint>)Il2Cpp.Export("il2cpp_class_get_fields");
        var flags = (delegate* unmanaged<nint, int>)Il2Cpp.Export("il2cpp_field_get_flags");
        var type = (delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_field_get_type");
        var offset = (delegate* unmanaged<nint, nuint>)Il2Cpp.Export("il2cpp_field_get_offset");
        var classOf = (delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_class_from_type");
        var rank = (delegate* unmanaged<nint, int>)Il2Cpp.Export("il2cpp_class_get_rank");
        var element = (delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_class_get_element_class");
        var isValue = (delegate* unmanaged<nint, byte>)Il2Cpp.Export("il2cpp_class_is_valuetype");
        var imageOf = (delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_class_get_image");
        var obj = Il2Cpp.Class(Core, "UnityEngine", "Object");
        var slots = new List<Slot>();
        nint it = 0, f;
        while ((f = fields(klass, &it)) != 0)
        {
            if ((flags(f) & 0x10) != 0) continue; // static
            var k = classOf(type(f));
            if (k == 0 || isValue(k) != 0) continue;
            bool array = rank(k) == 1;
            if (array) k = element(k);
            if (k == _clip || Il2Cpp.ClassName(k) == "AudioResource") slots.Add(new Slot((int)offset(f), array, null));
            else if (depth < 2 && isValue(k) == 0 && imageOf(k) == imageOf(klass) && !Il2Cpp.IsSubclass(k, obj) && Slots(k, depth + 1) is { Count: > 0 } inner)
                slots.Add(new Slot((int)offset(f), array, inner));
        }
        return slots;
    }

    private static int Swap(nint o, List<Slot> slots, Dictionary<nint, nint> swaps)
    {
        int n = 0;
        foreach (var slot in slots)
        {
            nint value = *(nint*)(o + slot.Offset);
            if (value == 0) continue;
            var items = slot.Array ? Il2Cpp.ArraySpan<nint>(value) : new(ref value);
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i] == 0) continue;
                if (slot.Inner != null) { n += Swap(items[i], slot.Inner, swaps); continue; }
                if (!swaps.TryGetValue(items[i], out var other)) continue;
                if (slot.Array) Il2Cpp.SetItem(value, i, other); else Il2Cpp.SetRef(o, slot.Offset, other);
                n++;
            }
        }
        return n;
    }

    // ---------------------------------------------------------------- control port

    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteStartObject("content");
        w.WriteNumber("places", _uses);
        w.WriteNumber("kept", _pinned.Count);
        w.WriteNumber("kept_bytes", _pictures.Values.Sum(p => (long)p.Pixels.Length));
        foreach (var (key, list) in new[] { ("done", _done), ("failed", _failed) })
        {
            w.WriteStartArray(key);
            foreach (var f in list) w.WriteStringValue(f);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    /// <summary>{"cmd":"content_sound","name":"..."}: one of ours as the engine has it, and whether it is playing.</summary>
    public static bool WriteSound(string name, Utf8JsonWriter w)
    {
        if (!_files.Sounds.TryGetValue(name, out var file) || _made.FirstOrDefault(m => m.Key.Item2 == (object)file).Value is not (not 0 and var clip)) { w.WriteString("error", "no mod replaces that sound"); return false; }
        w.WriteNumber("seconds", Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(Il2Cpp.Method(_clip, "get_length", 0), clip)));
        var samples = new float[256];
        nint native = Native(clip);
        fixed (float* d = samples)
        {
            var data = new Span { Begin = d, Length = samples.Length };
            ((delegate* unmanaged<nint, Span*, int, byte>)Il2Cpp.ResolveICall("UnityEngine.AudioClip::GetData_Injected"))(native, &data, 0);
        }
        w.WriteStartArray("samples");
        foreach (var v in samples) w.WriteNumberValue(v);
        w.WriteEndArray();
        w.WriteNumber("playing", All(_source).Count(s => Il2Cpp.Invoke(_sourceGet, s) == clip && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_playing, s)) != 0));
        return true;
    }

    /// <summary>
    /// {"cmd":"content_pixels","name":"..."}: the pictures of that name (all, if empty) as the graphics card shows them, whole
    /// at 16x16 (their small sizes) and the middle at full size. "limit" sets the texture quality first.
    /// </summary>
    public static void WritePixels(string name, int limit, Utf8JsonWriter w)
    {
        if (_findAll == 0) Init();
        if (limit >= 0) ((delegate* unmanaged<int, void>)Engine("QualitySettings::set_globalTextureMipmapLimit"))(limit);
        int side = 16;
        var small = Il2Cpp.New(_texture);
        nint hold = Il2Cpp.Pin(small);
        Il2Cpp.Invoke(Il2Cpp.Method(_texture, ".ctor", 2), small, (nint)(&side), (nint)(&side));
        w.WriteNumber("limit", Limit);
        w.WriteBoolean("streaming", ((delegate* unmanaged<byte>)Engine("QualitySettings::get_streamingMipmapsActive"))() != 0);
        w.WriteStartObject("pixels");
        float* shown = stackalloc float[4];
        var seen = new Dictionary<string, int>();
        foreach (var t in All(_texture))
        {
            var own = Name(t);
            if (own.Length == 0 || _ours.Contains(t) || name.Length > 0 && own != name) continue;
            seen[own] = seen.GetValueOrDefault(own) + 1;
            var text = $"{Get(t, "width")}x{Get(t, "height")} f{Get(t, "format")} m{Get(t, "mipmapCount")}";
            foreach (float part in new[] { 1f, 16f / Get(t, "width") })
            {
                shown[0] = shown[1] = part;
                shown[2] = shown[3] = (1 - part) / 2;
                text += " " + Convert.ToHexString(Read(t, small, side, side, false, shown));
            }
            w.WriteString($"{own}#{seen[own]}", text);
        }
        w.WriteEndObject();
        Destroy(small);
        Il2Cpp.Free(hold);
        LetGo();
    }

    /// <summary>{"cmd":"content_names"}: what a mod can replace among what is loaded now (docs/CONTENT_NAMES.txt).</summary>
    public static void WriteNames(Utf8JsonWriter w)
    {
        if (_findAll == 0) Init();
        void List(string key, IEnumerable<string> names)
        {
            w.WriteStartArray(key);
            foreach (var g in names.Where(n => n.Length > 0).GroupBy(n => n).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                w.WriteStringValue(g.Count() > 1 ? $"{g.Key}\t({g.Count()} of them)" : g.Key);
            w.WriteEndArray();
        }
        List("textures", All(_texture).Select(t => (name: Name(t), t)).Where(x => x.name.Length > 0).Select(x => $"{x.name.Replace('|', '_')}\t{Get(x.t, "width")}x{Get(x.t, "height")}"));
        var meshes = All(_mesh);
        var moving = All(_skinned).Select(r => Il2Cpp.Invoke(_skinnedGet, r)).ToHashSet();
        var used = All(_filter).Select(f => Il2Cpp.Invoke(_filterGet, f)).ToHashSet();
        List("models", meshes.Where(m => !moving.Contains(m) && (used.Contains(m) || Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_isReadable, m)) != 0)).Select(Name));
        List("sounds", All(_clip).Select(Name));
        LetGo();
    }
}
