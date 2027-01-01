using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// The game's lever for lost carrots. It plants everything that isn't sold again: what lies around, what boxes and robots
/// hold, and what each field's counts say is missing besides. Dead mandragoras come back, too. The game only knows what its
/// own player carries, so here the others' carrots are counted with them, or they would grow a second time.
/// Then carrots are in the ground that the others' games know as dug up. The carrot check can't tell them (it takes a carrot
/// dug up anywhere for dug up everywhere), so they get the whole world again, as when the host loads another one.
/// </summary>
internal static unsafe partial class Sync
{
    private static nint _replantLeverClass, _leverInteract, _leverOrig, _replantLostOrig, _cargoByFieldOrig;
    private static Dictionary<int, int>? _carriedByOthers; // of each field; only while the lever works
    private static int _leverPlanted;

    private static void InitLever()
    {
        _replantLeverClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "ReplantLever");
        _leverInteract = Il2Cpp.Method(_replantLeverClass, "Interact", 1);
        _leverOrig = Hooks.Install(_leverInteract, (nint)(delegate* unmanaged<nint, nint, nint, void>)&LeverHook, "ReplantLever.Interact");
        _replantLostOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "ReplantLostCarrots", 0),
            (nint)(delegate* unmanaged<nint, nint, int>)&ReplantLostHook, "WorldService.ReplantLostCarrots");
        _cargoByFieldOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "GetCarrotCargoByField", 0),
            (nint)(delegate* unmanaged<nint, nint, nint>)&CargoByFieldHook, "WorldService.GetCarrotCargoByField");
    }

    [UnmanagedCallersOnly]
    private static void LeverHook(nint self, nint data, nint method)
    {
        // Only the host knows what everyone carries, and its world is the one that counts.
        if (_net is { IsHost: false, Connected: true }) { Chat.Notice(Tr("Only the host can pull this lever.")); return; }
        ((delegate* unmanaged<nint, nint, nint, void>)_leverOrig)(self, data, method);
    }

    /// <summary>What the lever does, once it isn't too soon after the last time. Returns how many carrots and mandragoras are back.</summary>
    [UnmanagedCallersOnly]
    private static int ReplantLostHook(nint self, nint method)
    {
        _leverPlanted = 0;
        try
        {
            if (_net is not { IsHost: false })
            {
                SettleUnreported();
                _carriedByOthers = CarriedByOthers();
            }
        }
        catch (Exception e) { Log.Error("ReplantLostCarrots hook", e); return 0; } // rather none than some of them twice
        try { _leverPlanted = ((delegate* unmanaged<nint, nint, int>)_replantLostOrig)(self, method); }
        finally { _carriedByOthers = null; }
        try { if (_leverPlanted > 0 && _net is { IsHost: true }) OthersNeedThisWorld(); }
        catch (Exception e) { Log.Error("ReplantLostCarrots hook", e); }
        return _leverPlanted;
    }

    /// <summary>How many carrots of each field are with the game's player, robots, boxes and drones: a new array each time.</summary>
    [UnmanagedCallersOnly]
    private static nint CargoByFieldHook(nint self, nint method)
    {
        var counts = ((delegate* unmanaged<nint, nint, nint>)_cargoByFieldOrig)(self, method);
        if (_carriedByOthers != null && counts != 0)
            foreach (var (field, n) in _carriedByOthers)
                if (field < *(long*)(counts + 0x18)) ((int*)(counts + 0x20))[field] += n;
        return counts;
    }

    /// <summary>The carrots of each field (by its id) that the others carry in this world, whether they are here or not: whoever
    /// comes back still has them.</summary>
    private static Dictionary<int, int> CarriedByOthers()
    {
        var res = new Dictionary<int, int>();
        void Add(int field, int n) { if (n > 0) res[field] = res.GetValueOrDefault(field) + n; }
        foreach (var inv in _players.Values)
            for (int f = 0; f < inv.ByField.Length; f++) Add(f, inv.ByField[f]);
        foreach (var f in Emotes.Node.Underway(_players.Values.SelectMany(i => i.Gifts))) Add(f, 1);
        return res;
    }

    /// <summary>Host: the others' world isn't this one any more. They connect again and get it, with what they had when the lever
    /// counted it: something picked up a moment later is in the ground again.</summary>
    private static void OthersNeedThisWorld()
    {
        // Nobody will hear any more that they were too late for a carrot. What was paid twice until now goes back all the same.
        foreach (var player in Late.Select(l => l.Player).Distinct().ToList()) SettleLate(player);
        float owed = _coinsOwed;
        ForgetLooseCarrots(); // carrots followed until now may be planted again
        _coinsOwed = owed;
        var inWorld = OtherPlayers();
        // The copy with the higher revision counts. A player's own goes up by one with every change, far behind the time in ms.
        foreach (var p in inWorld)
            if (_net!.Peers.TryGetValue(p.id, out var peer) && InvOf(peer) is { } inv)
                inv.Rev = Math.Max(inv.Rev + 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        HostWorldChanged();
        Log.Info($"lever: {_leverPlanted} carrots and mandragoras are back; {inWorld.Count} player(s) load the world again");
        if (inWorld.Count > 0) Chat.Notice(Tr("The lever changed the whole world: the others load it again now."));
    }
}
