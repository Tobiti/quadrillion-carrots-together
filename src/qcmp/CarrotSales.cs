using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Carrots that are sold while they move: they roll or fly into a sell point, or fall out of the world, for which the game
/// pays as well. Every game moves the loose carrots itself, so the same one can get there in several games, or in one only.
/// It is paid once:
/// 1. One game may sell it: the one whose player dug it up or touched it last. The others have it in FlungElsewhere.
/// 2. That game tells the others at once. The carrot check would put it back otherwise, to be sold again.
/// 3. Both touched it at the same moment, and both sold it before they heard of each other: one of them is paid back (Taken.cs).
/// </summary>
internal static unsafe partial class Sync
{
    private static nint _cullOrig, _sellCarrot;
    private static int _respawnPlaneOff;

    private static void InitCarrotSales()
    {
        _sellCarrot = Il2Cpp.Method(_inventoryClass, "SellCarrot", 2);
        _respawnPlaneOff = Il2Cpp.FieldOffset(_worldServiceClass, "RespawnPlaneHeight");
        _cullOrig = Hooks.Install(Il2Cpp.Method(_cmbClass, "CullInteractiveCarrots", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&CullHook, "CarrotManagerBurst.CullInteractiveCarrots");
    }

    /// <summary>Whether this game sells a moving carrot. While it still loads the host's world it sells none: those in the air
    /// there are another player's (FlyingIsTheirs).</summary>
    private static bool MaySell(nint manager, int pid) =>
        _net == null || _join != JoinState.Loading && !FlungElsewhere.Contains((manager, pid));

    /// <summary>Client, in the host's world at last: what was in the air when that was saved flies here once more, but whoever
    /// dug it up sells it.</summary>
    private static void FlyingIsTheirs()
    {
        RefreshManagers(fresh: true);
        foreach (var (m, _) in ManagerEntries())
            foreach (int pid in LooseMoving(m)) if (pid >= 0) FlungElsewhere.Add((m, pid));
    }

    /// <summary>This game sold a moving carrot. The boss's have no id of the game's: Loot.cs tells about them.</summary>
    private static void CarrotSold(nint manager, int pid, int field)
    {
        CarrotSales++;
        if (pid < 0 || _net == null) return;
        var name = ManagerName(manager);
        Followed.Remove((name, pid));
        Took(manager, name, pid, field, CarrotPrice());
    }

    // ---------------------------------------------------------------- out of the world

    /// <summary>Carrots of others that fell out of the world here. They lie down there until their own game has told what became
    /// of them. It may have them lying on the ground: then the host decides, whose world is the truth.</summary>
    private static readonly Dictionary<(string name, int pid), float> Fallen = new();
    private const float FallenSeconds = 10f;

    private static float RespawnPlane() =>
        Il2Cpp.Invoke(_gameGetWorld, 0) is not 0 and var world ? *(float*)(world + _respawnPlaneOff) : float.NegativeInfinity;

    /// <summary>Once per frame and manager: the game sells every moving carrot that is below the world.</summary>
    [UnmanagedCallersOnly]
    private static void CullHook(nint self, nint method)
    {
        List<(int pid, int field)>? sells = null;
        try { if (_net != null) sells = FallOut(self); }
        catch (Exception e) { LogOnceSync("CullInteractiveCarrots pre", e); }
        ((delegate* unmanaged<nint, nint, void>)_cullOrig)(self, method);
        if (sells == null) return;
        try { foreach (var (pid, field) in sells) CarrotSold(self, pid, field); }
        catch (Exception e) { LogOnceSync("CullInteractiveCarrots hook", e); }
    }

    /// <summary>Keeps those that aren't this game's to sell from being sold, and returns the others the game is about to sell.</summary>
    private static List<(int pid, int field)>? FallOut(nint manager)
    {
        List<(int, int)>? sells = null; // rarely anything: this runs every frame
        var moving = MovingCarrots(manager);
        if (moving.Length == 0) return null;
        float plane = RespawnPlane();
        for (int i = moving.Length - 1; i >= 0; i--) // from the end: whatever moves when one goes has been looked at
        {
            var c = moving[i];
            if (c == 0 || !(((Vec3*)(c + _dynPosOff))->Y < plane)) continue;
            int pid = *(int*)(c + _dynPidOff);
            if (pid is < 0 and > Guard.FirstLoot || MaySell(manager, pid)) { (sells ??= []).Add((pid, *(int*)(c + _dynFieldOff))); continue; }
            var pose = PoseOf(c);
            bool taken = !Moves(c); // the game pays for those as well
            Il2Cpp.Invoke(_removeDynamic, manager, c);
            CarrotSalesBlocked++;
            if (taken) continue;
            RestoreLying(manager, pid, pose);
            if (pid < 0) continue; // the boss's: the host tells where it is, or that it's gone
            var key = (ManagerName(manager), pid);
            Followed.Remove(key);
            Fallen[key] = Unity.RealTime + FallenSeconds;
        }
        return sells;
    }

    private static void FallenTick(float now)
    {
        if (Fallen.Count == 0 || Inventory() == 0) return;
        foreach (var due in Fallen.Where(f => now >= f.Value).Select(f => f.Key).GroupBy(k => k.name).ToList())
        {
            foreach (var key in due) Fallen.Remove(key);
            var m = ManagerByName(due.Key);
            if (m == 0) continue;
            // Those still down there: nobody has sold them, or moved them to where they lie in the other game.
            float plane = RespawnPlane() + 1f;
            var left = FindInChunks(m, due.Select(k => k.pid).ToHashSet()).Select(f => (pid: f.Key, pose: PoseAt(f.Value.chunk, f.Value.index)))
                .Where(f => f.pose.Pos.Y < plane).ToDictionary(f => f.pid, f => f.pose.Field);
            var taken = RemoveFromChunks(m, left.Keys.ToHashSet());
            if (_net is { IsHost: false }) continue; // if the host still has it, the check brings it back from there
            foreach (int pid in taken)
            {
                int one = 1, field = left[pid];
                Il2Cpp.Invoke(_sellCarrot, Inventory(), (nint)(&one), (nint)(&field));
                CarrotSold(m, pid, field);
            }
        }
    }

    // ---------------------------------------------------------------- tests

    /// <summary>{"cmd":"loose","name":"..","ids":[..]}: where these dug-up carrots are in this game (below: under the world). With
    /// "at":[[x,y,z],..] they are in the air at these places from now on, in this game only, and nobody is told. With "mine":true
    /// this game may sell them, as if its player had just knocked them away. With "take":true the player picks them up, out of the
    /// ground or off it. With "forget":true they are gone in this game only (dug up, if they were planted), and nobody is told: what
    /// the carrot check is there for.</summary>
    private static bool LooseCommand(JsonElement req, Utf8JsonWriter w)
    {
        var m = ManagerByName(req.GetProperty("name").GetString() ?? "");
        if (m == 0) { w.WriteString("error", "no such manager"); return false; }
        var ids = req.GetProperty("ids").EnumerateArray().Select(i => i.GetInt32()).ToList();
        if (req.TryGetProperty("at", out var places))
            foreach (var (pid, at) in ids.Zip(places.EnumerateArray().Select(p => p.ReadVec())))
            {
                Pose pose;
                if (FindInChunks(m, [pid]).TryGetValue(pid, out var lies))
                {
                    pose = PoseAt(lies.chunk, lies.index);
                    RemoveFromChunk(lies.chunk, lies.index);
                }
                else
                {
                    nint flies = 0;
                    foreach (var c in MovingCarrots(m)) if (Moves(c) && *(int*)(c + _dynPidOff) == pid) flies = c;
                    if (flies == 0) continue;
                    pose = PoseOf(flies);
                    Il2Cpp.Invoke(_removeDynamic, m, flies);
                }
                pose.Pos = at;
                RestoreLying(m, pid, pose, flies: true);
                if (req.TryGetProperty("mine", out var mine) && mine.GetBoolean()) FlungElsewhere.Remove((m, pid));
            }
        if (req.TryGetProperty("take", out var take) && take.GetBoolean())
        {
            byte force = 0;
            var tool = PickupTool();
            if (tool == 0) { w.WriteString("error", "no tool that picks up"); return false; }
            foreach (int pid in ids)
                if (FindCarrot(m, pid) is (not 0, _) and var (chunk, index)) Il2Cpp.Invoke(_removeCarrotAt, m, chunk, (nint)(&index), (nint)(&force), tool, 0);
        }
        if (req.TryGetProperty("forget", out var forget) && forget.GetBoolean())
            foreach (int pid in ids)
                if (!IsCollected(m, pid))
                {
                    _applyingRemote = true;
                    try { ApplyCarrotDug(ManagerName(m), pid, -1); }
                    finally { _applyingRemote = false; }
                }
                else if (FindCarrot(m, pid) is (not 0 and var chunk, var index))
                {
                    TakeLying(m, chunk, index, pid);
                    GoneForAll.Remove((m, pid)); // nobody took it
                }
        var moving = LooseMoving(m);
        var lying = FindInChunks(m, ids.ToHashSet(), everywhere: true);
        float plane = RespawnPlane();
        w.WriteStartArray("where");
        foreach (int pid in ids)
            w.WriteStringValue(moving.Contains(pid) ? "flying" : !lying.TryGetValue(pid, out var at) ? "gone" : !IsCollected(m, pid) ? "planted" : PoseAt(at.chunk, at.index).Pos.Y < plane ? "below" : "lying");
        w.WriteEndArray();
        w.WriteNumber("plane", plane);
        return true;
    }
}
