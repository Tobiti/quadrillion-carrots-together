namespace Qcmp;

/// <summary>Sessions that start and stop while the game runs (Steam lobbies from the in-game panel).</summary>
internal static unsafe partial class Sync
{
    /// <summary>The session ended: forget the network and any join in progress.</summary>
    public static void Detach()
    {
        Emotes.Stop(); // while the inventory still counts as this session's
        if (_playersChanged) SavePlayers();
        if (_net != null) { _net.OnEvent = null; _net.OnReconnected = null; }
        _resync = false;
        _net = null;
        _join = JoinState.Idle;
        _incoming = null;
        _buffered.Clear();
        _continueAtFrame = 0;
        JoinStatus = "idle";
        WorldBytesReceived = 0;
        _joinRequests.Clear();
        _awaitingCapture.Clear();
        _awaitingFile.Clear();
        _haveWorld.Clear();
        _joinPlayerIds.Clear();
        try { if (!WorldBusy()) ReleaseAll(); }
        catch (Exception e) { Log.Error("letting go of what the others ran", e); }
    }

    /// <summary>The world goes on without the others: everything they ran or carried is this game's own again.</summary>
    private static void ReleaseAll()
    {
        foreach (var p in RobotsByKey.Values)
        {
            var robot = Il2Cpp.Target(p.Handle);
            p.CarriedBy = Nobody;
            p.HasTarget = false;
            if (!p.Puppeted) continue;
            p.Puppeted = false;
            if (Unity.Alive(robot)) RunAgain(robot);
        }
        foreach (var (m, p) in MandraPuppets)
        {
            if (Il2Cpp.Target(p.Handle) == m && Unity.Alive(m) && *(byte*)(m + _mandraDeadOff) == 0)
            {
                var agent = *(nint*)(m + _mandraAgentOff);
                byte on = 1;
                if (agent != 0 && Unity.Alive(agent)) Il2Cpp.Invoke(_behaviourSetEnabled, agent, (nint)(&on));
            }
            Il2Cpp.Free(p.Handle);
        }
        MandraPuppets.Clear();
        ForgetWildChases(all: true);
        foreach (var nb in NetBoxes.Values)
        {
            var box = Il2Cpp.Target(nb.Handle);
            // In the hands of a robot in the other game: here no robot has it, so it would stay out of sight for good.
            ApplyBoxFlags(nb, box, 0);
            if (Unity.Alive(box) && *(byte*)(box + _boxCarriedOff) == 0) SetKinematic(box, false);
            Il2Cpp.Free(nb.Handle);
        }
        NetBoxes.Clear();
        BoxByPtr.Clear();
        ReleaseBoss();
        ReleasePropellers(_ => true);
    }

    /// <summary>Host: what these players carried is put down where it was last seen, for everyone.</summary>
    private static void ReleaseHeldBy(Func<byte, bool> gone)
    {
        foreach (var p in RobotsByKey.Values)
        {
            if (p.CarriedBy == Nobody || p.CarriedBy == MyId || !gone(p.CarriedBy)) continue;
            var robot = Il2Cpp.Target(p.Handle);
            p.CarriedBy = Nobody;
            p.Puppeted = false;
            if (!Unity.Alive(robot)) continue;
            RunAgain(robot);
            SendRobotRelease(robot);
            Log.Info($"robot {RobotId(robot)}: its carrier left");
        }
        foreach (var nb in NetBoxes.Values)
        {
            if (nb.Owner == MyId || !gone(nb.Owner)) continue;
            var box = Il2Cpp.Target(nb.Handle);
            if (!Unity.Alive(box)) continue;
            nb.Owner = MyId;
            nb.HasTarget = false;
            SetKinematic(box, false);
            ClaimBox(nb, box);
        }
        ReleasePropellers(gone);
    }

    /// <summary>Host, for someone who gets the world now: what the others carry.</summary>
    private static List<byte[]> CarriedPackets()
    {
        var res = new List<byte[]>();
        foreach (var p in RobotsByKey.Values)
            if (p.CarriedBy != Nobody && Il2Cpp.Target(p.Handle) is var robot && Unity.Alive(robot))
                res.Add(Packet(EvRobotCarry, w => { w.Write(RobotId(robot)); w.Write(p.CarriedBy); }));
        foreach (var (field, by) in _propAway) res.Add(Packet(EvPropTaken, w => { w.Write(field); w.Write(by); }));
        return res;
    }

    /// <summary>The save folder changed under the game: make the main menu's Continue see what's there now.</summary>
    public static void ReloadSave()
    {
        try
        {
            var save = Il2Cpp.Invoke(_gameGetSave, 0);
            if (save == 0) return;
            byte has = File.Exists(Mod.WorldSavePath) ? (byte)1 : (byte)0;
            if (has != 0) Il2Cpp.Invoke(_saveTryReadWorld, save, (nint)(&has)); // requireExisting: without it the game reads a null argument
            Il2Cpp.Invoke(_saveSetHasSavedWorld, save, (nint)(&has));
            Log.Info($"save reloaded from {Mod.WorldSavePath} (exists={has})");
        }
        catch (Exception e) { Log.Error("reload save", e); }
    }
}
