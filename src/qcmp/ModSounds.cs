using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The sounds that mods add to the game rather than replace: those of their emotes, and what their code plays (ModsApi).
/// They follow the game's own volume settings. Main thread only.
/// </summary>
internal static unsafe class ModSounds
{
    private const int MaxVoices = 24;

    /// <summary>Preview: the figure on the Character tab. Code: a mod's own. Otherwise a player's id.</summary>
    public const int Preview = -1, Code = -2;

    private sealed record Voice(nint Object, nint Source, int Owner, string Name); // Object, Source: gchandles

    private static readonly List<Voice> _voices = new();
    private static readonly Dictionary<int, (ModEmote Emote, long AtMs)> _waiting = new(); // an emote's sound can come later than its start
    private static readonly Dictionary<object, nint> _clips = new(ReferenceEqualityComparer.Instance); // ContentFiles.Sound -> its clip, a gchandle
    private static nint _class, _playing, _stop;
    private static bool _broken;

    /// <summary>A player's emote changes: its sound comes, the one of the emote before stops. The end of one that plays once isn't told.</summary>
    public static void Emote(int player, byte emote)
    {
        _waiting.Remove(player);
        Stop(player);
        if (ModEmotes.Get(emote) is { Sound: not null } e) _waiting[player] = (e, Environment.TickCount64 + (long)(e.SoundAt * 1000));
    }

    public static void Stop(int owner) => Guard(() =>
    {
        foreach (var v in _voices.Where(v => v.Owner == owner).ToList()) End(v);
    });

    /// <summary>Every frame.</summary>
    public static void Tick()
    {
        if (_waiting.Count == 0 && _voices.Count == 0) return;
        Guard(() =>
        {
            foreach (var (player, (e, at)) in _waiting.ToList())
            {
                if (Environment.TickCount64 < at) continue;
                bool there = Where(player, out var pos);
                if (!there && e.Loop) continue; // its player isn't in the world yet
                _waiting.Remove(player);
                if (there) Play(e.Key, e.Sound!, e.Volume, e.Loop, pos, player);
            }
            foreach (var v in _voices.ToList())
            {
                var go = Il2Cpp.Target(v.Object);
                // It is gone with its scene, over, or its player left the world.
                if (!Unity.Alive(go) || Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_playing, Il2Cpp.Target(v.Source))) == 0 || !Where(v.Owner, out var pos)) End(v);
                else if (pos is { } p) Unity.SetPosition(Unity.GameObjectTransform(go), p);
            }
        });
    }

    /// <summary>False: not in the world. at: null for what is heard the same everywhere.</summary>
    private static bool Where(int owner, out Vec3? at)
    {
        at = null;
        if (owner < 0 || owner == Session.Net?.MyId) return true;
        at = Emotes.Position((byte)owner);
        return at != null;
    }

    /// <summary>at: where it comes from; null: from nowhere. False if it can't be played.</summary>
    public static bool Play(string name, ContentFiles.Sound sound, float volume, bool loop, Vec3? at, int owner)
    {
        bool played = false;
        Guard(() =>
        {
            if (_voices.Count >= MaxVoices) return;
            if (_class == 0) Init();
            var go = Unity.NewGameObject("QCMP_Sound");
            var source = Unity.AddComponent(go, _class);
            var voice = new Voice(Il2Cpp.Pin(go), Il2Cpp.Pin(source), owner, name);
            _voices.Add(voice);
            void Set<T>(string property, T value) where T : unmanaged => Il2Cpp.Invoke(Il2Cpp.Method(_class, "set_" + property, 1), source, (nint)(&value));
            Il2Cpp.Invoke(Il2Cpp.Method(_class, "set_clip", 1), source, Clip(name, sound));
            var mixer = Mixer(Effects);
            if (mixer != 0) Il2Cpp.Invoke(Il2Cpp.Method(_class, "set_outputAudioMixerGroup", 1), source, mixer);
            Set("volume", volume);
            Set("loop", (byte)(loop ? 1 : 0));
            Set("spatialBlend", at == null ? 0f : 1f);
            Set("dopplerLevel", 0f);
            Set("rolloffMode", 1); // linear: silent from maxDistance on
            Set("minDistance", 2f);
            Set("maxDistance", 30f);
            if (at is { } p) Unity.SetPosition(Unity.GameObjectTransform(go), p);
            Il2Cpp.Invoke(Il2Cpp.Method(_class, "Play", 0), source);
            played = true;
        });
        return played;
    }

    /// <summary>The mods in use change: none of their sounds goes on, and the clips aren't needed any more.</summary>
    public static void Reset()
    {
        _waiting.Clear();
        Guard(() =>
        {
            foreach (var v in _voices.ToList()) End(v);
            foreach (var clip in _clips.Values)
            {
                if (Unity.Alive(Il2Cpp.Target(clip))) Unity.Destroy(Il2Cpp.Target(clip));
                Il2Cpp.Free(clip);
            }
            _clips.Clear();
        });
    }

    private static void End(Voice v)
    {
        _voices.Remove(v);
        if (Unity.Alive(Il2Cpp.Target(v.Object)))
        {
            Il2Cpp.Invoke(_stop, Il2Cpp.Target(v.Source));
            Unity.Destroy(Il2Cpp.Target(v.Object));
        }
        Il2Cpp.Free(v.Object);
        Il2Cpp.Free(v.Source);
    }

    private static void Init()
    {
        var klass = Il2Cpp.Class("UnityEngine.AudioModule", "UnityEngine", "AudioSource");
        _playing = Il2Cpp.Method(klass, "get_isPlaying", 0);
        _stop = Il2Cpp.Method(klass, "Stop", 0);
        _class = klass;
    }

    private static nint Clip(string name, ContentFiles.Sound sound)
    {
        if (!_clips.TryGetValue(sound, out var clip)) _clips[sound] = clip = Il2Cpp.Pin(Content.OwnClip(name, sound));
        return Il2Cpp.Target(clip);
    }

    public const int Effects = 0, Tools = 5; // SoundMixerGroup

    /// <summary>The game's output for a kind of its sounds, which its volume settings turn up and down.</summary>
    public static nint Mixer(int kind)
    {
        const string ns = "QuadrillionCarrots";
        var config = Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", ns, "Game"), "get_Config", 0), 0);
        if (config == 0) return 0;
        var bindings = *(nint*)(config + Il2Cpp.FieldOffset(Il2Cpp.Class("Assembly-CSharp", ns, "GameConfig"), "SfxMixers"));
        var binding = Il2Cpp.Class("Assembly-CSharp", ns, "SoundMixerBinding");
        var (group, size) = Il2Cpp.StructField(binding, "Group");
        var (output, _) = Il2Cpp.StructField(binding, "Output");
        var (items, count) = Il2Cpp.ArrayData(bindings);
        for (nint b = items; b < items + count * size; b += size)
            if (*(int*)(b + group) == kind) return *(nint*)(b + output);
        return 0;
    }

    private static void Guard(Action act)
    {
        if (_broken) return;
        try { act(); }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("sounds of mods (stopped)", e);
        }
    }

    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteStartArray("sounds");
        foreach (var v in _voices)
        {
            w.WriteStartObject();
            w.WriteString("name", v.Name);
            w.WriteNumber("owner", v.Owner);
            w.WriteBoolean("mixer", Mixer(Effects) != 0);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteBoolean("sounds_broken", _broken);
    }
}
