using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// Flying carrots. An explosion-style dig (CarrotManagerBurst.DigUpInRadius) marks the carrots dug up at once and
/// launches them; they fly, land and lie on the ground (still in the chunks, flagged collected) until someone picks
/// them up. We replay the dig itself on the other side so it sees the same carrots fly and land, and replicate
/// picking up a lying carrot (RemoveCarrotAt on an already-collected carrot) so it disappears for everyone (Taken.cs).
/// </summary>
internal static unsafe partial class Sync
{

    // Grenades (launcher, cluster grenades, air strikes) play their flash and bang through WorldService.PlayExplosionVfx(position,
    // normal, radius, sound), exploding carrots through the one without a normal. They go off in one game, which tells the others; the
    // carrots they knock out already travel as a blast. Two go off in every game by themselves and aren't told: the boss's carrots
    // (WildEnds) and a falling raft, the only one without the effect's sound, as it has its own.
    private static nint _explosionVfx, _explosionVfxOrig, _carrotVfxOrig;
    public static long ExplosionsSent, ExplosionsShown, ExplosionsPlayed; // the last: all there were to see here

    private static nint _digUpOrig, _removeCarrotAtOrig, _removeCarrotAt, _harvestOrig;
    private static int _inRemoveAt;
    public static long HarvestsSent;
    private static int _cmbInteractableOff, _cmbPendingExplOff, _cmbNextPendingOff, _pendingPidOff, _pendingSize;
    public static long BlastsReplayed, LyingTakenRemotely, LyingTakenMissed;

    private static void InitFlight()
    {
        _cmbInteractableOff = Il2Cpp.ListField(_cmbClass, "_interactableCarrots");
        _cmbPendingExplOff = Il2Cpp.ListField(_cmbClass, "_pendingExplosionCarrots", structs: true);
        _cmbNextPendingOff = Il2Cpp.FieldOffset(_cmbClass, "_nextPendingExplosionCarrot");
        (_pendingPidOff, _pendingSize) = Il2Cpp.StructField(Il2Cpp.Nested(_cmbClass, "PendingExplosionCarrot"), "PersistentId");
        _removeCarrotAt = Il2Cpp.Method(_cmbClass, "RemoveCarrotAt", 5);
        _digUpOrig = Hooks.Install(_digUpInRadius,
            (nint)(delegate* unmanaged<nint, Vec3*, float, float, float, float, nint, float, nint, void>)&DigUpHook,
            "CarrotManagerBurst.DigUpInRadius");
        _removeCarrotAtOrig = Hooks.Install(_removeCarrotAt,
            (nint)(delegate* unmanaged<nint, nint, int, byte, nint, nint, nint, void>)&RemoveCarrotAtHook,
            "CarrotManagerBurst.RemoveCarrotAt");
        // A player's pickup of a carrot that is flying or lying goes through HarvestCarrot: a grenade picking up the
        // carrots it knocks out, tools collecting loose carrots. The other games replayed the blast without a pickup
        // tool, so those carrots landed there and lay around for anyone to collect again (one save grew to 33,000 such
        // carrots). Each pickup now removes the carrot everywhere.
        _harvestOrig = Hooks.Install(Il2Cpp.Method(_cmbClass, "HarvestCarrot", 4),
            (nint)(delegate* unmanaged<nint, nint, byte, nint, nint, nint, void>)&HarvestHook, "CarrotManagerBurst.HarvestCarrot");
        // Collector robots gather carrots straight out of the chunks and the air (CollectLooseCarrots, inlined into their
        // state code, so not hookable); each one ends in Robot.CollectCarrot(fieldId), which tells us that one did.
        _robotCollectOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "CollectCarrot", 1),
            (nint)(delegate* unmanaged<nint, int, nint, void>)&RobotCollectHook, "Robot.CollectCarrot");
        _vacuumOrig = Hooks.Install(Il2Cpp.Method(_cmbClass, "VacuumIntoSellPoint", 6),
            (nint)(delegate* unmanaged<nint, Vec3*, float, float, float, nint, int*, nint, byte>)&VacuumHook, "CarrotManagerBurst.VacuumIntoSellPoint");
        _trySellCarrotOrig = Hooks.Install(Il2Cpp.Method(_cmbClass, "TrySellDynamicCarrot", 2),
            (nint)(delegate* unmanaged<nint, nint, nint, nint, byte>)&TrySellCarrotHook, "CarrotManagerBurst.TrySellDynamicCarrot");
        _dynOwnerOff = Il2Cpp.FieldOffset(_dynCarrotClass, "Owner");
        _rakeSlideOrig = Hooks.Install(Il2Cpp.Method(_cmbClass, "PrepareRakeSlide", 3),
            (nint)(delegate* unmanaged<nint, nint, Vec3*, nint, void>)&RakeSlideHook, "CarrotManagerBurst.PrepareRakeSlide");
        _explosionVfx = Il2Cpp.Method(_worldServiceClass, "PlayExplosionVfx", "UnityEngine.Vector3", "UnityEngine.Vector3", "System.Single", "System.Boolean");
        _explosionVfxOrig = Hooks.Install(_explosionVfx,
            (nint)(delegate* unmanaged<nint, Vec3*, Vec3*, float, byte, nint, void>)&ExplosionVfxHook, "WorldService.PlayExplosionVfx");
        _carrotVfxOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "PlayExplosionVfx", "UnityEngine.Vector3", "System.Single"),
            (nint)(delegate* unmanaged<nint, Vec3*, float, nint, void>)&CarrotVfxHook, "WorldService.PlayExplosionVfx of an exploding carrot");
    }

    [UnmanagedCallersOnly]
    private static void HarvestHook(nint self, nint carrot, byte applyForce, nint tool, nint anim, nint method)
    {
        int pid = -1, field = -1;
        try { if (carrot != 0) (pid, field) = (*(int*)(carrot + _dynPidOff), *(int*)(carrot + _dynFieldOff)); } catch (Exception e) { Log.Error("HarvestCarrot pre", e); }
        ((delegate* unmanaged<nint, nint, byte, nint, nint, nint, void>)_harvestOrig)(self, carrot, applyForce, tool, anim, method);
        try
        {
            LootStirred(pid);
            // It may be in the inventory now, or only knocked away (full inventory, a tool that can't pick up): the
            // others are told once that's clear. RemoveCarrotAt follows its own.
            if (pid < 0 || _inRemoveAt > 0 || _net == null || _applyingRemote || _loadingDepth > 0) return;
            FollowCarrot(ManagerName(self), pid, Follow.Moved, field);
        }
        catch (Exception e) { Log.Error("HarvestCarrot hook", e); }
    }

    // A blast whose tool picks carrots up (a grenade from the launcher) takes some straight away, inside the game's
    // dig (no hookable call: TryPickupExplosionCarrot is inlined); the rest fly, land and lie. Our replay elsewhere
    // has no pickup tool, so there all of them land. Each carrot of the blast is followed (CarrotCheck.cs): one that
    // is gone here instead of flying or lying was picked up, and is taken on the other side too.
    private static bool _blasting; // kept: true within one call
    private static readonly List<(string name, int pid, int field)> _blastDug = new(); // kept: filled and emptied by one blast
    public static long BlastPickupsSent;

    /// <summary>Within a blast that is another player's, or the boss's, and that every game plays for itself. It can dig up a few
    /// carrots more in one game than in the others: it is somewhere else by a hand's breadth, or they had taken more damage there.</summary>
    private static bool _replaying; // kept: true within one call
    /// <summary>What such blasts dug up here, until someone else tells of it. If nobody does, the others still have it in the
    /// ground: then this game tells them.</summary>
    private static readonly Dictionary<(string name, int pid), (int field, float until)> DugInReplay = new();
    /// <summary>The host tells first, and the others one after the other: most have dug up the same ones.</summary>
    private const float TellReplay = 1f, TellReplayNext = 0.5f;

    private static void ReplayTick(float now)
    {
        foreach (var ((name, pid), (field, until)) in DugInReplay) // removing the current one while walking is allowed
        {
            if (now < until) continue;
            DugInReplay.Remove((name, pid));
            FlungElsewhere.Remove((ManagerByName(name), pid)); // this game's now, to sell as well
            FollowCarrot(name, pid, Follow.Dug, field);
        }
    }

    /// <summary>Carrots that another game may sell, and this one may not (MaySell): another player dug them up or touched them
    /// last. Which one (Nobody: not known).</summary>
    private static readonly Dictionary<(nint manager, int pid), byte> FlungElsewhere = new();
    private static nint _trySellCarrotOrig;
    public static long CarrotSales, CarrotSalesBlocked;

    [UnmanagedCallersOnly]
    private static byte TrySellCarrotHook(nint self, nint sellPoint, nint carrot, nint method) // sellPoint: an EntityId, by value
    {
        int pid = -1, field = -1;
        try
        {
            if (carrot != 0) (pid, field) = (*(int*)(carrot + _dynPidOff), *(int*)(carrot + _dynFieldOff));
            if (!MaySell(self, pid)) { CarrotSalesBlocked++; return 0; }
        }
        catch (Exception e) { LogOnceSync("TrySellDynamicCarrot pre", e); }
        byte sold = ((delegate* unmanaged<nint, nint, nint, nint, byte>)_trySellCarrotOrig)(self, sellPoint, carrot, method);
        try { if (sold != 0) CarrotSold(self, pid, field); }
        catch (Exception e) { LogOnceSync("TrySellDynamicCarrot hook", e); }
        return sold;
    }

    private static nint _robotCollectOrig, _vacuumOrig;
    public static long RobotCollects;
    private static bool _robotTook; // since the last look. kept: says nothing without InTheAir
    /// <summary>Per manager: the carrots in the air a frame ago.</summary>
    private static readonly Dictionary<nint, List<(int pid, int field)>> InTheAir = new();

    [UnmanagedCallersOnly]
    private static void RobotCollectHook(nint self, int fieldId, nint method)
    {
        ((delegate* unmanaged<nint, int, nint, void>)_robotCollectOrig)(self, fieldId, method);
        _robotTook = true;
        RobotCollects++;
    }

    /// <summary>A sell point that was just bought sucks in the carrots around it, only in the game of the player who bought it. It can
    /// take one in the very frame in which that was launched, so the look a frame ago isn't enough here.</summary>
    [UnmanagedCallersOnly]
    private static byte VacuumHook(nint self, Vec3* pos, float radius, float damage, float exponent, nint sellPoint, int* budget, nint method)
    {
        var air = new List<(int, int)>();
        try { if (_net != null) AddFlying(self, air); }
        catch (Exception e) { LogOnceSync("VacuumIntoSellPoint pre", e); }
        byte more = ((delegate* unmanaged<nint, Vec3*, float, float, float, nint, int*, nint, byte>)_vacuumOrig)(self, pos, radius, damage, exponent, sellPoint, budget, method);
        try { FollowTaken(self, ManagerName(self), air); }
        catch (Exception e) { LogOnceSync("VacuumIntoSellPoint hook", e); }
        return more;
    }

    private static nint _rakeSlideOrig;
    private static int _dynOwnerOff;

    /// <summary>A rake begins to pull a carrot along. One that lies leaves the ground for that (SaveDugUpHook), but one that is moving
    /// already is only pulled another way: from now on it is this player's, to sell as well, and the others hear where it comes to rest.</summary>
    [UnmanagedCallersOnly]
    private static void RakeSlideHook(nint carrot, nint tool, Vec3* normal, nint method)
    {
        ((delegate* unmanaged<nint, nint, Vec3*, nint, void>)_rakeSlideOrig)(carrot, tool, normal, method);
        try
        {
            if (carrot == 0 || _net == null || _applyingRemote || _loadingDepth > 0) return;
            var (manager, pid) = (*(nint*)(carrot + _dynOwnerOff), *(int*)(carrot + _dynPidOff));
            LootStirred(pid);
            if (pid < 0 || manager == 0) return;
            FlungElsewhere.Remove((manager, pid));
            FollowCarrot(ManagerName(manager), pid, Follow.Moved, *(int*)(carrot + _dynFieldOff));
        }
        catch (Exception e) { LogOnceSync("PrepareRakeSlide hook", e); }
    }

    private static void AddFlying(nint manager, List<(int pid, int field)> air)
    {
        foreach (var c in MovingCarrots(manager)) if (Moves(c) && *(int*)(c + _dynPidOff) is >= 0 and var pid) air.Add((pid, *(int*)(c + _dynFieldOff)));
    }

    /// <summary>A robot's or a sell point's pickup of a lying carrot is noticed by SaveDugUpHook, but they also take carrots out of
    /// the air, and nothing tells which: one of those that were there before and are nowhere now. Those of another player's blast
    /// weren't followed, so they stayed in everyone else's world.</summary>
    private static void FollowTaken(nint manager, string name, List<(int pid, int field)> air)
    {
        if (air.Count == 0) return;
        var moving = LooseMoving(manager);
        foreach (var (pid, field) in air)
            if (!moving.Contains(pid) && !GoneForAll.ContainsKey((manager, pid))) // else another player has it, and it was taken out of the air for that
                FollowCarrot(name, pid, Follow.Blast, field); // like a blast's own: nothing is sent for one that landed
    }

    /// <summary>Once per frame: what the robots took out of the air since the last one.</summary>
    private static void AirTick()
    {
        foreach (var (m, name) in ManagerEntries())
        {
            if (!InTheAir.TryGetValue(m, out var air)) InTheAir[m] = air = new();
            if (_robotTook) FollowTaken(m, name, air);
            air.Clear();
            AddFlying(m, air);
        }
        _robotTook = false;
    }

    [UnmanagedCallersOnly]
    private static void ExplosionVfxHook(nint self, Vec3* pos, Vec3* normal, float radius, byte sound, nint method)
    {
        Vec3 p = *pos, n = *normal;
        ((delegate* unmanaged<nint, Vec3*, Vec3*, float, byte, nint, void>)_explosionVfxOrig)(self, pos, normal, radius, sound, method);
        TellExplosion(p, n, radius, sound);
    }

    [UnmanagedCallersOnly]
    private static void CarrotVfxHook(nint self, Vec3* pos, float radius, nint method)
    {
        Vec3 p = *pos;
        ((delegate* unmanaged<nint, Vec3*, float, nint, void>)_carrotVfxOrig)(self, pos, radius, method);
        TellExplosion(p, new Vec3(0, 1, 0), radius, 1); // the game plays it straight up and with the sound
    }

    private static void TellExplosion(Vec3 p, Vec3 n, float radius, byte sound)
    {
        try
        {
            ExplosionsPlayed++;
            if (sound == 0 || _net == null || _applyingRemote || _loadingDepth > 0) return; // without a sound: a raft, which falls in every game
            Send(Ev.Explosion, w => { w.WriteVec(p); w.WriteVec(n); w.Write(radius); w.Write(sound); });
            ExplosionsSent++;
        }
        catch (Exception e) { Log.Error("PlayExplosionVfx hook", e); }
    }

    [UnmanagedCallersOnly]
    private static void DigUpHook(nint self, Vec3* pos, float radius, float impulse, float up, float torque, nint tool, float damage, nint method)
    {
        try
        {
            // Before the dig: the other side must launch the carrots before our per-carrot CarrotDug events arrive.
            if (_net != null && !_applyingRemote && _loadingDepth == 0)
            {
                var name = ManagerName(self);
                var p = *pos;
                Send(Ev.CarrotBlast, w =>
                {
                    w.Write(name); w.WriteVec(p);
                    w.Write(radius); w.Write(impulse); w.Write(up); w.Write(torque); w.Write(damage);
                });
            }
        }
        catch (Exception e) { Log.Error("DigUpInRadius hook", e); }
        bool local = _net != null && !_applyingRemote && _loadingDepth == 0 && !_blasting, outer = _replaying;
        if (local) { _blasting = true; _blastDug.Clear(); }
        _replaying = _net != null && _applyingRemote && _loadingDepth == 0;
        try { ((delegate* unmanaged<nint, Vec3*, float, float, float, float, nint, float, nint, void>)_digUpOrig)(self, pos, radius, impulse, up, torque, tool, damage, method); }
        finally { if (local) _blasting = false; _replaying = outer; }
        if (!local) return;
        try
        {
            foreach (var (name, pid, field) in _blastDug)
            {
                SendDug(name, pid, field, DugLaunched);
                FollowCarrot(name, pid, Follow.Blast, field);
            }
        }
        catch (Exception e) { Log.Error("DigUpInRadius send", e); }
        finally { _blastDug.Clear(); }
    }

    [UnmanagedCallersOnly]
    private static void RemoveCarrotAtHook(nint self, nint chunk, int index, byte addForce, nint tool, nint anim, nint method)
    {
        int pid = -1, field = -1;
        bool lying = false, pull = false;
        int carrotsBefore = -1;
        try
        {
            pid = ChunkPid(chunk, index);
            lying = pid >= 0 && IsCollected(self, pid);
            if (lying) field = FieldAt(chunk, index);
            if (!lying && pid >= 0 && !_pulling && _net != null && !_applyingRemote && _loadingDepth == 0)
            {
                pull = true;
                carrotsBefore = BeginPull();
            }
        }
        catch (Exception e) { Log.Error("RemoveCarrotAt pre", e); }
        _inRemoveAt++;
        try { ((delegate* unmanaged<nint, nint, int, byte, nint, nint, nint, void>)_removeCarrotAtOrig)(self, chunk, index, addForce, tool, anim, method); }
        finally { _inRemoveAt--; }
        try
        {
            if (pull) EndPull(carrotsBefore);
        }
        catch (Exception e) { _pulling = false; Log.Error("RemoveCarrotAt pull", e); }
        try
        {
            LootStirred(pid);
            if (lying && _net != null && !_applyingRemote && _loadingDepth == 0)
            {
                // Picked up, or only launched again (full inventory, the fork): see what becomes of it first.
                FollowCarrot(ManagerName(self), pid, Follow.Moved, field);
            }
        }
        catch (Exception e) { Log.Error("RemoveCarrotAt hook", e); }
    }

    private static int ChunkPid(nint chunk, int index)
    {
        var ids = ChunkIds(chunk);
        return index >= 0 && index < ids.Length ? ids[index] : -1;
    }

    /// <summary>A new world: pickups still waiting, blasts being watched and what was in the air belong to the old one
    /// (the same carrot ids exist in the new world, still in the ground).</summary>
    private static void ForgetLooseCarrots()
    {
        ForgetTaken();
        ForgetCarrotCheck();
        InTheAir.Clear();
        FlungElsewhere.Clear();
        DugInReplay.Clear();
        Fallen.Clear();
        ForgetLoot();
    }

    /// <summary>Nobody else is there any more who could sell those. This player may host the world next, in which they still fly or
    /// lie, without loading it again.</summary>
    private static void ForgetFlungElsewhere() => FlungElsewhere.Clear();

    /// <summary>Takes a lying carrot away for good. The game also keeps every lying carrot it has ever saved in a
    /// list for the next save, and SaveDugUpCarrot on a carrot already dug up takes it off that list. Without that,
    /// carrots friends had picked up were still in the host's save: a player who joined later saw them, the host
    /// didn't.</summary>
    private static void TakeLying(nint manager, nint chunk, int index, int pid)
    {
        if (pid < 0) { RemoveFromChunk(chunk, index); return; } // the boss's: in no list of the game
        ShowTaken(manager, pid, chunk: chunk, index: index);
        int noField = -1;
        bool was = _applyingRemote;
        _applyingRemote = true;
        try
        {
            Il2Cpp.Invoke(_saveDugUpCarrot, manager, (nint)(&pid), (nint)(&noField));
            RemoveFromChunk(chunk, index);
        }
        finally { _applyingRemote = was; }
        GoneForAll.TryAdd((manager, pid), Nobody);
    }

    private static bool ApplyFlightEvent(Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case Ev.CarrotBlast:
            {
                var name = r.ReadString();
                var pos = r.ReadVec();
                float radius = r.ReadSingle(), impulse = r.ReadSingle(), up = r.ReadSingle(), torque = r.ReadSingle(), damage = r.ReadSingle();
                var m = ManagerByName(name);
                if (m == 0) { Log.Warn($"blast: no manager '{name}'"); return true; }
                // No pickup tool here: the carrots fly and land; whoever dug them collects them in their own world.
                Il2Cpp.Invoke(_digUpInRadius, m, (nint)(&pos), (nint)(&radius), (nint)(&impulse), (nint)(&up), (nint)(&torque), 0, (nint)(&damage));
                BlastsReplayed++;
                return true;
            }
            case Ev.Explosion:
            {
                var p = r.ReadVec();
                var n = r.ReadVec();
                float radius = r.ReadSingle();
                byte sound = r.ReadByte();
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                if (world == 0) return true;
                Il2Cpp.Invoke(_explosionVfx, world, (nint)(&p), (nint)(&n), (nint)(&radius), (nint)(&sound));
                ExplosionsShown++;
                ShotWentOff(_remoteBy, p);
                return true;
            }
            case Ev.CarrotMoved:
            {
                var name = r.ReadString();
                int pid = r.ReadInt32();
                var pose = ReadPose(r);
                PendingMoves[(name, pid)] = (pose, NotLaunched.Remove((name, pid)), _remoteBy, Unity.RealTime + 20f);
                return true;
            }
        }
        return false;
    }

    /// <summary>Once per frame.</summary>
    public static void FlightTick()
    {
        float now = Unity.RealTime;
        AirTick();
        TakeTold();
        ReplayTick(now);
        FallenTick(now);
        FollowTick(now);
        CheckTick(now);
        SettleTick();
    }

    /// <summary>Takes all the wanted carrots that lie here in one walk over the chunks; returns the ones it took.</summary>
    private static HashSet<int> RemoveFromChunks(nint manager, HashSet<int> wanted, bool everywhere = false)
    {
        var taken = new HashSet<int>();
        if (wanted.Count == 0) return taken;
        var (lo, hi) = (wanted.Min(), wanted.Max());
        foreach (var chunk in LooseChunks(manager, everywhere))
        {
            if (wanted.Count == 0) break;
            var ids = ChunkIds(chunk);
            if (!AnyBetween(ids, lo, hi)) continue;
            for (int i = 0; i < ids.Length;)
            {
                int pid = ids[i];
                if (!wanted.Remove(pid) || pid >= 0 && !IsCollected(manager, pid)) { i++; continue; } // still planted here: not a lying one
                TakeLying(manager, chunk, i, pid);
                taken.Add(pid);
                ids = ChunkIds(chunk); // another carrot may sit at this index now
            }
        }
        return taken;
    }

    /// <summary>Carrots in the air right now (launched or waiting to launch).</summary>
    private static int FlyingCount(nint manager) => MovingCarrots(manager).Length + WaitingToLaunch(manager).Count;

    /// <summary>Dug-up carrots lying on the ground near a point (in chunks, flagged collected).</summary>
    private static (int count, long hash) LyingNear(nint manager, Vec3 pos, float radius)
    {
        int count = 0; long hash = 0;
        foreach (var chunk in Il2Cpp.ListItems(*(nint*)(manager + _cmbChunkListOff)))
        {
            var center = *(Vec3*)(chunk + _chunkBoundsOff);
            var ext = *(Vec3*)(chunk + _chunkBoundsOff + 12);
            if (MathF.Abs(center.X - pos.X) > radius + ext.X || MathF.Abs(center.Z - pos.Z) > radius + ext.Z) continue;
            foreach (int id in ChunkIds(chunk))
            {
                if (!IsCollected(manager, id)) continue;
                count++;
                hash += (long)id * 2654435761L % 1000000007L;
            }
        }
        return (count, hash);
    }
}
