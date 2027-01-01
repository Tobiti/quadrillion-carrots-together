using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The other players' tools as they are heard and seen from here: how they dig, rake, pull and suck, from where they stand, and the
/// carrots they take on their way into the tool. What a tool does comes along with its player's position (ToolWork). How that sounds
/// and looks this game knows from its own player's tools, which are all there from the start, also those that aren't bought yet:
/// AudioSources of ours play the same clips through the same output, so the volume settings go for them too; the particles are copies;
/// and the carrots fly as the game lets them fly to its robots. Nothing here does anything to the world: no copy has a script or a collider.
/// Of the grenade launcher, the walkie-talkie, the boomerang and the beacon only taking them out is heard here.
/// Main thread only.
/// </summary>
internal static unsafe class ToolEffects
{
    private const int Hands = 0, Fork = 1, Vacuum = 2, Rake = 6; // ToolType
    private const float SeenTo = 40; // metres
    private const int Solid = 1 << 8 | 1 << 25; // the layers Terrain and Solid Scenery
    private const float Muffled = 0.35f;
    private const int MostTaken = 24;

    /// <summary>This player's own tool of a kind, 0 if there is none.</summary>
    private sealed class Kit
    {
        public nint Handle, Tool;
        public float Blows, NextLook;
    }

    private sealed class Friend
    {
        public readonly ToolWork Work = new();
        public byte Tool;
        public required Kit Kit;
        public Vec3 At; // the chest
        public float Metres, Open = 1, Volume, Full, NextLook, NextHit, NextDust, NextEquip, SoundUntil, FlyUntil, NextKit;
        public bool Humming;
        // What is made for it, once there is something to hear or to see. Kept has a gchandle of each, as in Avatar.cs.
        public readonly List<nint> Kept = new();
        public nint Object, Place, Loop, Aim, Nozzle;
        public readonly nint[] Once = new nint[2], Dust = new nint[Rake + 1]; // two: the pitch of one goes for all it plays
        public int Turn;
        public RemoteAvatar? Figure;
        public int Hits, Equips, Sounds, Flown; // for the tests, as the next one: a clip of the game's
        public nint Said;
    }

    private static readonly Dictionary<byte, Friend> Friends = new();
    private static readonly Dictionary<byte, Kit> Kits = new();
    private static readonly List<(byte by, nint manager, Vec3 at, Quat turned, float size, bool planted, float until)> Taken = new();
    private static nint _local, _batch; // the player they are for; a gchandle
    private static float _flyUntil;
    private static bool _broken;

    private static nint _onHitOrig, _all, _rate, _lodProfile, _getAudio, _playPull, _batchClass, _batchCtor, _flyTo, _animate, _dispose;
    private static int _type, _isStarted, _castMask, _stats, _equipSound, _hitSound, _damageSound, _loopAudio, _hitParticle, _loopParticle,
        _reach, _collectAnimation, _collectScale, _clips, _volume, _volumeDb, _pitch, _terrain;
    private static nint _sourceClass, _getClip, _setClip, _getVolume, _setVolume, _getPitch, _setPitch, _play, _stop, _playOnce, _isPlaying;
    private static nint _setMixer, _setLoop;
    private static nint[] _settings = [];
    private static nint _instantiate, _playParticles, _stopParticles, _particlesPlay, _particleCount, _getParent, _scriptType, _colliderType;

    /// <summary>Of our AudioSources. Each value as the 4 bytes that it is.</summary>
    private static readonly (string name, int value)[] Settings =
    [
        ("playOnAwake", 0),
        ("priority", 160), // when there are too many sounds, the game's own stay
        // Unity only says from which side it comes: how loud it is, is worked out here (ToolWork).
        ("spatialBlend", Bits(1)), ("dopplerLevel", 0), ("rolloffMode", 1), ("minDistance", Bits(1000)), ("maxDistance", Bits(1001)),
        ("spread", Bits(40)), // right beside, not in one ear only
    ];
    private static int Bits(float value) => BitConverter.SingleToInt32Bits(value);

    public static void Init()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots", core = "UnityEngine.CoreModule", unity = "UnityEngine";
        var tool = Il2Cpp.Class(asm, ns, "Tool");
        _type = Il2Cpp.FieldOffset(tool, "_type");
        _isStarted = Il2Cpp.FieldOffset(tool, "_isStarted");
        _castMask = Il2Cpp.FieldOffset(tool, "_castMask");
        _stats = Il2Cpp.FieldOffset(tool, "_stats");
        _equipSound = Il2Cpp.FieldOffset(tool, "_equipSound");
        _hitSound = Il2Cpp.FieldOffset(tool, "_hitSound");
        _damageSound = Il2Cpp.FieldOffset(tool, "_damageSound");
        _loopAudio = Il2Cpp.FieldOffset(tool, "_loopAudio");
        _hitParticle = Il2Cpp.FieldOffset(tool, "_hitParticle");
        _loopParticle = Il2Cpp.FieldOffset(tool, "_loopParticle");
        _rate = Il2Cpp.Method(tool, "GetHarvestRate", 0);
        _all = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "ToolSelector"), "get_All", 0);
        var stats = Il2Cpp.Class(asm, ns, "ToolStats");
        _reach = Il2Cpp.FieldOffset(stats, "Reach");
        _collectAnimation = Il2Cpp.FieldOffset(stats, "CollectionAnimation");
        _collectScale = Il2Cpp.FieldOffset(stats, "CollectScale");
        var sound = Il2Cpp.Class(asm, ns, "SoundEffect");
        _clips = Il2Cpp.FieldOffset(sound, "Clips");
        _volume = Il2Cpp.FieldOffset(sound, "Volume");
        _volumeDb = Il2Cpp.FieldOffset(sound, "VolumeVariationDb");
        _pitch = Il2Cpp.FieldOffset(sound, "Pitch");

        var manager = Il2Cpp.Class(asm, ns, "CarrotManagerBurst");
        _lodProfile = Il2Cpp.Method(manager, "get_SelectedLodProfile", 0);
        _terrain = Il2Cpp.FieldOffset(manager, "_terrain");
        _batchClass = Il2Cpp.Class(asm, ns, "CarrotPickupBatch");
        _batchCtor = Il2Cpp.Method(_batchClass, ".ctor", 1);
        _flyTo = Il2Cpp.Method(_batchClass, "FlyTo", 9);
        _animate = Il2Cpp.Method(_batchClass, "Animate", 2);
        _dispose = Il2Cpp.Method(_batchClass, "Dispose", 0);
        _getAudio = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "Game"), "get_Audio", 0);
        _playPull = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "AudioService"), "PlayCarrotPull", 2);

        _sourceClass = Il2Cpp.Class("UnityEngine.AudioModule", unity, "AudioSource");
        _getClip = Il2Cpp.Method(_sourceClass, "get_clip", 0);
        _setClip = Il2Cpp.Method(_sourceClass, "set_clip", 1);
        _getVolume = Il2Cpp.Method(_sourceClass, "get_volume", 0);
        _setVolume = Il2Cpp.Method(_sourceClass, "set_volume", 1);
        _getPitch = Il2Cpp.Method(_sourceClass, "get_pitch", 0);
        _setPitch = Il2Cpp.Method(_sourceClass, "set_pitch", 1);
        _play = Il2Cpp.Method(_sourceClass, "Play", 0);
        _stop = Il2Cpp.Method(_sourceClass, "Stop", 0);
        _isPlaying = Il2Cpp.Method(_sourceClass, "get_isPlaying", 0);
        _playOnce = Il2Cpp.Method(_sourceClass, "PlayOneShot", "UnityEngine.AudioClip", "System.Single");
        _setMixer = Il2Cpp.Method(_sourceClass, "set_outputAudioMixerGroup", 1);
        _setLoop = Il2Cpp.Method(_sourceClass, "set_loop", 1);
        _settings = [.. Settings.Select(s => Il2Cpp.Method(_sourceClass, "set_" + s.name, 1))];
        var particles = Il2Cpp.Class("UnityEngine.ParticleSystemModule", unity, "ParticleSystem");
        _playParticles = Il2Cpp.Method(particles, "Play", "System.Boolean");
        _stopParticles = Il2Cpp.Method(particles, "Stop", "System.Boolean");
        _particlesPlay = Il2Cpp.Method(particles, "get_isPlaying", 0);
        _particleCount = Il2Cpp.Method(particles, "get_particleCount", 0);
        _instantiate = Il2Cpp.Method(Il2Cpp.Class(core, unity, "Object"), "Instantiate", "UnityEngine.Object", "UnityEngine.Transform", "System.Boolean");
        _getParent = Il2Cpp.Method(Il2Cpp.Class(core, unity, "Transform"), "get_parent", 0);
        _scriptType = Il2Cpp.TypeObject(Il2Cpp.Class(core, unity, "MonoBehaviour"));
        _colliderType = Il2Cpp.TypeObject(Il2Cpp.Class("UnityEngine.PhysicsModule", unity, "Collider"));

        _onHitOrig = Hooks.Install(Il2Cpp.Method(tool, "OnHit", 3),
            (nint)(delegate* unmanaged<nint, byte, Vec3*, Vec3*, nint, void>)&OnHitHook, "Tool.OnHit");
    }

    // ---------------------------------------------------------------- what the others are told

    private static int _hits;
    private static bool _withCarrot;

    /// <summary>Tools only hit in the game of the player who holds them.</summary>
    [UnmanagedCallersOnly]
    private static void OnHitHook(nint self, byte damaged, Vec3* point, Vec3* normal, nint method)
    {
        (_hits, _withCarrot) = (_hits + 1, damaged != 0);
        ((delegate* unmanaged<nint, byte, Vec3*, Vec3*, nint, void>)_onHitOrig)(self, damaged, point, normal, method);
    }

    /// <summary>For PlayerState.Work, after Mod.LocalFlags.</summary>
    public static byte Work()
    {
        if (Groups.ToolEffects.Off) return 0;
        var (_, tool) = Mod.SelectedTool();
        return ToolWork.Pack(tool != 0 && *(byte*)(tool + _isStarted) != 0, _withCarrot, _hits);
    }

    // ---------------------------------------------------------------- once per frame

    /// <summary>local: this player's own, 0 outside the world.</summary>
    public static void Tick(Net net, nint local, float dt)
    {
        if (Groups.ToolEffects.Off || _broken && local == _local) return; // in another world it may work again
        try
        {
            if (local == 0 || local != _local)
            {
                (_local, _broken) = (local, false);
                Clear();
            }
            if (Mod.LocalLook() is not { } me) return;
            float now = Unity.RealTime;
            var ears = new Vec3(me.pos.X, me.pos.Y + 1.6f, me.pos.Z);
            foreach (var (id, f) in Friends)
            {
                if (net.Peers.TryGetValue(id, out var p) && InWorld(p)) continue;
                Drop(f);
                Friends.Remove(id);
            }
            int busy = 0;
            foreach (var peer in net.Peers.Values)
            {
                if (!InWorld(peer)) continue;
                ref var s = ref peer.Last;
                var at = new Vec3(s.Pos.X, s.Pos.Y + 1.3f, s.Pos.Z);
                if (!Friends.TryGetValue(peer.Id, out var f)) Friends[peer.Id] = f = new Friend { At = at, Tool = s.Tool, Kit = KitOf(s.Tool) };
                f.At = f.At.DistanceTo(at) < 20 ? Vec3.Lerp(f.At, at, Math.Min(1, dt * 12)) : at; // as its figure
                f.Metres = f.At.DistanceTo(ears);
                if (f.Tool != s.Tool || f.Kit.Tool == 0 && now >= f.NextKit) Change(f, s.Tool, ears, now);
                var (blows, lift) = Blows(f, now);
                f.Work.Step(s.Seq, s.Work, blows, lift, dt);
                if (Busy(f)) busy++;
            }
            foreach (var (id, f) in Friends) Play(f, net.Peers[id].Last, busy, ears, now, dt);
            Fly(now, dt);
        }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("the others' tools (neither heard nor seen any more in this world)", e);
            try { Clear(); } catch { }
        }
    }

    private static bool InWorld(Peer p) => p is { HasState: true, Look: not null } && (p.Last.Flags & (byte)Mod.StateFlags.InGame) != 0;
    private static bool Busy(Friend f) => f.Work.Idle < 0.5f && f.Metres < ToolWork.Far && Works(f);
    /// <summary>Its tool is one whose work is heard and seen here.</summary>
    private static bool Works(Friend f) => f.Tool is Hands or Fork or Vacuum or Rake && f.Kit.Tool != 0;

    /// <summary>Nothing of it goes on: another world, or the session is over.</summary>
    public static void Clear()
    {
        foreach (var f in Friends.Values) Drop(f);
        Friends.Clear();
        foreach (var kit in Kits.Values) Il2Cpp.Free(kit.Handle);
        Kits.Clear();
        Taken.Clear();
        _flyUntil = 0;
        if (_batch == 0) return;
        var batch = _batch;
        _batch = 0;
        try { Il2Cpp.Invoke(_dispose, Il2Cpp.Target(batch)); }
        finally { Il2Cpp.Free(batch); }
    }

    /// <summary>At the start of a world the tools may not be there yet: then it is asked again.</summary>
    private static Kit KitOf(byte type)
    {
        if (type > 8) return None; // none in the hands, or a propeller
        if (Kits.TryGetValue(type, out var kit)) return kit;
        var (selector, _) = Mod.SelectedTool();
        if (selector != 0)
            foreach (var t in Il2Cpp.ListSpan(Il2Cpp.Invoke(_all, selector)))
                if (t != 0 && *(int*)(t + _type) == type) return Kits[type] = new Kit { Handle = Il2Cpp.Pin(t), Tool = t };
        return None;
    }

    private static readonly Kit None = new();

    private static void Change(Friend f, byte tool, Vec3 ears, float now)
    {
        bool other = f.Tool != tool;
        (f.Tool, f.Kit, f.NextKit) = (tool, KitOf(tool), now + 1);
        if (!other) return;
        Hush(f);
        if (f.Kit.Tool == 0 || now < f.NextEquip) return;
        f.NextEquip = now + 0.25f; // also for whoever turns the wheel
        f.Equips++;
        if (f.Metres < ToolWork.Far) Once(f, *(nint*)(f.Kit.Tool + _equipSound), ToolWork.Loudness(f.Metres) * Open(f, ears, now), now);
    }

    /// <summary>How often the tool strikes, and how long the first blow takes to come, as the animations of the game's fork and rake have
    /// it. Those take a second and go as much faster as the tool harvests.</summary>
    private static (float blows, float lift) Blows(Friend f, float now)
    {
        if (f.Tool == Vacuum) return (-1, 0);
        if (f.Tool is not (Fork or Rake) || f.Kit.Tool == 0) return (0, 0);
        if (now >= f.Kit.NextLook) // upgrades and bonuses change it
        {
            f.Kit.NextLook = now + 1;
            f.Kit.Blows = Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_rate, f.Kit.Tool));
        }
        return (f.Kit.Blows, f.Tool == Fork ? 0.25f : 0.5f);
    }

    // ---------------------------------------------------------------- sounds

    private static void Play(Friend f, in PlayerState s, int busy, Vec3 ears, float now, float dt)
    {
        if (f.Object != 0 && !Unity.Alive(f.Object)) Drop(f); // gone with its scene
        float loud = 0;
        if (Busy(f))
        {
            int nearer = 0;
            foreach (var o in Friends.Values) if (o != f && o.Metres < f.Metres && Busy(o)) nearer++;
            loud = ToolWork.Loudness(f.Metres) * ToolWork.Among(nearer, busy);
            if (loud > 0) loud *= Open(f, ears, now);
        }
        Hum(f, f.Work.Running ? loud : 0, dt);
        if (f.Work.Hit && Works(f))
        {
            f.Hits++;
            if (loud > 0 && now >= f.NextHit)
            {
                f.NextHit = now + 0.1f;
                Once(f, *(nint*)(f.Kit.Tool + _hitSound), loud, now);
                if (f.Work.WithCarrot) Once(f, *(nint*)(f.Kit.Tool + _damageSound), loud, now);
            }
            if (f.Metres < SeenTo && now >= f.NextDust) Dust(f, s, now);
        }
        if (f.Object != 0 && (f.Humming || now < f.SoundUntil)) Unity.SetPosition(f.Place, f.At);
        if (now < f.FlyUntil) Unity.SetPosition(f.Nozzle, f.Figure?.Mouth is { } mouth && Unity.Alive(mouth) ? Unity.GetPosition(mouth) : Ahead(f.At, s, 0.4f));
    }

    /// <summary>1, or less with a hill or the roof of the cave in between. Asked for when it is to be heard, three times a second.</summary>
    private static float Open(Friend f, Vec3 ears, float now)
    {
        if (now < f.NextLook) return f.Open;
        f.NextLook = now + 0.3f;
        // From the higher one down: the ground is solid from above only.
        var (from, to) = f.At.Y > ears.Y ? (f.At, ears) : (ears, f.At);
        float far = from.DistanceTo(to);
        return f.Open = far > 1 && Unity.Hit(from, new((to.X - from.X) / far, (to.Y - from.Y) / far, (to.Z - from.Z) / far), far, Solid, triggers: false) != null ? Muffled : 1;
    }

    /// <summary>The sound of a tool that goes on while it runs, turned up and down quickly rather than switched.</summary>
    private static void Hum(Friend f, float loud, float dt)
    {
        var own = loud > 0 ? *(nint*)(f.Kit.Tool + _loopAudio) : 0;
        if (own == 0) loud = 0;
        if (loud <= 0 && !f.Humming) return;
        f.Volume += Math.Clamp(loud - f.Volume, -4 * dt, 4 * dt);
        if (f.Volume <= 0 && loud <= 0) { Hush(f); return; }
        if (!f.Humming)
        {
            var clip = Il2Cpp.Invoke(_getClip, own);
            if (clip == 0) return;
            Make(f);
            f.Full = Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_getVolume, own));
            Il2Cpp.Invoke(_setClip, f.Loop, clip);
            Set(_setPitch, f.Loop, Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_getPitch, own)));
            Set(_setVolume, f.Loop, f.Volume * f.Full);
            Il2Cpp.Invoke(_play, f.Loop);
            f.Humming = true;
        }
        else Set(_setVolume, f.Loop, f.Volume * f.Full);
    }

    private static void Hush(Friend f)
    {
        f.Volume = 0;
        if (!f.Humming) return;
        f.Humming = false;
        if (Unity.Alive(f.Object)) Il2Cpp.Invoke(_stop, f.Loop);
    }

    /// <summary>sound: a SoundEffect of the game, or 0.</summary>
    private static void Once(Friend f, nint sound, float loud, float now)
    {
        if (sound == 0 || loud < 0.005f) return;
        var clips = Il2Cpp.ArraySpan<nint>(*(nint*)(sound + _clips));
        if (clips.Length == 0 || clips[Random.Shared.Next(clips.Length)] is not (not 0 and var clip)) return;
        Make(f);
        var source = f.Once[f.Turn ^= 1];
        Set(_setPitch, source, Between((float*)(sound + _pitch)));
        float volume = *(float*)(sound + _volume) * MathF.Pow(10, Between((float*)(sound + _volumeDb)) / 20) * loud;
        Il2Cpp.Invoke(_playOnce, source, clip, (nint)(&volume));
        f.SoundUntil = now + 1.5f;
        f.Sounds++;
        f.Said = clip;
    }

    private static float Between(float* two) => two[0] + (two[1] - two[0]) * Random.Shared.NextSingle();
    private static void Set<T>(nint method, nint obj, T value) where T : unmanaged => Il2Cpp.Invoke(method, obj, (nint)(&value));

    // ---------------------------------------------------------------- what is made for a friend

    private static void Make(Friend f)
    {
        if (f.Object != 0) return;
        nint Keep(nint made) { f.Kept.Add(Il2Cpp.Pin(made)); return made; }
        nint Child(string name)
        {
            var t = Keep(Unity.GameObjectTransform(Keep(Unity.NewGameObject(name))));
            Unity.SetParent(t, f.Place, false);
            return t;
        }
        var go = Keep(Unity.NewGameObject("QCMP_Tool"));
        f.Place = Keep(Unity.GameObjectTransform(go));
        f.Object = go;
        Unity.SetPosition(f.Place, f.At);
        (f.Aim, f.Nozzle) = (Child("Aim"), Child("Nozzle"));
        var mixer = ModSounds.Mixer(ModSounds.Tools);
        nint Source(bool loop)
        {
            var source = Keep(Unity.AddComponent(go, _sourceClass));
            if (mixer != 0) Il2Cpp.Invoke(_setMixer, source, mixer);
            Set(_setLoop, source, loop ? 1 : 0);
            for (int i = 0; i < Settings.Length; i++) Set(_settings[i], source, Settings[i].value);
            return source;
        }
        f.Loop = Source(true);
        for (int i = 0; i < f.Once.Length; i++) f.Once[i] = Source(false);
    }

    private static void Drop(Friend f)
    {
        Hush(f);
        if (Unity.Alive(f.Object)) Unity.Destroy(f.Object);
        foreach (var handle in f.Kept) Il2Cpp.Free(handle);
        f.Kept.Clear();
        f.Object = f.Place = f.Loop = f.Aim = f.Nozzle = 0;
        f.SoundUntil = f.FlyUntil = 0;
        Array.Clear(f.Dust);
    }

    // ---------------------------------------------------------------- particles

    private static (Vec3 eyes, Vec3 way) Sight(in PlayerState s)
    {
        bool low = (s.Flags & (byte)Mod.StateFlags.Crouched) != 0;
        var (sy, cy) = MathF.SinCos(s.Yaw * (MathF.PI / 180));
        var (sp, cp) = MathF.SinCos(s.Pitch * (MathF.PI / 180));
        return (new(s.Pos.X, s.Pos.Y + (low ? 1.1f : OwnBody.StandingEye), s.Pos.Z), new(sy * cp, -sp, cy * cp));
    }

    private static Vec3 Ahead(Vec3 at, in PlayerState s, float far)
    {
        var (_, way) = Sight(s);
        return new(at.X + way.X * far, at.Y + way.Y * far, at.Z + way.Z * far);
    }

    /// <summary>What flies up where the tool hits: there is one of it for each tool of a friend, as the game has it.</summary>
    private static void Dust(Friend f, in PlayerState s, float now)
    {
        var tool = f.Kit.Tool;
        var own = *(nint*)(tool + _hitParticle);
        if (own == 0 || f.Dust[f.Tool] < 0) return;
        f.NextDust = now + 0.2f; // the vacuum hits 20 times a second
        Make(f);
        if (f.Dust[f.Tool] == 0)
        {
            var copy = Copy(own, f.Aim);
            f.Dust[f.Tool] = copy == 0 ? -1 : copy;
            if (copy == 0) return;
            f.Kept.Add(Il2Cpp.Pin(copy));
            Unity.SetLocalPosition(Unity.ComponentTransform(copy), default); // the game's own stays where it was last
        }
        var (eyes, way) = Sight(s);
        float reach = *(float*)(*(nint*)(tool + _stats) + _reach);
        Unity.SetPosition(f.Aim, Unity.Hit(eyes, way, reach + 1, *(int*)(tool + _castMask), triggers: false) ?? Ahead(eyes, s, reach));
        Unity.SetRotation(f.Aim, Unity.Euler(s.Pitch, s.Yaw, 0));
        Run(f.Dust[f.Tool], true);
    }

    /// <summary>A copy of a ParticleSystem with those below it, or 0. Not if something in there could do anything to the world.</summary>
    public static nint Copy(nint particles, nint parent)
    {
        if (!Unity.Alive(particles)) return 0;
        if (!OnlyLooks(Unity.ComponentGameObject(particles)))
        {
            Log.Warn($"particles '{Probe.Name(particles)}' have more on them than that: not copied");
            return 0;
        }
        byte stays = 0;
        var copy = Il2Cpp.Invoke(_instantiate, 0, particles, parent, (nint)(&stays));
        Unity.SetActive(Unity.ComponentGameObject(copy), true);
        return copy;
    }

    private static bool OnlyLooks(nint go)
    {
        foreach (var type in (ReadOnlySpan<nint>)[_scriptType, _colliderType])
            if (Il2Cpp.ArrayData(Probe.GetComponents(go, type, recursive: true)).count > 0) return false;
        return true;
    }

    public static void Run(nint particles, bool on) { byte below = 1; Il2Cpp.Invoke(on ? _playParticles : _stopParticles, particles, (nint)(&below)); }

    /// <summary>A copy of the vacuum's whirl of air, where it is on this player's own, or 0.</summary>
    public static nint NewWhirl()
    {
        if (_broken || Groups.ToolEffects.Off || KitOf(Vacuum).Tool is not (not 0 and var tool)) return 0;
        var own = *(nint*)(tool + _loopParticle);
        return own == 0 || !Unity.Alive(own) ? 0 : Copy(own, Il2Cpp.Invoke(_getParent, Unity.ComponentTransform(own)));
    }

    /// <summary>Every frame for each figure, before it moves. hidden: this player stands in it.</summary>
    public static void Show(byte id, RemoteAvatar av, bool hidden, float dt)
    {
        var f = Friends.GetValueOrDefault(id);
        av.Swing = f?.Work.Swing ?? -1;
        av.Whirl(f is { Tool: Vacuum, Work.Running: true, Metres: < SeenTo } && !hidden, dt);
        if (f != null) f.Figure = av;
    }

    // ---------------------------------------------------------------- carrots

    /// <summary>A carrot that this player took would be seen. Of many at once that holds for the first.</summary>
    public static bool Sees(byte player) => Taken.Count < MostTaken && Friends.TryGetValue(player, out var f) && f.Metres < SeenTo;

    /// <summary>Another player took this carrot, and now it goes from here. What is told of it is faster than what the tool does, which
    /// says whether it was the player at all: what the robots in their game take goes by their name, too. So it waits a moment.</summary>
    public static void Took(byte by, nint manager, Vec3 at, Quat turned, float size, bool planted) =>
        Taken.Add((by, manager, at, turned, size, planted, Unity.RealTime + 0.2f));

    private static void Fly(float now, float dt)
    {
        for (int i = Taken.Count - 1; i >= 0; i--)
        {
            var t = Taken[i];
            if (!Friends.TryGetValue(t.by, out var f) || !Works(f)) { Taken.RemoveAt(i); continue; }
            bool works = f.Work.Idle < 0.3f;
            if (!works && now < t.until) continue;
            Taken.RemoveAt(i);
            if (!works || !Sync.IsManager(t.manager)) continue;
            var stats = *(nint*)(f.Kit.Tool + _stats);
            var how = *(nint*)(stats + _collectAnimation);
            if (f.At.DistanceTo(t.at) > *(float*)(stats + _reach) + 4 || !Unity.Alive(how)) continue;
            if (_batch == 0)
            {
                var made = Il2Cpp.New(_batchClass);
                _batch = Il2Cpp.Pin(made);
                Il2Cpp.Invoke(_batchCtor, made, 0); // nobody has to be told when they arrive
            }
            Make(f);
            if (now >= f.FlyUntil) Unity.SetPosition(f.Nozzle, f.At); // Play moves it from the next frame on
            f.FlyUntil = _flyUntil = now + 3;
            Vec3 at = t.at, size = new(t.size, t.size, t.size), end = *(Vec3*)(stats + _collectScale);
            var turned = t.turned;
            int noField = -1;
            Il2Cpp.Invoke(_flyTo, Il2Cpp.Target(_batch), Il2Cpp.Invoke(_lodProfile, t.manager), *(nint*)(t.manager + _terrain), (nint)(&at), (nint)(&turned), (nint)(&size),
                (nint)(&noField), f.Nozzle, how, (nint)(&end));
            f.Flown++;
            if (!t.planted) continue;
            // The pop of a carrot that leaves the ground. The game takes care itself that many at once stay bearable, and the near ones come first.
            byte hands = (byte)(f.Tool == Hands ? 1 : 0);
            if (Il2Cpp.Invoke(_getAudio, 0) is not 0 and var audio) Il2Cpp.Invoke(_playPull, audio, (nint)(&at), (nint)(&hands));
        }
        if (now >= _flyUntil) return;
        byte draw = 1;
        Il2Cpp.Invoke(_animate, Il2Cpp.Target(_batch), (nint)(&dt), (nint)(&draw));
    }

    // ---------------------------------------------------------------- for the tests

    public static void WriteState(Utf8JsonWriter w, byte id)
    {
        if (!Friends.TryGetValue(id, out var f)) return;
        w.WriteStartObject("tool_work");
        w.WriteBoolean("runs", f.Work.Running);
        w.WriteNumber("metres", Math.Round(f.Metres, 1));
        w.WriteNumber("open", f.Open);
        w.WriteNumber("hits", f.Hits);
        w.WriteNumber("equips", f.Equips);
        w.WriteNumber("sounds", f.Sounds);
        w.WriteNumber("flown", f.Flown);
        bool made = f.Object != 0 && Unity.Alive(f.Object);
        w.WriteBoolean("made", made);
        bool hums = made && Is(_isPlaying, f.Loop);
        w.WriteBoolean("hums", hums);
        if (hums)
        {
            w.WriteNumber("volume", Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_getVolume, f.Loop)));
            w.WriteString("clip", Probe.Name(Il2Cpp.Invoke(_getClip, f.Loop)));
        }
        w.WriteBoolean("rings", made && f.Once.Any(o => Is(_isPlaying, o)));
        w.WriteString("said", Unity.Alive(f.Said) ? Probe.Name(f.Said) : "");
        if (made) w.WriteVec("from", Unity.GetPosition(f.Place));
        if (made) w.WriteVec("aim", Unity.GetPosition(f.Aim));
        w.WriteBoolean("only_looks", !made || OnlyLooks(f.Object));
        w.WriteNumber("dust", made ? f.Dust.Where(d => d > 0).Sum(Count) : 0);
        w.WriteEndObject();
    }

    private static bool Is(nint method, nint obj) => Il2Cpp.Flag(method, obj);
    public static int Count(nint particles) => Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_particleCount, particles));
    public static bool Runs(nint particles) => Is(_particlesPlay, particles);

    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteNumber("tool_hits", _hits);
        w.WriteBoolean("tool_effects_broken", _broken);
    }
}

/// <summary>What the copy of a tool does in an avatar's paw.</summary>
internal sealed unsafe partial class RemoteAvatar
{
    /// <summary>How far the tool is between two blows, below 0: not known.</summary>
    public float Swing = -1;

    private nint _whirl, _mouth, _fan; // of the vacuum: gchandles of its particles, where those are, and what turns
    private bool _whirls;
    private float _fanAt;

    /// <summary>A Transform where carrots fly to, 0 without.</summary>
    public nint Mouth => Il2Cpp.Target(_mouth);

    /// <summary>The mesh goes on the object this returns. One that turns needs its own below the part: that keeps how it sits in the tool.</summary>
    private nint ForMesh(nint source, nint part)
    {
        if (Probe.Name(source) != "SM_CarrotVac_Fan") return part;
        var turns = Unity.NewGameObject("Fan");
        var t = Unity.GameObjectTransform(turns);
        Unity.SetParent(t, Unity.GameObjectTransform(part), false);
        _fan = Il2Cpp.Pin(t);
        return turns;
    }

    /// <summary>While the copy is still where this player holds the tool.</summary>
    private void AddWhirl(nint holder)
    {
        try
        {
            var copy = ToolEffects.NewWhirl();
            if (copy == 0) return;
            var t = Unity.ComponentTransform(copy);
            Unity.SetParent(t, holder, true);
            (_whirl, _mouth) = (Il2Cpp.Pin(copy), Il2Cpp.Pin(t));
        }
        catch (Exception e) { Mod.LogOnce("the whirl of a vacuum", e); }
    }

    private void DropWhirl()
    {
        foreach (var handle in (ReadOnlySpan<nint>)[_whirl, _mouth, _fan]) Il2Cpp.Free(handle);
        _whirl = _mouth = _fan = 0;
        _whirls = false;
    }

    public void Whirl(bool on, float dt)
    {
        try
        {
            if (on != _whirls && _whirl != 0)
            {
                ToolEffects.Run(Il2Cpp.Target(_whirl), on);
                _whirls = on;
            }
            if (!on || _fan == 0) return;
            _fanAt = (_fanAt + 720 * dt) % 360; // as the game's animation does
            Unity.SetLocalRotation(Il2Cpp.Target(_fan), Unity.Euler(-_fanAt, 0, 0));
        }
        catch (Exception e)
        {
            DropWhirl(); // the figure goes on without
            Mod.LogOnce("the whirl of a vacuum", e);
        }
    }

    /// <summary>For the tests: how many particles the whirl has, -1 without one.</summary>
    public int WhirlParticles => _whirl == 0 ? -1 : ToolEffects.Count(Il2Cpp.Target(_whirl));
    public bool Whirls => _whirl != 0 && ToolEffects.Runs(Il2Cpp.Target(_whirl));
}

internal static unsafe partial class Sync
{
    public static bool IsManager(nint manager)
    {
        RefreshManagers();
        foreach (var (handle, _) in _managerCache) if (Il2Cpp.Target(handle) == manager) return true;
        return false;
    }

    /// <summary>A carrot is about to go from here. If another player took it, and is near, it flies to their tool (ToolEffects).
    /// moving: one in the air; chunk, index: where it lies, if that is known.</summary>
    private static void ShowTaken(nint manager, int pid, bool planted = false, nint moving = 0, nint chunk = 0, int index = 0)
    {
        if (!GoneForAll.TryGetValue((manager, pid), out byte by) || !ToolEffects.Sees(by)) return;
        try // it has to go whatever happens here
        {
            if (moving == 0 && chunk == 0) (chunk, index) = FindCarrot(manager, pid);
            if (moving == 0 && chunk == 0) return;
            var at = moving != 0 ? PoseOf(moving) : PoseAt(chunk, index);
            ToolEffects.Took(by, manager, at.Pos, at.Rot, at.Scale, planted);
        }
        catch (Exception e) { LogOnceSync("a carrot on its way to another player", e); }
    }
}
