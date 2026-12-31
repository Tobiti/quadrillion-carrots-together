using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The robot beacon. Every game has its own Beacon tool, but robots only work on the host, so the host's beacon is the
/// one they follow. There is one beacon for everyone, and the last one placed wins:
///   - Placing it anywhere sends where it went. The host places its own beacon there (Beacon.Place: robots are
///     recruited and head to it); clients only show the beacon there (Beacon.SpawnBeacon, which also retires the
///     previous one), so no robot listens to a client's beacon.
///   - Of two placed at the same moment, the one the host hears of last wins: the robots go there. Everyone hears of
///     placements in the host's order, only not of their own: whoever placed the last one hears of the other's after it
///     and would show that one. So the host tells them theirs again.
///   - A world joined later gets the host's beacon from the host's save, like everything else.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvBeaconPlaced = (Ev)80;

    private static nint _beaconClass, _beaconPlaceOrig, _beaconSpawn, _beaconTryPlace, _beaconFeedback, _beaconGetIsPlaced,
        _beaconGetPosition, _placeMethod;
    private static int _beaconRobotsOff;
    private static bool _beaconInit;
    public static int BeaconsSent, BeaconsApplied, BeaconsFailed;
    /// <summary>Host: longer than a message takes to anyone.</summary>
    private const float BeaconCrossSeconds = 5f;
    private static byte _beaconBy; // host: whose placement went out last (one told again is the host's), and when
    private static float _beaconAt = -10f;

    private static void InitBeacons()
    {
        _beaconClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "Beacon");
        _beaconSpawn = Il2Cpp.Method(_beaconClass, "SpawnBeacon", 3);
        _beaconTryPlace = Il2Cpp.Method(_beaconClass, "TryPlace", 1);
        _beaconFeedback = Il2Cpp.Method(_beaconClass, "PlayPlacementFeedback", 0);
        _beaconGetIsPlaced = Il2Cpp.Method(_beaconClass, "get_IsPlaced", 0);
        _beaconGetPosition = Il2Cpp.Method(_beaconClass, "get_Position", 0);
        _beaconRobotsOff = Il2Cpp.FieldOffset(_beaconClass, "_robots");
        _placeMethod = Il2Cpp.Method(_beaconClass, "Place", 3);
        _beaconPlaceOrig = Hooks.Install(_placeMethod,
            (nint)(delegate* unmanaged<nint, Vec3*, nint, byte, nint, void>)&BeaconPlaceHook, "Beacon.Place");
        _beaconInit = true;
    }

    private static nint LocalBeacon()
    {
        foreach (var b in FindAll(_beaconClass))
            if (Unity.Alive(b)) return b;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void BeaconPlaceHook(nint self, Vec3* pos, nint zone, byte flight, nint method)
    {
        bool client = _net != null && _net.Connected && !_net.IsHost;
        if (!client)
        {
            // Single player or the host: the real thing (robots follow it).
            ((delegate* unmanaged<nint, Vec3*, nint, byte, nint, void>)_beaconPlaceOrig)(self, pos, zone, flight, method);
        }
        else
        {
            // A client only shows the beacon: the host's robots follow the host's copy of it.
            try
            {
                Il2Cpp.Invoke(_beaconSpawn, self, (nint)pos, zone, (nint)(&flight));
                if (!_applyingRemote) Il2Cpp.Invoke(_beaconFeedback, self);
            }
            catch (Exception e) { Log.Error("beacon: showing it", e); }
        }
        try
        {
            if (_net != null && !_applyingRemote)
            {
                var p = *pos;
                Send(EvBeaconPlaced, w => { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); });
                if (_net.IsHost) BeaconOrder(MyId, p);
                BeaconsSent++;
                Log.Info($"beacon: placed at {p.X:0.0},{p.Y:0.0},{p.Z:0.0}");
            }
        }
        catch (Exception e) { Log.Error("Beacon.Place hook", e); }
    }

    /// <summary>Host, for every beacon placed: tells a player theirs again if someone else's may have reached them after it.
    /// Not each time, because an older version shows it as placed once more. Once told, their next ones are repeated too,
    /// or this one could reach them after the next.</summary>
    private static void BeaconOrder(byte by, Vec3 pos)
    {
        float now = Unity.RealTime;
        bool again = by != MyId && by != _beaconBy && now - _beaconAt < BeaconCrossSeconds;
        _beaconBy = again ? MyId : by;
        _beaconAt = now;
        if (again) _net!.SendEventTo(by, Packet(EvBeaconPlaced, w => WriteVec(w, pos)));
    }

    private static bool ApplyBeaconEvent(byte origin, Ev kind, BinaryReader r)
    {
        if (kind != EvBeaconPlaced) return false;
        var pos = new Vec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        if (_net!.IsHost) BeaconOrder(origin, pos);
        if (!_beaconInit) return true;
        var beacon = LocalBeacon();
        if (beacon == 0) { Log.Warn("beacon: no Beacon tool here to place"); BeaconsFailed++; return true; }
        // Ours, told again: it stands there already.
        if (!_net.IsHost && BeaconAt(beacon) is { } at && at.DistanceTo(pos) < 0.5f) return true;
        // TryPlace finds the zone for the spot and calls Place, which the hook above turns into the right thing here.
        bool ok = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_beaconTryPlace, beacon, (nint)(&pos))) != 0;
        if (!ok && !_net.IsHost)
        {
            // Not a spot this game accepts (it should be the same world): show it there anyway.
            byte flight = 0;
            Il2Cpp.Invoke(_beaconSpawn, beacon, (nint)(&pos), 0, (nint)(&flight));
        }
        if (ok) BeaconsApplied++; else BeaconsFailed++;
        Log.Info($"beacon: someone placed it at {pos.X:0.0},{pos.Y:0.0},{pos.Z:0.0}{(ok ? "" : " (spot refused here)")}");
        return true;
    }

    /// <summary>Where it stands; null: not placed.</summary>
    private static Vec3? BeaconAt(nint b) => Flag(_beaconGetIsPlaced, b) ? Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(_beaconGetPosition, b)) : null;

    private static void WriteBeacon(Utf8JsonWriter w)
    {
        w.WriteStartObject("beacon");
        var b = _beaconInit ? LocalBeacon() : 0;
        w.WriteBoolean("found", b != 0);
        if (b != 0)
        {
            var at = BeaconAt(b);
            w.WriteBoolean("placed", at != null);
            if (at is { } p) w.WriteVec("pos", p);
            var robots = *(nint*)(b + _beaconRobotsOff);
            w.WriteNumber("robots", robots == 0 ? 0 : *(int*)(robots + 0x18)); // List<T>._size
        }
        int lamps = 0;
        var lampClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "BeaconLamp");
        foreach (var l in FindAll(lampClass))
            if (Unity.Alive(l) && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_goActiveSelf, Unity.ComponentGameObject(l))) != 0) lamps++;
        w.WriteNumber("lamps", lamps);
        w.WriteNumber("sent", BeaconsSent);
        w.WriteNumber("applied", BeaconsApplied);
        w.WriteNumber("failed", BeaconsFailed);
        w.WriteEndObject();
    }

    private static bool? HandleBeaconCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "beacon":
                WriteBeacon(w);
                return true;
            case "beacon_place":
            {
                // {"cmd":"beacon_place","pos":[x,y,z]}: place the beacon as this player would (a local placement).
                var a = req.GetProperty("pos");
                var pos = new Vec3(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
                var b = LocalBeacon();
                bool ok = b != 0 && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_beaconTryPlace, b, (nint)(&pos))) != 0;
                w.WriteBoolean("placed", ok);
                WriteBeacon(w);
                return true;
            }
        }
        return null;
    }
}
