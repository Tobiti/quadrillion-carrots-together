using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// Flying carrots. An explosion-style dig (CarrotManagerBurst.DigUpInRadius) marks the carrots dug up at once and
/// launches them; they fly, land and lie on the ground (still in the chunks, flagged collected) until someone picks
/// them up. We replay the dig itself on the other side so it sees the same carrots fly and land, and replicate
/// picking up a lying carrot (RemoveCarrotAt on an already-collected carrot) so it disappears for everyone.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvCarrotBlast = (Ev)60, EvCarrotTaken = (Ev)61, EvExplosion = (Ev)73;

    // Grenade explosions (launcher, cluster grenades, air strikes) play their flash and bang through
    // WorldService.PlayExplosionVfx(position, normal, radius); the carrots they knock out already travel as a blast.
    // Creatures that explode use the overload without a normal and run in every game, so they're left alone.
    private static nint _explosionVfx, _explosionVfxOrig;
    public static long ExplosionsSent, ExplosionsShown;

    private static nint _digUpOrig, _removeCarrotAtOrig, _removeCarrotAt, _harvestOrig;
    private static int _inRemoveAt;
    public static long HarvestsSent;
    private static int _cmbInteractableOff, _cmbPendingExplOff, _cmbNextPendingOff, _pendingPidOff, _pendingSize;
    public static long BlastsReplayed, LyingTakenRemotely, LyingTakenMissed;

    /// <summary>Lying carrots another player picked up that we couldn't find yet (still in flight here).</summary>
    private static readonly List<(string manager, int pid, float until)> PendingTaken = new();

    /// <summary>Another player has it. While it still flies here it can't be taken, and mustn't be sold.</summary>
    private static void TakeOnceDown(nint manager, string name, int pid)
    {
        PendingTaken.Add((name, pid, Unity.RealTime + 15f));
        if (manager != 0) FlungElsewhere.Add((manager, pid));
    }

    private static void InitFlight()
    {
        _cmbInteractableOff = Il2Cpp.FieldOffset(_cmbClass, "_interactableCarrots");
        _cmbPendingExplOff = Il2Cpp.FieldOffset(_cmbClass, "_pendingExplosionCarrots");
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
        _explosionVfx = Il2Cpp.Method(_worldServiceClass, "PlayExplosionVfx", "UnityEngine.Vector3", "UnityEngine.Vector3", "System.Single", "System.Boolean");
        _explosionVfxOrig = Hooks.Install(_explosionVfx,
            (nint)(delegate* unmanaged<nint, Vec3*, Vec3*, float, byte, nint, void>)&ExplosionVfxHook, "WorldService.PlayExplosionVfx");
    }

    [UnmanagedCallersOnly]
    private static void HarvestHook(nint self, nint carrot, byte applyForce, nint tool, nint anim, nint method)
    {
        int pid = -1;
        try { if (carrot != 0) pid = *(int*)(carrot + _dynPidOff); } catch (Exception e) { Log.Error("HarvestCarrot pre", e); }
        ((delegate* unmanaged<nint, nint, byte, nint, nint, nint, void>)_harvestOrig)(self, carrot, applyForce, tool, anim, method);
        try
        {
            LootStirred(pid);
            // It may be in the inventory now, or only knocked away (full inventory, a tool that can't pick up): the
            // others are told once that's clear. RemoveCarrotAt follows its own.
            if (pid < 0 || _inRemoveAt > 0 || _net == null || _applyingRemote || _loadingDepth > 0) return;
            FollowCarrot(ManagerName(self), pid, Follow.Moved);
        }
        catch (Exception e) { Log.Error("HarvestCarrot hook", e); }
    }

    // A blast whose tool picks carrots up (a grenade from the launcher) takes some straight away, inside the game's
    // dig (no hookable call: TryPickupExplosionCarrot is inlined); the rest fly, land and lie. Our replay elsewhere
    // has no pickup tool, so there all of them land. Each carrot of the blast is followed (CarrotCheck.cs): one that
    // is gone here instead of flying or lying was picked up, and is taken on the other side too.
    private static bool _blasting;
    private static readonly List<(string name, int pid, int field)> _blastDug = new();
    public static long BlastPickupsSent;

    /// <summary>Within a blast that is another player's, or the boss's, and that every game plays for itself. It can dig up a few
    /// carrots more in one game than in the others: it is somewhere else by a hand's breadth, or they had taken more damage there.</summary>
    private static bool _replaying;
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

    /// <summary>Carrots that another game may sell, and this one may not (MaySell): another player dug them up, touched them
    /// last or has taken them.</summary>
    private static readonly HashSet<(nint manager, int pid)> FlungElsewhere = new();
    private static nint _trySellCarrotOrig;
    public static long CarrotSales, CarrotSalesBlocked;

    [UnmanagedCallersOnly]
    private static byte TrySellCarrotHook(nint self, nint sellPoint, nint carrot, nint method) // sellPoint: an EntityId, by value
    {
        int pid = -1;
        try
        {
            if (carrot != 0) pid = *(int*)(carrot + _dynPidOff);
            if (!MaySell(self, pid)) { CarrotSalesBlocked++; return 0; }
        }
        catch (Exception e) { LogOnceSync("TrySellDynamicCarrot pre", e); }
        float got = _frameCoinsGot;
        byte sold = ((delegate* unmanaged<nint, nint, nint, nint, byte>)_trySellCarrotOrig)(self, sellPoint, carrot, method);
        try { if (sold != 0) CarrotSold(self, pid, _frameCoinsGot - got); }
        catch (Exception e) { LogOnceSync("TrySellDynamicCarrot hook", e); }
        return sold;
    }

    private static nint _robotCollectOrig, _vacuumOrig;
    public static long RobotCollects;
    private static bool _airTaken; // since the last look: something took carrots that can have been in the air
    /// <summary>Per manager: the carrots in the air a frame ago.</summary>
    private static readonly Dictionary<nint, List<int>> InTheAir = new();

    /// <summary>Carrots that everyone knows are taken: by another player, or here and told. Not to be sent (again).</summary>
    private static readonly HashSet<(nint manager, int pid)> GoneForAll = new();

    [UnmanagedCallersOnly]
    private static void RobotCollectHook(nint self, int fieldId, nint method)
    {
        ((delegate* unmanaged<nint, int, nint, void>)_robotCollectOrig)(self, fieldId, method);
        _airTaken = true;
        RobotCollects++;
    }

    /// <summary>A sell point that was just bought sucks in the carrots around it, only in the game of the player who bought it.</summary>
    [UnmanagedCallersOnly]
    private static byte VacuumHook(nint self, Vec3* pos, float radius, float damage, float exponent, nint sellPoint, int* budget, nint method)
    {
        byte more = ((delegate* unmanaged<nint, Vec3*, float, float, float, nint, int*, nint, byte>)_vacuumOrig)(self, pos, radius, damage, exponent, sellPoint, budget, method);
        _airTaken = true;
        return more;
    }

    /// <summary>Once per frame. A robot's or a sell point's pickup of a lying carrot is noticed by SaveDugUpHook, but they also
    /// take carrots out of the air, and nothing tells which: one of those that were there a frame ago and are nowhere now. Those
    /// of another player's blast weren't followed, so they stayed in everyone else's world.</summary>
    private static void AirTick()
    {
        foreach (var (m, name) in ManagerEntries())
        {
            if (!InTheAir.TryGetValue(m, out var air)) InTheAir[m] = air = new();
            if (_airTaken && air.Count > 0)
            {
                var moving = LooseMoving(m);
                foreach (int pid in air) if (!moving.Contains(pid)) FollowCarrot(name, pid, Follow.Blast); // like a blast's own: nothing is sent for one that landed
            }
            air.Clear();
            foreach (var c in MovingCarrots(m)) if (Moves(c) && *(int*)(c + _dynPidOff) is >= 0 and var pid) air.Add(pid);
        }
        _airTaken = false;
    }

    [UnmanagedCallersOnly]
    private static void ExplosionVfxHook(nint self, Vec3* pos, Vec3* normal, float radius, byte sound, nint method)
    {
        ((delegate* unmanaged<nint, Vec3*, Vec3*, float, byte, nint, void>)_explosionVfxOrig)(self, pos, normal, radius, sound, method);
        try
        {
            if (_net == null || _applyingRemote || _loadingDepth > 0) return;
            Vec3 p = *pos, n = *normal;
            Send(EvExplosion, w => { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); w.Write(n.X); w.Write(n.Y); w.Write(n.Z); w.Write(radius); w.Write(sound); });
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
                Send(EvCarrotBlast, w =>
                {
                    w.Write(name); w.Write(p.X); w.Write(p.Y); w.Write(p.Z);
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
                Send(Ev.CarrotDug, w => { w.Write(name); w.Write(pid); w.Write(field); w.Write(DugLaunched); });
                FollowCarrot(name, pid, Follow.Blast);
            }
        }
        catch (Exception e) { Log.Error("DigUpInRadius send", e); }
        finally { _blastDug.Clear(); }
    }

    [UnmanagedCallersOnly]
    private static void RemoveCarrotAtHook(nint self, nint chunk, int index, byte addForce, nint tool, nint anim, nint method)
    {
        int pid = -1;
        bool lying = false, pull = false;
        int carrotsBefore = -1;
        try
        {
            pid = ChunkPid(chunk, index);
            lying = pid >= 0 && IsCollected(self, pid);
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
                FollowCarrot(ManagerName(self), pid, Follow.Moved);
            }
        }
        catch (Exception e) { Log.Error("RemoveCarrotAt hook", e); }
    }

    private static int ChunkPid(nint chunk, int index)
    {
        var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
        return index >= 0 && index < len ? ((int*)ptr)[index] : -1;
    }

    /// <summary>A new world: pickups still waiting, blasts being watched and what was in the air belong to the old one
    /// (the same carrot ids exist in the new world, still in the ground).</summary>
    private static void ForgetLooseCarrots()
    {
        PendingTaken.Clear();
        ForgetCarrotCheck();
        InTheAir.Clear();
        GoneForAll.Clear();
        FlungElsewhere.Clear();
        DugInReplay.Clear();
        Fallen.Clear();
        ForgetLoot();
    }

    /// <summary>Removes a lying carrot (dug up: flagged collected) by persistent id from whichever chunk holds it.
    /// False if absent. A carrot still in the ground is never taken this way.</summary>
    private static bool RemoveFromChunks(nint manager, int pid)
    {
        if (!IsCollected(manager, pid)) return false;
        var (chunk, index) = FindCarrot(manager, pid);
        if (chunk == 0) return false;
        TakeLying(manager, chunk, index, pid);
        return true;
    }

    /// <summary>Takes a lying carrot away for good. The game also keeps every lying carrot it has ever saved in a
    /// list for the next save, and SaveDugUpCarrot on a carrot already dug up takes it off that list. Without that,
    /// carrots friends had picked up were still in the host's save: a player who joined later saw them, the host
    /// didn't.</summary>
    private static void TakeLying(nint manager, nint chunk, int index, int pid)
    {
        int noField = -1;
        bool was = _applyingRemote;
        _applyingRemote = true;
        try
        {
            Il2Cpp.Invoke(_saveDugUpCarrot, manager, (nint)(&pid), (nint)(&noField));
            RemoveFromChunk(chunk, index);
        }
        finally { _applyingRemote = was; }
        GoneForAll.Add((manager, pid));
    }

    private static bool ApplyFlightEvent(Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case EvCarrotBlast:
            {
                var name = r.ReadString();
                var pos = new Vec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                float radius = r.ReadSingle(), impulse = r.ReadSingle(), up = r.ReadSingle(), torque = r.ReadSingle(), damage = r.ReadSingle();
                var m = ManagerByName(name);
                if (m == 0) { Log.Warn($"blast: no manager '{name}'"); return true; }
                // No pickup tool here: the carrots fly and land; whoever dug them collects them in their own world.
                Il2Cpp.Invoke(_digUpInRadius, m, (nint)(&pos), (nint)(&radius), (nint)(&impulse), (nint)(&up), (nint)(&torque), 0, (nint)(&damage));
                BlastsReplayed++;
                return true;
            }
            case EvExplosion:
            {
                var p = new Vec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var n = new Vec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                float radius = r.ReadSingle();
                byte sound = r.ReadByte();
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                if (world == 0) return true;
                Il2Cpp.Invoke(_explosionVfx, world, (nint)(&p), (nint)(&n), (nint)(&radius), (nint)(&sound));
                ExplosionsShown++;
                return true;
            }
            case EvCarrotTaken:
            {
                var name = r.ReadString();
                int pid = r.ReadInt32();
                TakeOnceDown(ManagerByName(name), name, pid); // by the next FlightTick: one walk over the carrots for all that came in together
                _nextFlightRetry = 0;
                return true;
            }
            case EvCarrotMoved:
            {
                var name = r.ReadString();
                int pid = r.ReadInt32();
                var pose = ReadPose(r);
                PendingMoves[(name, pid)] = (pose, NotLaunched.Remove((name, pid)), Unity.RealTime + 20f);
                return true;
            }
        }
        return false;
    }

    private static float _nextFlightRetry;

    /// <summary>Once per frame: retry pickups of carrots that were still in the air here.</summary>
    public static void FlightTick()
    {
        float now = Unity.RealTime;
        AirTick();
        ReplayTick(now);
        FallenTick(now);
        if (GoneForAll.Count > 4096) GoneForAll.Clear();
        if (FlungElsewhere.Count > 100_000) FlungElsewhere.Clear(); // the first ones landed long ago
        FollowTick(now);
        CheckTick(now);
        if (PendingTaken.Count == 0) return;
        if (now < _nextFlightRetry) return;
        _nextFlightRetry = now + 0.5f;
        // One walk over the carrots per manager, however many are pending. A walk for each pending carrot froze the
        // game for 25-70 ms twice a second while friends were harvesting (1.1.0).
        foreach (var name in PendingTaken.Select(p => p.manager).Distinct().ToList())
        {
            var m = ManagerByName(name);
            if (m == 0) continue;
            var wanted = new HashSet<int>();
            // Only lying ones can be taken.
            foreach (var p in PendingTaken) if (p.manager == name && IsCollected(m, p.pid)) wanted.Add(p.pid);
            if (wanted.Count == 0) continue;
            var taken = RemoveFromChunks(m, wanted);
            if (taken.Count == 0) continue;
            LyingTakenRemotely += PendingTaken.RemoveAll(p => p.manager == name && taken.Contains(p.pid));
        }
        // Still in the air here after all that time: keep waiting, or it would land and stay.
        for (int i = PendingTaken.Count - 1; i >= 0; i--)
        {
            var p = PendingTaken[i];
            if (now <= p.until) continue;
            var m = ManagerByName(p.manager);
            if (m != 0 && LooseMoving(m).Contains(p.pid)) { PendingTaken[i] = (p.manager, p.pid, now + 15f); continue; }
            PendingTaken.RemoveAt(i);
            LyingTakenMissed++;
        }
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
            var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
            if (!AnyBetween(ptr, len, lo, hi)) continue;
            for (int i = 0; i < len;)
            {
                int pid = ((int*)ptr)[i];
                if (!wanted.Remove(pid) || !IsCollected(manager, pid)) { i++; continue; } // still planted here: not a lying one
                TakeLying(manager, chunk, i, pid);
                taken.Add(pid);
                (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff); // another carrot may sit at this index now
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
            var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
            for (int i = 0; i < len; i++)
            {
                int id = ((int*)ptr)[i];
                if (!IsCollected(manager, id)) continue;
                count++;
                hash += (long)id * 2654435761L % 1000000007L;
            }
        }
        return (count, hash);
    }
}
