using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The December 2026 expansion's things that change once and for good: falling rafts, balloon bridges, shatterable
/// targets (the challenges) and the exploding carrots living in the fields. Whoever sets one off tells the others, and
/// the game does the rest the same way everywhere: a raft's fall is the same for everyone, the last target gives
/// everyone the golden grenade launcher. The boss is in Boss.cs.
/// </summary>
internal static unsafe partial class Sync
{

    private static nint _raftClass, _raftRelease, _raftReleaseOrig, _bridgeClass, _bridgePop, _bridgePopOrig, _targetClass, _targetShatter,
        _targetShatterOrig, _wildClass, _wildDie, _wildDieOrig, _wildExplode, _wildExplodeOrig, _wildWake, _wildWakeOrig, _activateWild, _chaseOrig;
    private static int _raftReleasedOff, _bridgeLeftOff, _bridgeRightOff, _bridgePoppedOff, _targetShatteredOff, _wildExplodedOff,
        _wildHealthOff, _wildByBossOff, _wsWildSpawnsOff, _wildSaveRemovedOff, _wildArmedOff, _wildArmedTimeOff, _wildMaxChaseOff,
        _wildAgentOff, _wildSavePosOff, _wildRobotOff;

    /// <summary>The fields' exploding carrots another player woke, by pointer: whom they run at. Kept alive while listed.</summary>
    private static readonly Dictionary<nint, (nint Handle, byte Target)> WildChases = [];

    private static void InitExpansion()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots";
        _raftClass = Il2Cpp.Class(asm, ns, "FallingRaft");
        _raftReleasedOff = Il2Cpp.FieldOffset(_raftClass, "_released");
        _raftRelease = Il2Cpp.Method(_raftClass, "ReceiveDamage", 1);
        _raftReleaseOrig = Hooks.Install(_raftRelease,
            (nint)(delegate* unmanaged<nint, float, nint, float>)&RaftReleaseHook, "FallingRaft hit");
        _bridgeClass = Il2Cpp.Class(asm, ns, "BalloonBridge");
        _bridgeLeftOff = Il2Cpp.FieldOffset(_bridgeClass, "_leftBalloon");
        _bridgeRightOff = Il2Cpp.FieldOffset(_bridgeClass, "_rightBalloon");
        _bridgePoppedOff = Il2Cpp.FieldOffset(_bridgeClass, "<PoppedEnds>k__BackingField");
        _bridgePop = Il2Cpp.Method(_bridgeClass, "PopBalloon", 1);
        _bridgePopOrig = Hooks.Install(_bridgePop,
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&BridgePopHook, "BalloonBridge balloon popped");
        _targetClass = Il2Cpp.Class(asm, ns, "ShatterableTarget");
        _targetShatteredOff = Il2Cpp.FieldOffset(_targetClass, "<IsShattered>k__BackingField");
        _targetShatter = Il2Cpp.Method(_targetClass, "Shatter", 1); // true: shattered now, false: restored from a save
        _targetShatterOrig = Hooks.Install(_targetShatter,
            (nint)(delegate* unmanaged<nint, byte, nint, void>)&TargetShatterHook, "ShatterableTarget shattered");
        _wildClass = Il2Cpp.Class(asm, ns, "ExplosiveCarrot");
        _wildExplodedOff = Il2Cpp.FieldOffset(_wildClass, "_hasExploded");
        _wildHealthOff = Il2Cpp.FieldOffset(_wildClass, "_health");
        _wildByBossOff = Il2Cpp.FieldOffset(_wildClass, "_spawnedByBoss");
        _wildSaveRemovedOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ns, "ExplosiveCarrotSave"), "Removed");
        _wsWildSpawnsOff = Il2Cpp.TableField<nint, nint>(_worldServiceClass, "_explosiveCarrotSpawns");
        _wildArmedOff = Il2Cpp.FieldOffset(_wildClass, "_isArmed");
        _wildArmedTimeOff = Il2Cpp.FieldOffset(_wildClass, "_armedTime");
        _wildMaxChaseOff = Il2Cpp.FieldOffset(_wildClass, "_maxChaseDuration");
        _wildAgentOff = Il2Cpp.FieldOffset(_wildClass, "_agent");
        _wildRobotOff = Il2Cpp.FieldOffset(_wildClass, "_targetRobot");
        _wildSavePosOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ns, "ExplosiveCarrotSave"), "Position");
        _activateWild = Il2Cpp.Method(_worldServiceClass, "ActivateExplosiveCarrot", 1);
        _wildWake = Il2Cpp.Method(_wildClass, "WakeUp", 0);
        _wildWakeOrig = Hooks.Install(_wildWake, (nint)(delegate* unmanaged<nint, nint, void>)&WildWakeHook, "ExplosiveCarrot woken");
        _wildDie = Il2Cpp.Method(_wildClass, "Die", 0);
        _wildDieOrig = Hooks.Install(_wildDie, (nint)(delegate* unmanaged<nint, nint, void>)&WildDieHook, "ExplosiveCarrot killed");
        _wildExplode = Il2Cpp.Method(_wildClass, "Explode", 0);
        _wildExplodeOrig = Hooks.Install(_wildExplode, (nint)(delegate* unmanaged<nint, nint, void>)&WildExplodeHook, "ExplosiveCarrot explodes");
        _chaseOrig = Hooks.Install(Il2Cpp.Method(_wildClass, "GetChaseTarget", 0), (nint)(delegate* unmanaged<MaybeVec3*, nint, nint, MaybeVec3*>)&ChaseHook, "ExplosiveCarrot chase target");
    }

    [UnmanagedCallersOnly]
    private static float RaftReleaseHook(nint self, float damage, nint method)
    {
        bool before = *(byte*)(self + _raftReleasedOff) != 0;
        float res = ((delegate* unmanaged<nint, float, nint, float>)_raftReleaseOrig)(self, damage, method);
        try { if (!before && *(byte*)(self + _raftReleasedOff) != 0) SendWorld(Ev.RaftReleased, w => w.Write(SaveId(self))); }
        catch (Exception e) { Log.Error("FallingRaft hook", e); }
        return res;
    }

    [UnmanagedCallersOnly]
    private static byte BridgePopHook(nint self, nint balloon, nint method)
    {
        byte popped = ((delegate* unmanaged<nint, nint, nint, byte>)_bridgePopOrig)(self, balloon, method);
        try
        {
            bool left = balloon == *(nint*)(self + _bridgeLeftOff);
            if (popped != 0) SendWorld(Ev.BridgePopped, w => { w.Write(SaveId(self)); w.Write(left); });
        }
        catch (Exception e) { Log.Error("BalloonBridge hook", e); }
        return popped;
    }

    [UnmanagedCallersOnly]
    private static void TargetShatterHook(nint self, byte now, nint method)
    {
        bool before = *(byte*)(self + _targetShatteredOff) != 0;
        ((delegate* unmanaged<nint, byte, nint, void>)_targetShatterOrig)(self, now, method);
        try { if (now != 0 && !before) SendWorld(Ev.TargetShattered, w => w.Write(SaveId(self))); }
        catch (Exception e) { Log.Error("ShatterableTarget hook", e); }
    }

    /// <summary>An exploding carrot of a field wakes up here: it does for everyone, and runs at the same player (or robot)
    /// in every game. The boss's own have no id and are told by Boss.cs.</summary>
    [UnmanagedCallersOnly]
    private static void WildWakeHook(nint self, nint method)
    {
        bool before = *(byte*)(self + _wildArmedOff) != 0;
        ((delegate* unmanaged<nint, nint, void>)_wildWakeOrig)(self, method);
        try
        {
            if (before || _net == null || _applyingRemote || WildId(self) is not { } id) return;
            var robot = *(nint*)(self + _wildRobotOff);
            byte me = _net.MyId;
            var at = Pos(self);
            SendWorld(Ev.WildCarrotWoke, w => { w.Write(id); w.Write(me); w.WriteVec(at); w.Write(robot == 0 ? "" : RobotId(robot)); });
        }
        catch (Exception e) { Log.Error("ExplosiveCarrot woken hook", e); }
    }

    /// <summary>Where the player is that this carrot runs at, when that is another player still here.</summary>
    // shortcut: each game runs the chase itself, so it can be a step ahead or behind; stream the pose if that shows.
    private static Vec3? WildRunsAt(nint carrot)
    {
        if (WildChases.Count > 0 && WildChases.TryGetValue(carrot, out var c))
            foreach (var (id, at) in OtherPlayers()) if (id == c.Target) return at;
        return null;
    }

    [UnmanagedCallersOnly]
    private static MaybeVec3* ChaseHook(MaybeVec3* ret, nint self, nint method)
    {
        if (*(nint*)(self + _wildRobotOff) == 0 && (BossCarrotRunsAt(self) ?? WildRunsAt(self)) is { } there) { *ret = MaybeVec3.Of(there); return ret; }
        return ((delegate* unmanaged<MaybeVec3*, nint, nint, MaybeVec3*>)_chaseOrig)(ret, self, method);
    }

    private static void MoveWild(nint carrot, Vec3 to)
    {
        var agent = *(nint*)(carrot + _wildAgentOff);
        byte off = 0, on = 1;
        bool has = agent != 0 && Unity.Alive(agent);
        if (has) Il2Cpp.Invoke(_behaviourSetEnabled, agent, (nint)(&off)); // it would pull the carrot back
        Unity.SetPosition(Unity.ComponentTransform(carrot), to);
        if (has) Il2Cpp.Invoke(_behaviourSetEnabled, agent, (nint)(&on));
    }

    private static void ForgetWildChases(bool all)
    {
        foreach (var (carrot, c) in WildChases) // removing the current one while walking is allowed
            if (all || !Unity.Alive(carrot)) { WildChases.Remove(carrot); Il2Cpp.Free(c.Handle); }
    }

    [UnmanagedCallersOnly]
    private static void WildDieHook(nint self, nint method) => WildEnds(self, false, method);

    [UnmanagedCallersOnly]
    private static void WildExplodeHook(nint self, nint method) => WildEnds(self, true, method);

    /// <summary>An exploding carrot dies or goes off here. The boss's are everywhere at once and each game plays their
    /// blast itself; the others go off in the game of the player they run at, which tells the rest.</summary>
    private static void WildEnds(nint self, bool explodes, nint method)
    {
        // Their word is late or lost: it goes off here after all.
        if (explodes && !_applyingRemote && _net != null && *(float*)(self + _wildArmedTimeOff) < *(float*)(self + _wildMaxChaseOff) + 3f && WildRunsAt(self) != null) return;
        bool was = _applyingRemote, byBoss = *(byte*)(self + _wildByBossOff) != 0, 
            first = *(byte*)(self + _wildExplodedOff) == 0 && (!explodes || *(int*)(self + _wildHealthOff) > 0);
        try
        {
            if (first && _net != null && !was)
            {
                if (byBoss) BossCarrotEnds(self, explodes);
                else if (WildId(self) is { } id) SendWorld(Ev.WildCarrotGone, w => { w.Write(id); w.Write(explodes); });
            }
        }
        catch (Exception e) { Log.Error("ExplosiveCarrot hook", e); }
        if (byBoss && _net != null) _applyingRemote = true; // its blast is played by every game: not sent as an explosion
        try { ((delegate* unmanaged<nint, nint, void>)(explodes ? _wildExplodeOrig : _wildDieOrig))(self, method); }
        finally { _applyingRemote = was; }
    }

    private static string? WildId(nint carrot)
    {
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (world == 0) return null;
        foreach (var (key, spawn) in DictEntries(*(nint*)(world + _wsWildSpawnsOff)))
            if (*(nint*)(spawn + SpawnActorOff(spawn)) == carrot) return Il2Cpp.ReadString(key);
        return null;
    }

    private static bool ApplyExpansionEvent(Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case Ev.RaftReleased:
            {
                var raft = Find(_raftClass, r.ReadString(), "raft");
                if (raft == 0 || *(byte*)(raft + _raftReleasedOff) != 0) return true;
                float damage = 1f;
                Il2Cpp.Invoke(_raftRelease, raft, (nint)(&damage));
                return true;
            }
            case Ev.BridgePopped:
            {
                var bridge = Find(_bridgeClass, r.ReadString(), "balloon bridge");
                bool left = r.ReadBoolean();
                var balloon = bridge == 0 ? 0 : *(nint*)(bridge + (left ? _bridgeLeftOff : _bridgeRightOff));
                if (balloon != 0) Il2Cpp.Invoke(_bridgePop, bridge, balloon); // the game ignores one already popped
                return true;
            }
            case Ev.TargetShattered:
            {
                var target = Find(_targetClass, r.ReadString(), "target");
                byte now = 1;
                if (target != 0 && *(byte*)(target + _targetShatteredOff) == 0) Il2Cpp.Invoke(_targetShatter, target, (nint)(&now));
                return true;
            }
            case Ev.WildCarrotWoke:
            {
                var id = r.ReadString();
                byte target = r.ReadByte();
                var at = r.ReadVec();
                var robotId = r.ReadString();
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                if (world == 0) return true;
                foreach (var (key, spawn) in DictEntries(*(nint*)(world + _wsWildSpawnsOff)))
                {
                    if (Il2Cpp.ReadString(key) != id) continue;
                    int actor = SpawnActorOff(spawn);
                    var save = *(nint*)(spawn + _spawnStateOff);
                    if (save == 0 || *(byte*)(save + _wildSaveRemovedOff) != 0) return true;
                    var carrot = *(nint*)(spawn + actor);
                    if (carrot == 0 || !Unity.Alive(carrot)) carrot = Il2Cpp.Invoke(_activateWild, world, spawn); // nobody here is close to it
                    if (carrot == 0 || *(byte*)(carrot + _wildArmedOff) != 0) return true; // woken here at the same moment
                    MoveWild(carrot, at);
                    ForgetWildChases(all: false);
                    WildChases[carrot] = (Il2Cpp.Pin(carrot), target);
                    Il2Cpp.SetRef(carrot, _wildRobotOff, robotId == "" ? 0 : FindRobot(robotId));
                    Il2Cpp.Invoke(_wildWake, carrot);
                    return true;
                }
                return true;
            }
            case Ev.WildCarrotGone:
            {
                var id = r.ReadString();
                bool explodes = r.ReadBoolean();
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                if (world == 0) return true;
                foreach (var (key, spawn) in DictEntries(*(nint*)(world + _wsWildSpawnsOff)))
                {
                    if (Il2Cpp.ReadString(key) != id) continue;
                    int actor = SpawnActorOff(spawn);
                    var save = *(nint*)(spawn + _spawnStateOff);
                    if (save != 0) *(byte*)(save + _wildSaveRemovedOff) = 1;
                    var carrot = *(nint*)(spawn + actor);
                    if (carrot == 0 || !Unity.Alive(carrot)) return true;
                    // The blast itself (what it digs up, its flash) comes with the other player's explosion.
                    if (explodes) Unity.Destroy(Il2Cpp.Invoke(_componentGameObject, carrot));
                    else if (*(int*)(carrot + _wildHealthOff) > 0) { *(int*)(carrot + _wildHealthOff) = 0; Il2Cpp.Invoke(_wildDie, carrot); }
                    return true;
                }
                return true;
            }
        }
        return false;
    }

    // kept: a table
    private static readonly (string Kind, Func<nint> Klass)[] ExpansionKinds =
        [("raft", () => _raftClass), ("bridge", () => _bridgeClass), ("target", () => _targetClass)];

    private static bool? HandleExpansionCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "expansion": // every raft, bridge and target, and the exploding carrots of the fields
                foreach (var (kind, klass) in ExpansionKinds)
                {
                    w.WriteStartObject(kind);
                    foreach (var o in FindAll(klass()))
                    {
                        w.WriteStartObject(SaveId(o));
                        w.WriteNumber("state", kind == "raft" ? *(byte*)(o + _raftReleasedOff) : kind == "bridge" ? *(int*)(o + _bridgePoppedOff)
                            : *(byte*)(o + _targetShatteredOff));
                        w.WriteVec("pos", Pos(o));
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                }
                w.WriteStartObject("wild");
                foreach (var (key, spawn) in DictEntries(*(nint*)(Il2Cpp.Invoke(_gameGetWorld, 0) + _wsWildSpawnsOff)))
                {
                    var actor = *(nint*)(spawn + SpawnActorOff(spawn));
                    var save = *(nint*)(spawn + _spawnStateOff);
                    w.WriteStartObject(Il2Cpp.ReadString(key) ?? "");
                    bool live = actor != 0 && Unity.Alive(actor);
                    w.WriteBoolean("live", live);
                    if (live) { w.WriteBoolean("awake", *(byte*)(actor + _wildArmedOff) != 0); w.WriteVec("pos", Pos(actor)); }
                    w.WriteBoolean("removed", save != 0 && *(byte*)(save + _wildSaveRemovedOff) != 0);
                    if (save != 0) w.WriteVec("place", *(Vec3*)(save + _wildSavePosOff));
                    if (*(nint*)(spawn + _spawnFieldOff) is not 0 and var field) w.WriteVec("field", Pos(field));
                    w.WriteEndObject();
                }
                w.WriteEndObject();
                return true;
            case "expansion_hit": // {"kind":"raft|bridge|target|wild","id":"..."}: what a player's shot does to it; "wake": true only wakes a wild one
            {
                var kind = req.GetProperty("kind").GetString();
                var id = req.GetProperty("id").GetString() ?? "";
                var o = kind == "wild"
                    ? DictEntries(*(nint*)(Il2Cpp.Invoke(_gameGetWorld, 0) + _wsWildSpawnsOff)).Where(e => Il2Cpp.ReadString(e.Item1) == id)
                        .Select(e => *(nint*)(e.Item2 + SpawnActorOff(e.Item2))).FirstOrDefault()
                    : FindBySaveId(ExpansionKinds.First(k => k.Kind == kind).Klass(), id);
                if (o == 0) { w.WriteString("error", $"no {kind} '{id}'"); return false; }
                float damage = 1f;
                if (kind == "raft") Il2Cpp.Invoke(_raftRelease, o, (nint)(&damage));
                else if (kind == "bridge") Il2Cpp.Invoke(_bridgePop, o, *(nint*)(o + (*(int*)(o + _bridgePoppedOff) == 0 ? _bridgeLeftOff : _bridgeRightOff)));
                else if (kind == "target") Il2Cpp.Invoke(Il2Cpp.Method(_targetClass, "TakeHit", 0), o);
                else Il2Cpp.Invoke(req.TryGetProperty("wake", out _) ? _wildWake : _wildExplode, o);
                return true;
            }
        }
        return null;
    }
}
