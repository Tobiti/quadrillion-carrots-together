using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The drones of the air strike's ultimate (Cleanup Crew): one for each bomb, released by the plane. Each collects what lies and flies
/// where its bomb went off, puts it all down as one box after at most 20 seconds, and flies away.
/// They fly in the game of the player who called the strike, like everything a tool does:
///   - What they collect is gone for everyone as if that player had picked it up (Taken.cs). The game takes it out of the world in a
///     way of its own, past all that the mod watches elsewhere.
///   - Until they put it down, it counts as that player's: it is in the bag they report (CaptureWithSales). So it isn't lost when the
///     connection breaks, and the lever doesn't plant it a second time.
///   - The box is one like any other, told by SpawnBoxHook. A world saved while the host's drones fly has a box for each of them
///     already; who joins with it throws those away and gets the real ones (Ev.BoxTable).
///   - The others see where they fly, ten times a second. What they see only looks like a drone.
/// The swarm of drones as a tool of its own isn't in the game yet, only some code for it.
/// </summary>
internal static unsafe partial class Sync
{
    private static nint _collectForDroneOrig, _forgetDugUpOrig, _droneEnableOrig;
    private static int _droneCarrotsOff, _droneFieldsOff;
    public static long DroneCarrotsTaken, DroneBoxesLeftOut;

    private static void InitDrones()
    {
        _droneCarrotsOff = Il2Cpp.FieldOffset(_droneClass, "_carrots");
        _droneFieldsOff = Il2Cpp.FieldOffset(_droneClass, "_fields");
        _collectForDroneOrig = Hooks.Install(Il2Cpp.Method(_cmbClass, "CollectForDrone", 5),
            (nint)(delegate* unmanaged<nint, Vec3*, float, int, nint*, nint, nint, int>)&CollectForDroneHook, "CarrotManagerBurst.CollectForDrone");
        _forgetDugUpOrig = Hooks.Install(Il2Cpp.Method(_cmbClass, "ForgetDugUpCarrot", 1),
            (nint)(delegate* unmanaged<nint, int, nint, void>)&ForgetDugUpHook, "CarrotManagerBurst.ForgetDugUpCarrot");
        _droneEnableOrig = Hooks.Install(Il2Cpp.Method(_droneClass, "OnEnable", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&DroneEnableHook, "CollectorDrone.OnEnable");
    }

    // ---------------------------------------------------------------- what they collect

    private static nint* _droneFields; // kept: none outside of one call
    private static readonly List<int> _droneHad = new(); // of each field, before the last carrot. kept: filled and emptied by one call
    private static readonly List<(int pid, int field)> _droneTook = new(); // kept: so is this

    [UnmanagedCallersOnly]
    private static int CollectForDroneHook(nint self, Vec3* pos, float radius, int most, nint* fields, nint drone, nint method)
    {
        bool tell = _net != null && !_applyingRemote && _loadingDepth == 0;
        if (tell)
        {
            _droneTook.Clear();
            _droneHad.Clear();
            _droneFields = fields;
            FieldOfLast();
        }
        int n;
        try
        {
            n = ((delegate* unmanaged<nint, Vec3*, float, int, nint*, nint, nint, int>)_collectForDroneOrig)(self, pos, radius, most, fields, drone, method);
            if (tell) FieldOfLast();
        }
        finally { _droneFields = null; }
        if (!tell || _droneTook.Count == 0) return n;
        try
        {
            var name = ManagerName(self);
            foreach (var (pid, field) in _droneTook)
            {
                if (pid < 0) continue; // the boss's: Loot.cs sees that they are gone
                Followed.Remove((name, pid));
                if (Took(self, name, pid, field)) DroneCarrotsTaken++;
            }
        }
        catch (Exception e) { Log.Error("CollectForDrone hook", e); }
        finally { _droneTook.Clear(); }
        return n;
    }

    /// <summary>The game's list for the next save goes without this carrot. Within CollectForDrone that is the only sign of which ones it takes.</summary>
    [UnmanagedCallersOnly]
    private static void ForgetDugUpHook(nint self, int pid, nint method)
    {
        ((delegate* unmanaged<nint, int, nint, void>)_forgetDugUpOrig)(self, pid, method);
        if (_droneFields == null) return;
        try
        {
            FieldOfLast();
            _droneTook.Add((pid, -1));
        }
        catch (Exception e) { LogOnceSync("ForgetDugUpCarrot hook", e); }
    }

    /// <summary>The game counts each carrot with its field, in the drone's own list, before it goes on to the next one.</summary>
    private static void FieldOfLast()
    {
        var has = Il2Cpp.ArraySpan<int>(*_droneFields); // another list once a field doesn't fit into it
        for (int f = 0; f < has.Length; f++)
        {
            if (f == _droneHad.Count) _droneHad.Add(0);
            if (has[f] == _droneHad[f]) continue;
            _droneHad[f] = has[f];
            if (_droneTook.Count > 0) _droneTook[^1] = (_droneTook[^1].pid, f);
        }
    }

    // ---------------------------------------------------------------- this player's

    /// <summary>The drones that fly in this game, and the number the others know each by. Kept: LetGoneDronesGo looks whether they still live.</summary>
    private static readonly List<(nint handle, int no)> OwnDrones = new();
    private static int _droneNo; // kept: numbers must not come twice
    private static bool _showingDrone; // kept: true within one call

    [UnmanagedCallersOnly]
    private static void DroneEnableHook(nint self, nint method)
    {
        ((delegate* unmanaged<nint, nint, void>)_droneEnableOrig)(self, method);
        try
        {
            if (_showingDrone) return;
            LetGoneDronesGo(); // playing alone there is no DroneTick
            if (!OwnDrones.Exists(d => Il2Cpp.Target(d.handle) == self)) OwnDrones.Add((Il2Cpp.Pin(self), _droneNo++));
        }
        catch (Exception e) { Log.Error("CollectorDrone.OnEnable hook", e); }
    }

    private static void LetGoneDronesGo() => OwnDrones.RemoveAll(static d =>
    {
        if (Unity.Alive(Il2Cpp.Target(d.handle))) return false;
        Il2Cpp.Free(d.handle);
        return true;
    });

    /// <summary>What this player's drones have collected and not put down yet; null: nothing.</summary>
    private static PlayerInv? CargoOfDrones()
    {
        PlayerInv? res = null;
        foreach (var (handle, _) in OwnDrones)
        {
            var drone = Il2Cpp.Target(handle);
            if (!Unity.Alive(drone) || *(int*)(drone + _droneCarrotsOff) is not (> 0 and var n)) continue;
            var has = new PlayerInv { Carrots = n, ByField = Il2Cpp.IntArray(*(nint*)(drone + _droneFieldsOff)) ?? [] };
            res = res?.WithAllOf(has) ?? has;
        }
        return res;
    }

    // ---------------------------------------------------------------- the others' (Groups.Drones)

    private sealed class ShownDrone { public nint Handle; public Vec3 At, Target; public Quat Facing, Turn; public float HeardAt; } // Target, Turn: what it moves to

    private static readonly Dictionary<(byte by, int no), ShownDrone> ShownDrones = new();
    private const int MaxDronesShown = 40; // of one player: four strikes of ten bombs
    private const float DroneGoneAfter = 1.5f; // seconds without a word: its player left, or has a bad connection
    private static float _nextDroneStream;
    private static nint _airStrikeUltimateClass, _droneInstantiate, _rigidbody, _collider, _colliderSetEnabled;
    private static int _dronePrefabOff;

    private static void InitDroneView()
    {
        _airStrikeUltimateClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.Upgrades", "AirStrikeUltimate");
        _dronePrefabOff = Il2Cpp.FieldOffset(_airStrikeUltimateClass, "DronePrefab");
        _droneInstantiate = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Object"),
            "Instantiate", "UnityEngine.Object", "UnityEngine.Vector3", "UnityEngine.Quaternion", "UnityEngine.Transform");
        _rigidbody = Il2Cpp.Class("UnityEngine.PhysicsModule", "UnityEngine", "Rigidbody");
        _collider = Il2Cpp.Class("UnityEngine.PhysicsModule", "UnityEngine", "Collider");
        _colliderSetEnabled = Il2Cpp.Method(_collider, "set_enabled", 1);
    }

    /// <summary>Once per frame in gameplay: tells where this player's drones are, and moves the others'.</summary>
    private static void DroneTick(float dt)
    {
        if (OwnDrones.Count + ShownDrones.Count == 0) return; // as good as always
        float now = Unity.RealTime;
        bool flew = OwnDrones.Count > 0;
        LetGoneDronesGo();
        // All of them in one packet: what isn't in it flew away. And once more when there is none left.
        if (flew && (now >= _nextDroneStream || OwnDrones.Count == 0) && _net != null && InHostsWorld)
        {
            _nextDroneStream = now + 0.1f;
            var outgoing = new List<(int no, Vec3 at, Quat turn)>();
            foreach (var (handle, no) in OwnDrones.Take(MaxDronesShown))
            {
                var t = Unity.ComponentTransform(Il2Cpp.Target(handle));
                outgoing.Add((no, Unity.GetPosition(t), Unity.GetRotation(t)));
            }
            _net.SendStream(Poses.Packet((byte)StreamKind.Drones, outgoing, 0, outgoing.Count, static (d, w) => { w.Write(d.no); Poses.Write(w, d.at, d.turn); }));
        }

        foreach (var (key, d) in ShownDrones) // removing the current one while walking is allowed
        {
            var drone = Il2Cpp.Target(d.Handle);
            if (now - d.HeardAt > DroneGoneAfter || !Unity.Alive(drone)) { HideDrone(d); ShownDrones.Remove(key); continue; }
            float k = Math.Min(1f, dt * 15f);
            (d.At, d.Facing) = (d.At.DistanceTo(d.Target) > 10f ? d.Target : Vec3.Lerp(d.At, d.Target, k), Nlerp(d.Facing, d.Turn, k));
            Unity.Place(Unity.ComponentTransform(drone), d.At, d.Facing);
        }
    }

    private static void OnDroneStream(byte origin, BinaryReader r)
    {
        int all = r.ReadUInt16();
        for (int n = all; n > 0; n--)
        {
            int no = r.ReadInt32();
            var (at, turn) = Poses.Read(r);
            if (!ShownDrones.TryGetValue((origin, no), out var d))
            {
                if (ShownDrones.Keys.Count(k => k.by == origin) >= MaxDronesShown || ShowDrone(at, turn) is not (not 0 and var drone)) return;
                ShownDrones[(origin, no)] = d = new() { Handle = Il2Cpp.Pin(drone), At = at, Facing = turn };
            }
            (d.Target, d.Turn, d.HeardAt) = (at, turn, Unity.RealTime);
        }
        float since = Unity.RealTime - (all == 0 ? 0 : 0.15f); // one packet may have overtaken another
        foreach (var (key, d) in ShownDrones) if (key.by == origin && d.HeardAt < since) { HideDrone(d); ShownDrones.Remove(key); }
    }

    /// <summary>A copy of the game's drone, with its sound and its mark on the map. It does nothing: nobody has given it a DroneManager.</summary>
    private static nint ShowDrone(Vec3 at, Quat turn)
    {
        var ultimate = AllUpgrades().FirstOrDefault(u => Il2Cpp.ObjectClass(u) == _airStrikeUltimateClass);
        var prefab = ultimate == 0 ? 0 : *(nint*)(ultimate + _dronePrefabOff);
        if (!Unity.Alive(prefab)) return 0;
        nint drone;
        _showingDrone = true;
        try { drone = Il2Cpp.Invoke(_droneInstantiate, 0, prefab, (nint)(&at), (nint)(&turn), 0); }
        finally { _showingDrone = false; }
        if (drone == 0) return 0;
        byte yes = 1, no = 0;
        var go = Unity.ComponentGameObject(drone);
        if (Unity.GetComponent(go, _rigidbody) is not 0 and var body) Il2Cpp.Invoke(_rbSetKinematic, body, (nint)(&yes));
        if (Unity.GetComponent(go, _collider) is not 0 and var collider) Il2Cpp.Invoke(_colliderSetEnabled, collider, (nint)(&no)); // nobody bumps into it
        return drone;
    }

    private static void HideDrone(ShownDrone d)
    {
        var drone = Il2Cpp.Target(d.Handle);
        if (Unity.Alive(drone)) Unity.Destroy(Unity.ComponentGameObject(drone));
        Il2Cpp.Free(d.Handle);
    }

    /// <summary>Another world, or nobody else is there any more. This player's own go on by themselves, and when they are gone DroneTick sees it.</summary>
    private static void ForgetShownDrones()
    {
        foreach (var d in ShownDrones.Values) HideDrone(d);
        ShownDrones.Clear();
    }

    // ---------------------------------------------------------------- tests

    private static void WriteDrones(Utf8JsonWriter w)
    {
        w.WriteStartArray("drones"); // this player's
        foreach (var (handle, _) in OwnDrones)
        {
            var drone = Il2Cpp.Target(handle);
            if (!Unity.Alive(drone)) continue;
            w.WriteStartObject();
            w.WriteVec("pos", Pos(drone));
            w.WriteNumber("carrots", *(int*)(drone + _droneCarrotsOff));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("drones_shown"); // the others'
        foreach (var (key, d) in ShownDrones)
        {
            var drone = Il2Cpp.Target(d.Handle);
            if (!Unity.Alive(drone)) continue;
            w.WriteStartObject();
            w.WriteNumber("by", key.by);
            w.WriteVec("pos", Pos(drone));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("drone_carrots", DroneCarrotsTaken);
        w.WriteNumber("drone_boxes_left_out", DroneBoxesLeftOut);
    }
}
