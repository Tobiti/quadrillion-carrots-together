using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Mandragoras (the creatures that sleep in fields, scream, run and can be caught). The game keeps the live ones in
/// WorldService._mandragoraSpawns by save id. The host runs their AI and streams pose, animation and sleeping/dead state;
/// a client turns a creature's own AI off once the host streams it and follows. Hits on a creature the host drives go
/// to the host. Catching one (it's dead and someone picks it up) removes it for everyone; only the catcher gets it.
/// The game places new creatures at random, so a connected client places none of its own: it creates the host's
/// creatures, under the host's ids, as the host streams them. The host runs the creatures near every player, and each
/// one reacts to the player closest to it. Whoever digs one up gets the game's jump scare, on their own screen only;
/// the others hear it scream where it stands.
/// </summary>
internal static unsafe partial class Sync
{

    private static readonly Dictionary<nint, Puppet> MandraPuppets = new();
    /// <summary>Creatures caught lately, by anyone: when, and whether it was the player here who got it.</summary>
    private static readonly Dictionary<string, (float At, bool Here)> MandrasCaught = new();
    private static nint _mandraCatchOrig;
    private static int _mandraCatchThisOff, _mandraSaveRemovedOff;
    public static long CatchesAnnounced, CatchesRefused, CatchesGivenBack;
    private static nint _spawnMandragora, _closestSpawnArea, _spawnMandragorasOrig;
    public static long CreaturesSpawnedFromHost, CreatureSpawnsSkipped;
    private static nint _mandraUpdateOrig, _mandraLateUpdateOrig, _mandraDamageOrig, _mandraDamage1Orig, _mandraDamage2;
    private static int _wsMandragorasOff, _wsMandragoraSpawnsOff, _mandraAnimatorOff, _mandraAgentOff, _mandraCollectedOff;
    private static nint _screamerOrig, _creatureAudioPlay;
    private static int _mandraWakeSoundOff, _mandraDiscoveredOff;
    private static nint _setBool, _setFloat, _mandraParams;
    private static int _animSleep, _animSpeed, _animDead; // kept: the animator's own settings
    private static bool _dugUpElsewhere;                                // kept: true within one call. Host: the creature being hit wakes up because of another player
    private static readonly Dictionary<string, float> _dugUpHere = new(); // client: when the player here woke it up. kept: each only counts for seconds (DugUpHere)
    public static int ScreamersShown;
    private static float _nextCreatureStream;
    public static long CreaturePosesApplied, CreatureHitsForwarded;

    private static void InitCreatures()
    {
        _wsMandragorasOff = Il2Cpp.TableField<nint, nint>(_worldServiceClass, "_mandragoras");
        _wsMandragoraSpawnsOff = Il2Cpp.TableField<nint, nint>(_worldServiceClass, "_mandragoraSpawns");
        _mandraAnimatorOff = Il2Cpp.FieldOffset(_mandragoraClass, "Animator");
        _mandraAgentOff = Il2Cpp.FieldOffset(_mandragoraClass, "Agent");
        _mandraCollectedOff = Il2Cpp.FieldOffset(_mandragoraClass, "_collected");
        _mandraWakeSoundOff = Il2Cpp.FieldOffset(_mandragoraClass, "WakeUpSource");
        _mandraDiscoveredOff = Il2Cpp.FieldOffset(_mandragoraClass, "<IsDiscoveredOnMap>k__BackingField");
        _creatureAudioPlay = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.AudioModule", "UnityEngine", "AudioSource"), "Play", 0);
        _screamerOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "MandragoraScreamer"), "Play", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&ScreamerHook, "MandragoraScreamer.Play");
        var animator = Il2Cpp.Class("UnityEngine.AnimationModule", "UnityEngine", "Animator");
        _setBool = Il2Cpp.Method(animator, "SetBool", "System.Int32", "System.Boolean");
        _setFloat = Il2Cpp.Method(animator, "SetFloat", "System.Int32", "System.Single");
        _mandraParams = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.AI", "MandragoraAnimations");
        _spawnMandragora = Il2Cpp.Method(_worldServiceClass, "SpawnMandragora", 3);
        _closestSpawnArea = Il2Cpp.Method(_worldServiceClass, "GetClosestSpawnArea", 1);
        _spawnMandragorasOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "SpawnMandragoras", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&SpawnMandragorasHook, "WorldService.SpawnMandragoras");
        _activateMandragora = Il2Cpp.Method(_worldServiceClass, "ActivateMandragora", 1);
        _fieldContains = Il2Cpp.Method(_fieldClass, "ContainsPosition", 1);
        _populationOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "UpdateMandragoraPopulation", 3),
            (nint)(delegate* unmanaged<nint, Vec3*, nint, int*, nint, void>)&PopulationHook, "WorldService.UpdateMandragoraPopulation");
        _mandraDamage2 = Il2Cpp.Method(_mandragoraClass, "ReceiveDamage", "System.Single", "System.Boolean");
        _mandraUpdateOrig = Hooks.Install(Il2Cpp.Method(_mandragoraClass, "Update", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&MandraUpdateHook, "Mandragora.Update");
        _mandraLateUpdateOrig = Hooks.Install(Il2Cpp.Method(_mandragoraClass, "LateUpdate", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&MandraLateUpdateHook, "Mandragora.LateUpdate");
        _mandraDamage1Orig = Hooks.Install(Il2Cpp.Method(_mandragoraClass, "ReceiveDamage", "System.Single"), // most tools
            (nint)(delegate* unmanaged<nint, float, nint, float>)&MandraDamage1Hook, "Mandragora.ReceiveDamage(float)");
        _mandraDamageOrig = Hooks.Install(_mandraDamage2, // grenades
            (nint)(delegate* unmanaged<nint, float, byte, nint, float>)&MandraDamageHook, "Mandragora.ReceiveDamage(float,bool)");
        // What Mandragora.Interact runs once the pickup is done: +1 mandragora, then the creature is destroyed.
        var done = Il2Cpp.Nested(_mandragoraClass, "Interact");
        _mandraCatchThisOff = Il2Cpp.FieldOffset(done, "<>4__this");
        var save = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "MandragoraSave");
        _mandraSaveRemovedOff = Il2Cpp.FieldOffset(save, "Removed");
        _mandraSavePosOff = Il2Cpp.FieldOffset(save, "Position");
        _mandraSaveActivityOff = Il2Cpp.FieldOffset(save, "Activity");
        _mandraCatchOrig = Hooks.Install(Il2Cpp.Method(done, "Caught", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&MandraCatchHook, "Mandragora caught");
    }

    /// <summary>The lever brings dead ones back, and they keep their ids.</summary>
    private static void ForgetCaught() => MandrasCaught.Clear();

    private static bool CaughtLately(string id) => MandrasCaught.TryGetValue(id, out var c) && Unity.RealTime - c.At < TwiceMs / 1000f;

    /// <summary>
    /// The player here catches a creature. Told to the others from here: the game destroys the creature at the end of the
    /// same frame, so looking for caught ones once a frame (as before 1.1.4) missed most of them, and everyone got one.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void MandraCatchHook(nint self, nint method)
    {
        try
        {
            if (_net != null)
            {
                var m = *(nint*)(self + _mandraCatchThisOff);
                if (m == 0 || !Unity.Alive(m) || *(byte*)(m + _mandraCollectedOff) != 0)
                {
                    CatchesRefused++;
                    Log.Info("creature: someone else caught it first");
                    return;
                }
                if (LiveMandragoras().FirstOrDefault(kv => kv.Value == m).Key is string id) AnnounceCatch(id);
                else Log.Warn("creature: caught one without an id; the others aren't told");
            }
        }
        catch (Exception e) { Log.Error("Mandragora catch hook", e); }
        ((delegate* unmanaged<nint, nint, void>)_mandraCatchOrig)(self, method);
    }

    private static void AnnounceCatch(string id)
    {
        if (CaughtLately(id)) return;
        MandrasCaught[id] = (Unity.RealTime, true);
        CatchesAnnounced++;
        Log.Info($"creature {id} caught here: telling the others");
        Send(Ev.MandraCaught, w => w.Write(id));
    }

    /// <summary>The save entries of the creatures, by id; also those not spawned here because nobody is near them.</summary>
    private static void MarkRemoved(string id)
    {
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (world == 0) return;
        foreach (var (key, spawn) in DictEntries(*(nint*)(world + _wsMandragoraSpawnsOff)))
        {
            if (Il2Cpp.ReadString(key) != id) continue;
            var state = *(nint*)(spawn + Il2Cpp.FieldOffset(Il2Cpp.ObjectClass(spawn), "State"));
            if (state != 0) *(byte*)(state + _mandraSaveRemovedOff) = 1; // saved, and never spawned again
            return;
        }
    }

    /// <summary>
    /// The game places new creatures at random, so a client's would never match the host's. A connected client
    /// skips its own random placement and gets the host's creatures from the host's stream instead.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void SpawnMandragorasHook(nint self, nint method)
    {
        if (_net != null && !_net.IsHost) { CreatureSpawnsSkipped++; return; }
        ((delegate* unmanaged<nint, nint, void>)_spawnMandragorasOrig)(self, method);
    }

    /// <summary>The game only knows one player, and lets go of the sleeping creatures far from them: on the host, not of
    /// those another player is close to.</summary>
    [UnmanagedCallersOnly]
    private static void PopulationHook(nint self, Vec3* player, nint field, int* budget, nint method)
    {
        List<nint>? awake = null;
        try
        {
            if (_net is { IsHost: true } && OtherPlayers() is { Count: > 0 } others)
                foreach (var (_, spawn) in DictEntries(*(nint*)(self + _wsMandragoraSpawnsOff)))
                {
                    var m = *(nint*)(spawn + SpawnActorOff(spawn));
                    if (m == 0 || *(byte*)(m + _mandraSleepingOff) == 0 || !Unity.Alive(m)) continue;
                    var pos = Pos(m);
                    if (!others.Any(o => o.pos.DistanceTo(pos) < CreatureReleaseDistance)) continue;
                    *(byte*)(m + _mandraSleepingOff) = 0;
                    (awake ??= []).Add(m);
                }
        }
        catch (Exception e) { LogOnceSync("UpdateMandragoraPopulation hook", e); }
        ((delegate* unmanaged<nint, Vec3*, nint, int*, nint, void>)_populationOrig)(self, player, field, budget, method);
        if (awake != null) foreach (var m in awake) *(byte*)(m + _mandraSleepingOff) = 1;
    }

    /// <summary>Host: brings up the creatures close to the other players, by the game's own rule for its player
    /// (those awake, and those asleep in the field the player is in). A few at a time.</summary>
    private static void WakeForOthers(nint world)
    {
        var others = OtherPlayers();
        if (others.Count == 0) return;
        int budget = 3;
        foreach (var (_, spawn) in DictEntries(*(nint*)(world + _wsMandragoraSpawnsOff)))
        {
            int actor = SpawnActorOff(spawn);
            if (*(nint*)(spawn + actor) is not 0 and var m && Unity.Alive(m)) continue;
            var save = *(nint*)(spawn + _spawnStateOff);
            if (save == 0 || *(byte*)(save + _mandraSaveRemovedOff) != 0) continue;
            var pos = *(Vec3*)(save + _mandraSavePosOff);
            bool awake = *(int*)(save + _mandraSaveActivityOff) is >= 1 and <= 3;
            foreach (var (_, at) in others)
            {
                if (at.DistanceTo(pos) > CreatureWakeDistance || !(awake || InField(*(nint*)(spawn + _spawnFieldOff), at))) continue;
                Il2Cpp.Invoke(_activateMandragora, world, spawn);
                CreaturesWokenForOthers++;
                if (--budget == 0) return;
                break;
            }
        }
    }

    /// <summary>Brings up a creature this game knows and doesn't have out yet: one another player hit or woke.</summary>
    private static nint ActivateById(string id)
    {
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (world == 0) return 0;
        foreach (var (key, spawn) in DictEntries(*(nint*)(world + _wsMandragoraSpawnsOff)))
        {
            if (Il2Cpp.ReadString(key) != id) continue;
            SpawnActorOff(spawn);
            var save = *(nint*)(spawn + _spawnStateOff);
            return save == 0 || *(byte*)(save + _mandraSaveRemovedOff) != 0 ? 0 : Il2Cpp.Invoke(_activateMandragora, world, spawn);
        }
        return 0;
    }

    private static bool InField(nint field, Vec3 at) =>
        field != 0 && Unity.Alive(field) && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_fieldContains, field, (nint)(&at))) != 0;

    /// <summary>Host: for the creature's (or the boss's) next step, the game's player is the closest one of us.</summary>
    private static bool AimAtNearest(nint component)
    {
        if (_net is not { IsHost: true } || OtherPlayers() is not { Count: > 0 } others || Mod.LivePlayer() is not (not 0 and var me)) return false;
        var pos = Pos(component);
        float best = PlayerPosition(me).DistanceTo(pos);
        Vec3? closest = null;
        foreach (var (_, at) in others)
            if (at.DistanceTo(pos) is var d && d < best) (best, closest) = (d, at);
        PlayerSeemsAt = closest;
        return closest != null;
    }

    private static bool IsMandraPuppet(nint m) => MandraPuppets.TryGetValue(m, out var p) && p.Puppeted;

    [UnmanagedCallersOnly]
    private static void MandraUpdateHook(nint self, nint method)
    {
        if (IsMandraPuppet(self)) return;
        bool aimed = false;
        try { aimed = AimAtNearest(self); }
        catch (Exception e) { LogOnceSync("Mandragora.Update hook", e); }
        try { ((delegate* unmanaged<nint, nint, void>)_mandraUpdateOrig)(self, method); }
        finally { if (aimed) PlayerSeemsAt = null; }
    }

    [UnmanagedCallersOnly]
    private static void MandraLateUpdateHook(nint self, nint method)
    {
        if (IsMandraPuppet(self)) return;
        ((delegate* unmanaged<nint, nint, void>)_mandraLateUpdateOrig)(self, method);
    }

    /// <summary>The jump scare is for the player who dug the creature up, not for the host that runs it.</summary>
    [UnmanagedCallersOnly]
    private static void ScreamerHook(nint self, nint mandragora, nint method)
    {
        if (_dugUpElsewhere) return;
        ScreamersShown++;
        ((delegate* unmanaged<nint, nint, nint, void>)_screamerOrig)(self, mandragora, method);
    }

    private static bool DugUpHere(string id) => _dugUpHere.TryGetValue(id, out var at) && Unity.RealTime - at < 5f;

    /// <summary>
    /// The host owns this creature's health: the hit is sent there instead of applied here. Except that a hit on a sleeping
    /// one also runs here: it hurts nothing, and does what the game does for the player who digs one up (jump scare,
    /// scream, map). From then on the creature follows the host's as before.
    /// </summary>
    private static bool HitSentToHost(nint self, float damage, byte lethal)
    {
        try
        {
            if (_net == null || _net.IsHost || _applyingRemote || LiveMandragoras().FirstOrDefault(kv => kv.Value == self).Key is not string id) return false;
            Send(Ev.MandraDamage, w => { w.Write(id); w.Write(damage); w.Write(lethal); });
            CreatureHitsForwarded++;
            if (*(byte*)(self + _mandraSleepingOff) == 0 || DugUpHere(id)) return true;
            _dugUpHere[id] = Unity.RealTime;
            return false;
        }
        catch (Exception e) { Log.Error("Mandragora.ReceiveDamage hook", e); return false; }
    }

    [UnmanagedCallersOnly]
    private static float MandraDamage1Hook(nint self, float damage, nint method) => HitSentToHost(self, damage, 0) ? 0
        : ((delegate* unmanaged<nint, float, nint, float>)_mandraDamage1Orig)(self, damage, method);

    [UnmanagedCallersOnly]
    private static float MandraDamageHook(nint self, float damage, byte lethal, nint method)
    {
        if (HitSentToHost(self, damage, lethal)) return 0;
        return ((delegate* unmanaged<nint, float, byte, nint, float>)_mandraDamageOrig)(self, damage, lethal, method);
    }

    private const float CreatureWakeDistance = 90f, CreatureReleaseDistance = 100f; // the game's own
    private static nint _activateMandragora, _fieldContains, _populationOrig;
    private static int _spawnActorOff = -1, _spawnStateOff, _spawnFieldOff, _mandraSavePosOff, _mandraSaveActivityOff;
    public static long CreaturesWokenForOthers;

    private static int SpawnActorOff(nint spawn)
    {
        if (_spawnActorOff > 0) return _spawnActorOff;
        var klass = Il2Cpp.ObjectClass(spawn);
        _spawnStateOff = Il2Cpp.FieldOffset(klass, "State");
        _spawnFieldOff = Il2Cpp.FieldOffset(klass, "Field");
        return _spawnActorOff = Il2Cpp.FieldOffset(klass, "Actor");
    }

    /// <summary>
    /// The spawned creatures, by save id. WorldService._mandragoras stays empty in this build, so this walks
    /// _mandragoraSpawns (Dictionary&lt;string, CreatureSpawn&gt;) and takes each spawn's Actor when it has one.
    /// </summary>
    private static List<KeyValuePair<string, nint>> LiveMandragoras() =>
        LiveCreatures().ConvertAll(c => new KeyValuePair<string, nint>(Il2Cpp.ReadString(c.id) ?? "", c.m));

    /// <summary>LiveMandragoras for every frame: the ids stay the game's string objects instead of a new string each.</summary>
    private static List<(nint id, nint m)> LiveCreatures()
    {
        var res = new List<(nint id, nint m)>();
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (world == 0) return res;
        foreach (ref readonly var e in Il2Cpp.Table<nint, nint>(*(nint*)(world + _wsMandragoraSpawnsOff)))
        {
            if (!e.Used || e.Value == 0) continue;
            var actor = *(nint*)(e.Value + SpawnActorOff(e.Value));
            if (Unity.Alive(actor)) res.Add((e.Key, actor));
        }
        // Creatures made through SpawnMandragora (ours from the host) can sit only in _mandragoras.
        foreach (ref readonly var e in Il2Cpp.Table<nint, nint>(*(nint*)(world + _wsMandragorasOff)))
            if (e.Used && Unity.Alive(e.Value) && !Listed(res, e.Key)) res.Add((e.Key, e.Value));
        return res;
    }

    private static bool IsLive(List<(nint id, nint m)> creatures, nint m)
    {
        foreach (var c in creatures) if (c.m == m) return true;
        return false;
    }

    private static bool Listed(List<(nint id, nint m)> creatures, nint id)
    {
        foreach (var c in creatures) if (Il2Cpp.Chars(c.id).SequenceEqual(Il2Cpp.Chars(id))) return true;
        return false;
    }

    private static HashSet<string> KnownMandragoraIds()
    {
        var res = new HashSet<string>();
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (world == 0) return res;
        foreach (var (key, _) in DictEntries(*(nint*)(world + _wsMandragoraSpawnsOff)))
            res.Add(Il2Cpp.ReadString(key) ?? "");
        foreach (var (key, _) in DictEntries(*(nint*)(world + _wsMandragorasOff)))
            res.Add(Il2Cpp.ReadString(key) ?? "");
        return res;
    }

    /// <summary>Creates here a creature the host has and we don't, under the host's save id.</summary>
    private static nint SpawnHostMandragora(string id, Vec3 pos)
    {
        try
        {
            var world = Il2Cpp.Invoke(_gameGetWorld, 0);
            if (world == 0) return 0;
            var area = Il2Cpp.Invoke(_closestSpawnArea, world, (nint)(&pos));
            var m = Il2Cpp.Invoke(_spawnMandragora, world, (nint)(&pos), area, Il2Cpp.NewString(id));
            if (m != 0) CreaturesSpawnedFromHost++;
            Log.Info($"spawned host creature {id} at {pos}: {(m != 0 ? "ok" : "null")}");
            return m;
        }
        catch (Exception e) { LogOnceSync("spawn host creature", e); return 0; }
    }

    /// <summary>The (key, value) pairs of a Dictionary with objects as keys and values. A copy: what is done with them may change it.</summary>
    private static List<(nint, nint)> DictEntries(nint dict)
    {
        var entries = Il2Cpp.Table<nint, nint>(dict);
        var res = new List<(nint, nint)>(entries.Length);
        foreach (ref readonly var e in entries)
            if (e.Used && e.Value != 0) res.Add((e.Key, e.Value));
        return res;
    }

    private static void CreatureTick(float dt)
    {
        if (_net == null) return;
        float now = Unity.RealTime;
        var live = LiveCreatures();
        // Anyone: announce creatures caught here.
        foreach (var (id, m) in live)
        {
            if (*(byte*)(m + _mandraCollectedOff) == 0) continue;
            AnnounceCatch(Il2Cpp.ReadString(id) ?? "");
        }
        if (_net.IsHost)
        {
            if (now < _nextCreatureStream) return;
            _nextCreatureStream = now + 0.1f;
            if (now >= _nextWakeForOthers)
            {
                _nextWakeForOthers = now + 0.5f;
                if (Il2Cpp.Invoke(_gameGetWorld, 0) is not 0 and var world) WakeForOthers(world);
            }
            StreamCreaturesTo(live);
            return;
        }
        foreach (var (m, p) in MandraPuppets) // removing the current one while walking is allowed
        {
            // Pinned while puppeted, so the pointer can't go stale across a world reload. The game keeps the ones it lets
            // go of and uses them again for others: those start afresh.
            if (!IsLive(live, m)) { MandraPuppets.Remove(m); Il2Cpp.Free(p.Handle); continue; }
            if (!p.Puppeted || !p.HasTarget) continue;
            var t = Unity.ComponentTransform(m);
            var cur = Unity.GetPosition(t);
            float k = Math.Min(1f, dt * 12f);
            Unity.SetPosition(t, cur.DistanceTo(p.Target) > 8f ? p.Target : Vec3.Lerp(cur, p.Target, k));
            Unity.SetRotation(t, Nlerp(Unity.GetRotation(t), p.TargetRot, k));
        }
    }

    private static float _nextWakeForOthers;
    private static uint _creatureTurn;

    /// <summary>Host: to each player, the 16 creatures closest to them (what fits in one packet).</summary>
    private static void StreamCreaturesTo(List<(nint id, nint m)> live)
    {
        if (live.Count == 0) return;
        _creatureTurn++;
        var poses = new Dictionary<nint, CreaturePose>();
        var places = live.ConvertAll(c => (c.id, c.m, pos: Pos(c.m)));
        foreach (var (peer, at) in OtherPlayers())
        {
            var near = places.Where(c => c.pos.DistanceTo(at) < CreatureReleaseDistance + 10f).OrderBy(c => c.pos.DistanceTo(at)).Take(16)
                .Select(c => poses.TryGetValue(c.m, out var pose) ? pose : poses[c.m] = PoseOfCreature(c.id, c.m, c.pos)).ToList();
            foreach (var packet in Poses.Packets((byte)StreamKind.Creatures, near, 16, static (c, w) => c.Write(w))) _net!.SendStreamTo(peer, packet);
        }
    }

    private static CreaturePose PoseOfCreature(nint id, nint m, Vec3 pos)
    {
        uint key = Fnv32(Il2Cpp.Chars(id));
        // Its id is longer than all the rest. So that goes along once a second, not for all of them at the same time.
        bool named = (key + _creatureTurn) % 10 == 0 || Unity.RealTime < _newcomerUntil;
        var anim = *(nint*)(m + _mandraAnimatorOff);
        var (h, nt) = anim != 0 && Unity.Alive(anim) ? AnimState(anim, 0) : (0, 0f);
        return new(key, named ? Il2Cpp.ReadString(id) : null, pos, Unity.GetRotation(Unity.ComponentTransform(m)), h, nt,
            (byte)((*(byte*)(m + _mandraSleepingOff) != 0 ? 1 : 0) | (*(byte*)(m + _mandraDeadOff) != 0 ? 2 : 0)));
    }

    /// <summary>Client: the ids of the creatures that the host told of, by what it calls them in between.</summary>
    private static readonly Dictionary<uint, string> CreatureIds = new();

    private static void OnCreatureStream(BinaryReader r)
    {
        int n = r.ReadUInt16();
        Dictionary<string, nint>? live = null;
        HashSet<string>? known = null;
        bool? inIntro = null;
        for (int i = 0; i < n; i++)
        {
            var (key, named, pos, q, h, nt, flags) = CreaturePose.Read(r);
            if (named != null) CreatureIds[key] = named;
            if (!CreatureIds.TryGetValue(key, out var id)) continue; // new to us: its id comes within a second
            if (CaughtLately(id)) continue; // sent before the host heard of the catch
            live ??= LiveMandragoras().ToDictionary(kv => kv.Key, kv => kv.Value);
            if (!live.TryGetValue(id, out var m))
            {
                // What comes up now would belong to the intro's scene: gone with it, and not made again.
                inIntro ??= Unity.ActiveSceneName() == "Intro";
                if (inIntro.Value) continue;
                known ??= KnownMandragoraIds();
                if (known.Contains(id))
                {
                    // Ours too, just not out here. The game only brings up those of the field we're in, and knows nothing of
                    // one another player woke. A sleeping one far away it would let go of again at once.
                    if ((flags & 1) != 0 && (Mod.LivePlayer() is not (not 0 and var me) || PlayerPosition(me).DistanceTo(pos) > CreatureWakeDistance)) continue;
                    m = ActivateById(id);
                }
                else m = SpawnHostMandragora(id, pos);
                known.Add(id);
                if (m == 0) continue;
                live[id] = m;
            }
            if (!MandraPuppets.TryGetValue(m, out var p)) MandraPuppets[m] = p = new Puppet { Handle = Il2Cpp.Pin(m) };
            if (!p.Puppeted)
            {
                p.Puppeted = true;
                var agent = *(nint*)(m + _mandraAgentOff);
                if (agent != 0 && Unity.Alive(agent)) { byte off = 0; Il2Cpp.Invoke(_behaviourSetEnabled, agent, (nint)(&off)); }
            }
            float now = Unity.RealTime;
            float speed = p.HasTarget && now > p.TargetAt ? pos.DistanceTo(p.Target) / (now - p.TargetAt) : 0;
            p.Target = pos; p.TargetRot = q; p.HasTarget = true; p.TargetAt = now;
            if (DugUpHere(id)) flags &= 0xFE; // sent before the host heard that we woke it
            if ((flags & 1) == 0 && *(byte*)(m + _mandraSleepingOff) != 0 && !DugUpHere(id)) // someone else dug it up
            {
                *(byte*)(m + _mandraDiscoveredOff) = 1;
                if ((flags & 2) == 0 && *(nint*)(m + _mandraWakeSoundOff) is not 0 and var scream && Unity.Alive(scream)) Il2Cpp.Invoke(_creatureAudioPlay, scream);
            }
            *(byte*)(m + _mandraSleepingOff) = (byte)(flags & 1);
            *(byte*)(m + _mandraDeadOff) = (byte)((flags >> 1) & 1); // dead ones can be caught here too
            var animator = *(nint*)(m + _mandraAnimatorOff);
            if (h != 0 && h != p.AnimHash[0] && animator != 0 && Unity.Alive(animator))
            {
                int layer = 0;
                try { Il2Cpp.Invoke(_animPlay, animator, (nint)(&h), (nint)(&layer), (nint)(&nt)); }
                catch (Exception e) { LogOnceSync("creature anim", e); }
                p.AnimHash[0] = h;
            }
            if (animator != 0 && Unity.Alive(animator)) ShowMood(animator, flags, speed);
            CreaturePosesApplied++;
        }
    }

    /// <summary>The creature's own AI, off here, is what tells its animator: left at "asleep" it goes back into the ground.</summary>
    private static void ShowMood(nint animator, byte flags, float speed)
    {
        if (_animSleep == 0) // set by the game before its first creature
        {
            _animSleep = (int)Il2Cpp.StaticFieldObject(_mandraParams, "SLEEP");
            _animSpeed = (int)Il2Cpp.StaticFieldObject(_mandraParams, "SPEED");
            _animDead = (int)Il2Cpp.StaticFieldObject(_mandraParams, "IS_DEAD");
        }
        byte asleep = (byte)(flags & 1), dead = (byte)((flags >> 1) & 1);
        if ((flags & 3) != 0) speed = 0;
        fixed (int* sleepId = &_animSleep, speedId = &_animSpeed, deadId = &_animDead)
        {
            Il2Cpp.Invoke(_setBool, animator, (nint)sleepId, (nint)(&asleep));
            Il2Cpp.Invoke(_setBool, animator, (nint)deadId, (nint)(&dead));
            Il2Cpp.Invoke(_setFloat, animator, (nint)speedId, (nint)(&speed));
        }
    }

    private static bool ApplyCreatureEvent(byte origin, Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case Ev.MandraDamage:
            {
                var id = r.ReadString();
                float damage = r.ReadSingle();
                byte lethal = r.ReadBoolean() ? (byte)1 : (byte)0;
                // Only the host gets this. Its stream brings the creature up for those near it; for anyone else it would come up
                // without the host, and one that isn't asleep would run about there on its own.
                var m = LiveMandragoras().FirstOrDefault(kv => kv.Key == id).Value;
                if (m == 0) m = ActivateById(id);
                if (m == 0) return true;
                bool aimed = AimAtNearest(m); // it turns to the player who woke it
                _dugUpElsewhere = true;
                try { Il2Cpp.Invoke(_mandraDamage2, m, (nint)(&damage), (nint)(&lethal)); }
                finally { _dugUpElsewhere = false; if (aimed) PlayerSeemsAt = null; }
                return true;
            }
            case Ev.MandraCaught:
            {
                var id = r.ReadString();
                if (CaughtLately(id) && MandrasCaught[id].Here)
                {
                    // Two players caught it at the same moment: the one with the lowest player id keeps it.
                    if (origin < (_net?.MyId ?? 0))
                    {
                        Owe(_invMandragorasOff, 1);
                        CatchesGivenBack++;
                        MandrasCaught[id] = (Unity.RealTime, false); // given back once, whoever else says they caught it
                        Log.Info($"creature {id}: player {origin} had it first, ours is taken back");
                    }
                    return true;
                }
                MandrasCaught[id] = (Unity.RealTime, false);
                Log.Info($"creature {id} caught by player {origin}");
                MarkRemoved(id);
                var m = LiveMandragoras().FirstOrDefault(kv => kv.Key == id).Value;
                if (m == 0 || *(byte*)(m + _mandraCollectedOff) != 0) return true;
                // Same end as the game's own catch, minus the reward (that went to the catcher).
                *(byte*)(m + _mandraCollectedOff) = 1;
                var go = Il2Cpp.Invoke(_componentGameObject, m);
                Unity.SetActive(go, false);
                Unity.Destroy(go);
                return true;
            }
        }
        return false;
    }

    private static void WriteCreatureNet(Utf8JsonWriter w)
    {
        w.WriteStartArray("live_creatures");
        foreach (var (id, m) in LiveMandragoras())
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteBoolean("puppet", IsMandraPuppet(m));
            w.WriteBoolean("sleeping", *(byte*)(m + _mandraSleepingOff) != 0);
            w.WriteBoolean("dead", *(byte*)(m + _mandraDeadOff) != 0);
            w.WriteBoolean("caught", *(byte*)(m + _mandraCollectedOff) != 0);
            w.WriteNumber("health", *HealthNow(m));
            w.WriteString("state", StateName(*(nint*)(m + _mandraMachineOff)));
            w.WriteNumber("anim", *(nint*)(m + _mandraAnimatorOff) is not 0 and var anim && Unity.Alive(anim) ? AnimState(anim, 0).hash : 0);
            w.WriteVec("pos", Pos(m));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("creature_poses_applied", CreaturePosesApplied);
        w.WriteNumber("creatures_spawned_from_host", CreaturesSpawnedFromHost);
        w.WriteNumber("creature_spawns_skipped", CreatureSpawnsSkipped);
        w.WriteNumber("creatures_woken_for_others", CreaturesWokenForOthers);
        w.WriteNumber("creature_hits_forwarded", CreatureHitsForwarded);
        w.WriteNumber("screamers_shown", ScreamersShown);
        // The game's own switch (FeatureFlag.MandragoraScreamerCamera): off, nobody gets the jump scare.
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        var config = world == 0 ? 0 : *(nint*)(world + Il2Cpp.FieldOffset(_worldServiceClass, "_config"));
        w.WriteBoolean("screamer_on", config != 0 && (*(int*)(config + Il2Cpp.FieldOffset(Il2Cpp.ObjectClass(config), "Features")) & 4) != 0);
        w.WriteNumber("catches_announced", CatchesAnnounced);
        w.WriteNumber("catches_refused", CatchesRefused);
        w.WriteNumber("catches_given_back", CatchesGivenBack);
    }

    private static float* HealthNow(nint mandragora) => (float*)(*(nint*)(mandragora + _mandraHealthOff) + _healthNowOff);

    private static bool? HandleCreatureCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "creature_spawns": // every creature of the world, also those nobody is close to
            {
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                w.WriteStartArray("spawns");
                foreach (var (key, spawn) in DictEntries(*(nint*)(world + _wsMandragoraSpawnsOff)))
                {
                    int actor = SpawnActorOff(spawn);
                    var save = *(nint*)(spawn + _spawnStateOff);
                    var field = *(nint*)(spawn + _spawnFieldOff);
                    if (save == 0) continue;
                    var pos = *(Vec3*)(save + _mandraSavePosOff);
                    w.WriteStartObject();
                    w.WriteString("id", Il2Cpp.ReadString(key));
                    w.WriteVec("pos", pos);
                    w.WriteBoolean("live", *(nint*)(spawn + actor) is not 0 and var m && Unity.Alive(m));
                    w.WriteBoolean("removed", *(byte*)(save + _mandraSaveRemovedOff) != 0);
                    w.WriteBoolean("in_field", InField(field, pos));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                return true;
            }
            case "creature":
            {
                // {"cmd":"creature","id":"...","action":"hit|catch","damage":50}: a hit kills at once, whatever its damage,
                // unless "lethal" is false; "short": true uses the other ReceiveDamage, without that choice.
                var id = req.GetProperty("id").GetString();
                var m = LiveMandragoras().FirstOrDefault(kv => kv.Key == id).Value;
                if (m == 0) { w.WriteString("error", $"creature '{id}' not spawned here"); return false; }
                switch (req.GetProperty("action").GetString())
                {
                    case "hit":
                    {
                        float dmg = req.TryGetProperty("damage", out var d) ? d.GetSingle() : 50f;
                        byte lethal = req.TryGetProperty("lethal", out var l) && !l.GetBoolean() ? (byte)0 : (byte)1;
                        if (req.TryGetProperty("short", out _)) Il2Cpp.Invoke(Il2Cpp.Method(_mandragoraClass, "ReceiveDamage", "System.Single"), m, (nint)(&dmg));
                        else Il2Cpp.Invoke(_mandraDamage2, m, (nint)(&dmg), (nint)(&lethal));
                        return true;
                    }
                    case "heal": // {"action":"heal","health":7}
                        *HealthNow(m) = req.GetProperty("health").GetSingle();
                        return true;
                    case "catch":
                        InteractAsPlayer(Il2Cpp.Method(_mandragoraClass, "Interact", 1), m);
                        return true;
                }
                w.WriteString("error", "action: hit|catch");
                return false;
            }
        }
        return null;
    }
}
