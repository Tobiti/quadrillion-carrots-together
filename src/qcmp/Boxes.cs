using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Carrot boxes. The game spawns them from a pool with no id (WorldService.SpawnCarrotBoxAt / DespawnCarrotBox), so we
/// give each one a network id (creator's player id in the top byte). Every box has one owner who simulates its physics
/// and streams its pose; everyone else holds it kinematic and follows. Picking a box up makes you its owner. Only the
/// owner may sell it, so a box thrown into a sell point is paid once. Two players who grab the same one at the same moment are
/// both its owner until they hear of each other: if both have sold it by then, the host takes one of the sales back.
/// A robot that picks a box up only hides it, until the sale removes it. Robots work on the host, so the host becomes the
/// box's owner and has it hidden everywhere; a robot leaves alone a box in another player's hands.
/// </summary>
internal static unsafe partial class Sync
{

    private sealed class NetBox
    {
        public int Id;
        public byte Owner;
        public nint Handle;
        public Vec3 Target; public Quat TargetRot; public bool HasTarget; public float TargetAt;
        public Vec3 SentPos; public Quat SentRot; public float SentAt = -10f, MovedAt = -10f; public byte SentFlags;
        public bool Held, Hidden; // someone else's: in their hands; inside a robot
        public float LostAt = -10f; // when someone else took it from us
    }

    private static readonly Dictionary<int, NetBox> NetBoxes = new();
    private static readonly Dictionary<nint, NetBox> BoxByPtr = new();
    private static int _boxCounter; // kept: numbers must not come twice, and the old ones may still be somewhere

    /// <summary>A box that is gone, and what was in it. By: whose it was then, and who sold it besides.</summary>
    private sealed record GoneBox(HashSet<byte> By, int Amount, int[] Fields);
    /// <summary>Host: by their ids. The first it hears of has sold it, as with a carrot (Taken.cs).</summary>
    private static readonly Dictionary<int, GoneBox> GoneBoxes = new();
    /// <summary>The box that the game took the carrots out of last: it pays for them and removes the box in the same call.</summary>
    private static (int id, int amount, int[] fields) _emptied; // kept: until that call is over
    private static nint _emptyBoxOrig;
    private static nint _spawnBoxAt, _despawnBox, _spawnBoxAtOrig, _despawnBoxOrig, _tryCarryBoxOrig, _trySellBoxOrig,
        _rbSetKinematic, _boxGetByField, _boxSetCarrots;
    private const byte BoxHeld = 1, BoxInRobot = 2; // flags in the stream
    private static nint _boxTargetableOrig, _boxTargetValidOrig, _boxRobotPickupOrig, _boxStopCarrying;
    private static int _boxRigidbodyOff, _wsCarrotBoxesOff, _invCarriedBoxOff;
    public static long BoxesSpawnedRemotely, BoxPosesApplied, BoxPosesSent, BoxSalesBlocked;

    private static void InitBoxes()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots";
        _boxRigidbodyOff = Il2Cpp.FieldOffset(_boxClass, "Rigidbody");
        _wsCarrotBoxesOff = Il2Cpp.ListField(_worldServiceClass, "<CarrotBoxes>k__BackingField");
        _rbSetKinematic = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.PhysicsModule", "UnityEngine", "Rigidbody"), "set_isKinematic", 1);
        _boxGetByField = Il2Cpp.Method(_boxClass, "get_CarrotsByField", 0);
        _boxSetCarrots = Il2Cpp.Method(_boxClass, "SetCarrots", 2);
        _spawnBoxAt = Il2Cpp.Method(_worldServiceClass, "SpawnCarrotBoxAt", 5);
        _despawnBox = Il2Cpp.Method(_worldServiceClass, "DespawnCarrotBox", 1);
        _spawnBoxAtOrig = Hooks.Install(_spawnBoxAt,
            (nint)(delegate* unmanaged<nint, Vec3*, Quat*, int, nint, nint, nint, nint>)&SpawnBoxHook, "WorldService.SpawnCarrotBoxAt");
        _despawnBoxOrig = Hooks.Install(_despawnBox,
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&DespawnBoxHook, "WorldService.DespawnCarrotBox");
        _emptyBoxOrig = Hooks.Install(Il2Cpp.Method(_boxClass, "RemoveCarrots", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, int>)&EmptyBoxHook, "CarrotBox.RemoveCarrots");
        _tryCarryBoxOrig = Hooks.Install(Il2Cpp.Method(_inventoryClass, "TryCarryBox", 2),
            (nint)(delegate* unmanaged<nint, nint, byte, nint, byte>)&TryCarryBoxHook, "Inventory.TryCarryBox");
        _completeSaleOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "CompleteSale", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&CompleteSaleHook, "WorldService.CompleteSale");
        _invCarriedBoxOff = Il2Cpp.FieldOffset(_inventoryClass, "_carriedBox");
        _boxStopCarrying = Il2Cpp.Method(_boxClass, "StopCarrying", 0);
        _boxTargetableOrig = Hooks.Install(Il2Cpp.Method(_boxClass, "CanBeTargetedBy", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&BoxTargetableHook, "CarrotBox.CanBeTargetedBy");
        _boxTargetValidOrig = Hooks.Install(Il2Cpp.Method(_boxClass, "IsValidRobotTarget", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&BoxTargetValidHook, "CarrotBox.IsValidRobotTarget");
        _boxRobotPickupOrig = Hooks.Install(Il2Cpp.Method(_boxClass, "TryPickupByRobot", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&BoxRobotPickupHook, "CarrotBox.TryPickupByRobot");
        _trySellBoxOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Class(asm, ns, "SellPoint"), "TrySellBox", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&TrySellBoxHook, "SellPoint.TrySellBox");
    }

    private static byte MyId => _net?.MyId ?? 0;

    private static NetBox Register(nint box, int id, byte owner)
    {
        if (BoxByPtr.Remove(box, out var old)) { NetBoxes.Remove(old.Id); Il2Cpp.Free(old.Handle); }
        // One of ours from an earlier session with this player id: the next new one needs a number of its own.
        if ((byte)(id >> 24) == MyId) _boxCounter = Math.Max(_boxCounter, id & 0xFFFFFF);
        if (NetBoxes.Remove(id, out var clash)) { BoxByPtr.Remove(Il2Cpp.Target(clash.Handle)); Il2Cpp.Free(clash.Handle); }
        var nb = new NetBox { Id = id, Owner = owner, Handle = Il2Cpp.Pin(box) };
        NetBoxes[id] = nb;
        BoxByPtr[box] = nb;
        GoneBoxes.Remove(id); // another one, of someone who got the number of a player who left
        if (owner != MyId) SetKinematic(box, true);
        return nb;
    }

    private static void Unregister(nint box)
    {
        if (!BoxByPtr.Remove(box, out var nb)) return;
        NetBoxes.Remove(nb.Id);
        Il2Cpp.Free(nb.Handle);
    }

    private static void SetKinematic(nint box, bool on)
    {
        var rb = *(nint*)(box + _boxRigidbodyOff);
        if (rb == 0 || !Unity.Alive(rb)) return;
        byte v = on ? (byte)1 : (byte)0;
        Il2Cpp.Invoke(_rbSetKinematic, rb, (nint)(&v));
    }

    private static int[] ByField(nint box) => Il2Cpp.IntArray(Il2Cpp.Invoke(_boxGetByField, box)) ?? [];

    private static void WriteInts(BinaryWriter w, int[] v) { w.Write((ushort)v.Length); foreach (var x in v) w.Write(x); }
    private static int[] ReadInts(BinaryReader r) { var v = new int[r.ReadUInt16()]; for (int i = 0; i < v.Length; i++) v[i] = r.ReadInt32(); return v; }

    // ---------------------------------------------------------------- hooks

    private static bool _applyingBox; // kept: true within one call

    [UnmanagedCallersOnly]
    private static nint SpawnBoxHook(nint self, Vec3* pos, Quat* rot, int amount, nint byField, nint motion, nint method)
    {
        // motion: DropMotion?, by reference (how a new box drops in; the others only follow its position)
        var box = ((delegate* unmanaged<nint, Vec3*, Quat*, int, nint, nint, nint, nint>)_spawnBoxAtOrig)(self, pos, rot, amount, byField, motion, method);
        try
        {
            if (box == 0 || _applyingBox || _net == null || _applyingRemote || _loadingDepth > 0 || WorldBusy()) return box;
            int id = (MyId << 24) | (++_boxCounter & 0xFFFFFF);
            Register(box, id, MyId);
            Vec3 p = *pos; Quat q = *rot;
            var fields = ByField(box);
            Send(Ev.BoxSpawn, w =>
            {
                w.Write(id); w.WriteVec(p); w.WriteQuat(q);
                w.Write(amount); WriteInts(w, fields);
            });
        }
        catch (Exception e) { Log.Error("SpawnCarrotBoxAt hook", e); }
        return box;
    }

    /// <summary>How every sale of a box begins: thrown into a sell point, out of a player's hands or out of a robot's.</summary>
    [UnmanagedCallersOnly]
    private static int EmptyBoxHook(nint self, nint byField, nint method) // byField: where the carrots go, by reference
    {
        try { if (_net != null && BoxByPtr.TryGetValue(self, out var nb)) _emptied = (nb.Id, *(int*)(self + _boxAmountOff), ByField(self)); }
        catch (Exception e) { Log.Error("CarrotBox.RemoveCarrots hook", e); }
        return ((delegate* unmanaged<nint, nint, nint, int>)_emptyBoxOrig)(self, byField, method);
    }

    [UnmanagedCallersOnly]
    private static void DespawnBoxHook(nint self, nint box, nint method)
    {
        try
        {
            if (box != 0 && BoxByPtr.TryGetValue(box, out var nb))
            {
                int id = nb.Id;
                bool sold = _emptied.id == id && _emptied.amount > 0;
                if (sold) BoxGone(id, MyId, _emptied.amount, _emptied.fields);
                else BoxGone(id, MyId, *(int*)(box + _boxAmountOff), ByField(box));
                _emptied = default;
                Unregister(box);
                if (!_applyingRemote && _net != null) Send(Ev.BoxDespawn, w => { w.Write(id); w.Write(sold); });
            }
        }
        catch (Exception e) { Log.Error("DespawnCarrotBox hook", e); }
        ((delegate* unmanaged<nint, nint, nint, void>)_despawnBoxOrig)(self, box, method);
    }

    [UnmanagedCallersOnly]
    private static byte TryCarryBoxHook(nint self, nint box, byte animate, nint method)
    {
        var ok = ((delegate* unmanaged<nint, nint, byte, nint, byte>)_tryCarryBoxOrig)(self, box, animate, method);
        try
        {
            if (ok != 0 && box != 0 && _net != null && !_applyingRemote && BoxByPtr.TryGetValue(box, out var nb))
            {
                nb.Owner = MyId;
                nb.HasTarget = false;
                ClaimBox(nb, box);
            }
        }
        catch (Exception e) { Log.Error("TryCarryBox hook", e); }
        return ok;
    }

    private static void ClaimBox(NetBox nb, nint box)
    {
        int id = nb.Id, amount = *(int*)(box + _boxAmountOff);
        byte me = MyId, flags = BoxFlags(box);
        var fields = ByField(box);
        Send(Ev.BoxOwner, w => { w.Write(id); w.Write(me); w.Write(amount); WriteInts(w, fields); w.Write(flags); });
        nb.SentFlags = 255; // and where it is at once, as after any change: who had it before waits for that (TakeBackBoxes)
    }

    /// <summary>A box a player carries stays visible in their hands; one a robot carries is turned off.</summary>
    private static byte BoxFlags(nint box) =>
        *(byte*)(box + _boxCarriedOff) == 0 ? (byte)0
        : Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_goActiveSelf, Unity.ComponentGameObject(box))) != 0 ? BoxHeld : BoxInRobot;

    /// <summary>What the owner says about a box of theirs.</summary>
    private static void ApplyBoxFlags(NetBox nb, nint box, byte flags)
    {
        nb.Held = (flags & BoxHeld) != 0;
        bool hidden = (flags & BoxInRobot) != 0;
        if (hidden == nb.Hidden || !Unity.Alive(box)) return;
        nb.Hidden = hidden;
        Unity.SetActive(Unity.ComponentGameObject(box), !hidden);
    }

    /// <summary>Takes a box out of the hands of the player here, whatever the game thinks of it: a box that goes away while
    /// the game still has it as the carried one leaves the player unable to pick up or put down anything.</summary>
    private static void ReleaseFromHands(nint box)
    {
        var inv = Inventory();
        if (inv == 0 || *(nint*)(inv + _invCarriedBoxOff) != box) return;
        *(nint*)(inv + _invCarriedBoxOff) = 0;
        Il2Cpp.Invoke(_boxStopCarrying, box);
        Log.Info("the box in our hands went to someone else");
    }

    /// <summary>Only the host's robots take boxes, and not out of another player's hands.</summary>
    private static bool RobotMayTake(nint box) =>
        _net == null || _net.IsHost && !(BoxByPtr.TryGetValue(box, out var nb) && nb.Owner != MyId && nb.Held);

    [UnmanagedCallersOnly]
    private static byte BoxTargetableHook(nint self, nint robot, nint method) =>
        RobotMayTake(self) ? ((delegate* unmanaged<nint, nint, nint, byte>)_boxTargetableOrig)(self, robot, method) : (byte)0;

    [UnmanagedCallersOnly]
    private static byte BoxTargetValidHook(nint self, nint robot, nint method) =>
        RobotMayTake(self) ? ((delegate* unmanaged<nint, nint, nint, byte>)_boxTargetValidOrig)(self, robot, method) : (byte)0;

    [UnmanagedCallersOnly]
    private static byte BoxRobotPickupHook(nint self, nint robot, nint method)
    {
        var ok = ((delegate* unmanaged<nint, nint, nint, byte>)_boxRobotPickupOrig)(self, robot, method);
        try
        {
            if (ok != 0 && _net != null && BoxByPtr.TryGetValue(self, out var nb))
            {
                nb.Owner = MyId;
                nb.HasTarget = false;
                nb.Held = false;
                ClaimBox(nb, self);
            }
        }
        catch (Exception e) { Log.Error("TryPickupByRobot hook", e); }
        return ok;
    }

    [UnmanagedCallersOnly]
    private static byte TrySellBoxHook(nint self, nint box, nint method)
    {
        try
        {
            // Someone else's box (they simulate it): their sell point pays, ours must not.
            if (box != 0 && _net != null && BoxByPtr.TryGetValue(box, out var nb) && nb.Owner != MyId)
            {
                BoxSalesBlocked++;
                return 0;
            }
        }
        catch (Exception e) { Log.Error("TrySellBox hook", e); }
        return ((delegate* unmanaged<nint, nint, nint, byte>)_trySellBoxOrig)(self, box, method);
    }

    private static void BoxGone(int id, byte by, int amount, int[] fields)
    {
        if (_net is { IsHost: true }) GoneBoxes[id] = new GoneBox([by], amount, fields);
    }

    /// <summary>Host: this player sold a box that was gone already, and nobody had told them yet.</summary>
    private static void BoxSoldTwice(byte player, int id, GoneBox gone)
    {
        Log.Info($"box {id:X}: player {player} sold it as well: {gone.Amount} carrots are paid back");
        float price = CarrotPrice();
        for (int f = 0; f < gone.Fields.Length; f++) if (gone.Fields[f] is > 0 and var n) Unsell(f, price * n, n);
        if (gone.Amount - gone.Fields.Sum() is > 0 and var ofNone) Unsell(-1, price * ofNone, ofNone);
    }

    private static nint _completeSaleOrig;

    private static double LocalCoins()
    {
        var inv = Inventory();
        return inv == 0 ? 0 : StatFloat(*(nint*)(inv + _invCoinsOff));
    }

    /// <summary>
    /// A sale (box, carrots or a robot's load at a sell point) pays by setting Coins.Value directly, bypassing
    /// EarnCoins: send the difference into the shared wallet.
    /// </summary>
    [UnmanagedCallersOnly]
    private static byte CompleteSaleHook(nint self, nint id, nint method)
    {
        double before = 0;
        try { before = LocalCoins(); } catch (Exception e) { Log.Error("CompleteSale pre", e); }
        var ok = ((delegate* unmanaged<nint, nint, nint, byte>)_completeSaleOrig)(self, id, method);
        try
        {
            ScaleSale(before);
            float delta = (float)(LocalCoins() - before);
            if (delta != 0) Send(Ev.CoinsDelta, w => w.Write(delta));
            _nextInvCheckMs = 0; // paid: the report without the carrots goes out together with that
        }
        catch (Exception e) { Log.Error("CompleteSale hook", e); }
        return ok;
    }

    // ---------------------------------------------------------------- events

    private static List<nint> WorldBoxes()
    {
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        // The game's list can still hold boxes of the world before (destroyed when it was left for the menu):
        // only the live ones are this world's, else a rejoining player labels the wrong boxes.
        return world == 0 ? [] : Il2Cpp.ListItems(*(nint*)(world + _wsCarrotBoxesOff)).Where(b => b != 0 && Unity.Alive(b)).ToList();
    }

    /// <summary>Host, at world capture for a joiner: box ids in save order, so the joiner can label the boxes it loads.</summary>
    private static byte[] BoxTablePacket()
    {
        var boxes = WorldBoxes();
        return Packet(Ev.BoxTable, w =>
        {
            w.Write((ushort)boxes.Count);
            foreach (var b in boxes)
            {
                if (!BoxByPtr.TryGetValue(b, out var nb)) nb = Register(b, (MyId << 24) | (++_boxCounter & 0xFFFFFF), MyId);
                w.Write(nb.Id); w.Write(nb.Owner);
                w.WriteVec(Pos(b));
                w.Write(*(int*)(b + _boxAmountOff));
            }
        });
    }

    private static bool ApplyBoxEvent(byte origin, Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case Ev.BoxSpawn:
            {
                int id = r.ReadInt32();
                var p = r.ReadVec();
                var q = r.ReadQuat();
                int amount = r.ReadInt32();
                var fields = ReadInts(r);
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                if (world == 0) return true;
                nint box;
                var noMotion = stackalloc byte[256]; // an empty DropMotion?
                new Span<byte>(noMotion, 256).Clear();
                _applyingBox = true;
                try { box = Il2Cpp.Invoke(_spawnBoxAt, world, (nint)(&p), (nint)(&q), (nint)(&amount), fields.Length > 0 ? Il2Cpp.NewIntArray(fields) : 0, (nint)noMotion); }
                finally { _applyingBox = false; }
                if (box == 0) { Log.Warn($"box {id:X}: spawn failed"); return true; }
                var nb = Register(box, id, (byte)(id >> 24));
                nb.Target = p; nb.TargetRot = q; nb.HasTarget = true; nb.TargetAt = Unity.RealTime;
                BoxesSpawnedRemotely++;
                return true;
            }
            case Ev.BoxDespawn:
            {
                int id = r.ReadInt32();
                bool sold = r.ReadBoolean();
                if (!NetBoxes.TryGetValue(id, out var nb))
                {
                    if (!GoneBoxes.TryGetValue(id, out var gone)) Log.Warn($"box {id:X}: despawn of unknown box");
                    else if (sold && gone.By.Add(origin)) BoxSoldTwice(origin, id, gone);
                    return true;
                }
                var box = Il2Cpp.Target(nb.Handle);
                if (Unity.Alive(box))
                {
                    BoxGone(id, origin, *(int*)(box + _boxAmountOff), ByField(box));
                    ReleaseFromHands(box);
                }
                Unregister(box);
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                if (world != 0 && Unity.Alive(box)) Il2Cpp.Invoke(_despawnBox, world, box);
                return true;
            }
            case Ev.BoxOwner:
            {
                int id = r.ReadInt32();
                byte owner = r.ReadByte();
                int amount = r.ReadInt32();
                var fields = ReadInts(r);
                byte flags = r.ReadByte();
                if (!NetBoxes.TryGetValue(id, out var nb)) { Log.Warn($"box {id:X}: owner change of unknown box"); return true; }
                var box = Il2Cpp.Target(nb.Handle);
                if (owner != MyId && nb.Owner == MyId && Unity.Alive(box) && *(byte*)(box + _boxCarriedOff) != 0)
                {
                    // In two pairs of hands (or in a robot of the host): the lower player id keeps it, in every game.
                    if (MyId < owner)
                    {
                        SendNews(() => ClaimBox(nb, box));
                        return true;
                    }
                    ReleaseFromHands(box);
                }
                if (owner != MyId && nb.Owner == MyId) nb.LostAt = Unity.RealTime;
                nb.Owner = owner;
                if (owner != MyId && Unity.Alive(box))
                {
                    SetKinematic(box, true);
                    ApplyBoxFlags(nb, box, flags);
                    if (*(int*)(box + _boxAmountOff) != amount)
                        Il2Cpp.Invoke(_boxSetCarrots, box, (nint)(&amount), fields.Length > 0 ? Il2Cpp.NewIntArray(fields) : 0);
                }
                return true;
            }
            case Ev.BoxTable:
            {
                int n = r.ReadUInt16();
                var boxes = WorldBoxes();
                foreach (var nb in NetBoxes.Values.ToList()) Unregister(Il2Cpp.Target(nb.Handle));
                // Match by place and by what is in them: drones throw theirs on a heap, and some still roll. Else by order, which needn't be
                // the same in the save.
                var free = new List<nint>(boxes);
                var unmatched = new List<(int id, byte owner, Vec3 pos, int amount)>();
                for (int i = 0; i < n; i++) unmatched.Add((r.ReadInt32(), r.ReadByte(), r.ReadVec(), r.ReadInt32()));
                var pairs = from e in unmatched
                            from b in boxes
                            let same = *(int*)(b + _boxAmountOff) == e.amount
                            let far = Pos(b).DistanceTo(e.pos)
                            where far < (same ? 4f : 1.5f)
                            orderby same descending, far
                            select (e, b);
                foreach (var (e, b) in pairs.ToList())
                {
                    if (!free.Contains(b) || !unmatched.Remove(e)) continue;
                    free.Remove(b);
                    Register(b, e.id, e.owner);
                }
                foreach (var e in unmatched)
                {
                    if (free.Count == 0) break;
                    Log.Warn($"box table: no box at {e.pos.X:0.0},{e.pos.Y:0.0},{e.pos.Z:0.0} for box {e.id:X}; using the next one");
                    Register(free[0], e.id, e.owner);
                    free.RemoveAt(0);
                }
                if (boxes.Count < n) Log.Warn($"box table: host has {n} boxes, we loaded {boxes.Count}");
                // In the save, but no box at the host's: what its drones (Drones.cs) had collected by then. They put it down later, and tell.
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                foreach (var b in free) Il2Cpp.Invoke(_despawnBox, world, b);
                if (free.Count > 0) Log.Info($"box table: what is in {free.Count} box(es) still flies with the host's drones");
                DroneBoxesLeftOut += free.Count;
                return true;
            }
        }
        return false;
    }

    /// <summary>Two players who grab a box at the same moment each hear of the other after their own grab. If one has let go
    /// of it by then, each takes the other for the owner, and the box hangs in the air for everyone. A real owner sends
    /// where it is at least once a second at first: from one who doesn't, whoever had it before takes it back. The lower
    /// player id does so earlier, or the two would only swap it again.</summary>
    private static void TakeBackBoxes()
    {
        float now = Unity.RealTime;
        foreach (var nb in NetBoxes.Values)
        {
            if (nb.Owner == MyId || now - nb.LostAt > 5f) continue;
            if (now - Math.Max(nb.LostAt, nb.TargetAt) < (MyId < nb.Owner ? 2.5f : 3.5f)) continue;
            var box = Il2Cpp.Target(nb.Handle);
            if (!Unity.Alive(box)) continue;
            Log.Info($"box {nb.Id:X}: player {nb.Owner} took it but doesn't have it, taking it back");
            ApplyBoxFlags(nb, box, 0);
            TakeOver(nb, box);
        }
    }

    /// <summary>Someone else's box is ours from now on, and falls to the ground here.</summary>
    private static void TakeOver(NetBox nb, nint box)
    {
        nb.Owner = MyId;
        nb.HasTarget = false;
        SetKinematic(box, false);
        ClaimBox(nb, box);
    }

    // ---------------------------------------------------------------- pose stream

    private static float _nextBoxStream;

    /// <summary>Once per frame in gameplay: stream the boxes we own, move the ones others own.</summary>
    public static void BoxTick(float dt)
    {
        if (_net == null) return;
        float now = Unity.RealTime;
        int frame = Unity.FrameCount;
        // Host labels boxes it didn't spawn itself (loaded from its save).
        if (_net.IsHost && frame % 30 == 0 && !WorldBusy())
            foreach (var b in WorldBoxes())
                if (!BoxByPtr.ContainsKey(b)) Register(b, (MyId << 24) | (++_boxCounter & 0xFFFFFF), MyId);

        List<BoxPose>? outgoing = null;
        bool sendNow = now >= _nextBoxStream;
        if (sendNow) _nextBoxStream = now + 0.1f;
        foreach (var nb in NetBoxes.Values) // removing the current one while walking is allowed
        {
            var box = Il2Cpp.Target(nb.Handle);
            if (!Unity.Alive(box)) { BoxByPtr.Remove(box); NetBoxes.Remove(nb.Id); Il2Cpp.Free(nb.Handle); continue; }
            bool mine = nb.Owner == MyId;
            if (mine ? !sendNow : !nb.HasTarget) continue;
            var t = Unity.ComponentTransform(box);
            if (mine)
            {
                var p = Unity.GetPosition(t); var q = Unity.GetRotation(t);
                byte flags = BoxFlags(box);
                if (Moved(p, q, nb.SentPos, nb.SentRot) || flags != nb.SentFlags) nb.MovedAt = now;
                // One that lies still is sent again in case a packet got lost: every second at first, later every 5. A newcomer
                // has the boxes where they were when the world was saved.
                else if (now - nb.SentAt < (now - nb.MovedAt < 5f || now < _newcomerUntil ? 1f : 5f)) continue;
                nb.SentPos = p; nb.SentRot = q; nb.SentAt = now; nb.SentFlags = flags;
                BoxPosesSent++;
                (outgoing ??= new()).Add(new(nb.Id, p, q, flags));
            }
            else
            {
                var cur = Unity.GetPosition(t);
                float k = Math.Min(1f, dt * 15f);
                var p = cur.DistanceTo(nb.Target) > 5f ? nb.Target : Vec3.Lerp(cur, nb.Target, k);
                Unity.SetPosition(t, p);
                Unity.SetRotation(t, Nlerp(Unity.GetRotation(t), nb.TargetRot, k));
                if (frame % 15 == 0) SetKinematic(box, true);
            }
        }
        if (outgoing == null) return;
        foreach (var packet in Poses.Packets((byte)StreamKind.Boxes, outgoing, 40, static (b, w) => b.Write(w))) _net.SendStream(packet);
    }

    private static void OnBoxStream(byte origin, BinaryReader r)
    {
        int n = r.ReadUInt16();
        for (int i = 0; i < n; i++)
        {
            var (id, p, q, flags) = BoxPose.Read(r);
            if (!NetBoxes.TryGetValue(id, out var nb) || nb.Owner != origin) continue; // stale owner or unknown
            ApplyBoxFlags(nb, Il2Cpp.Target(nb.Handle), flags);
            nb.Target = p; nb.TargetRot = q; nb.HasTarget = true; nb.TargetAt = Unity.RealTime;
            BoxPosesApplied++;
        }
    }

    private static bool Moved(Vec3 p, Quat q, Vec3 sentPos, Quat sentRot) => p.DistanceTo(sentPos) > 0.01f || MathF.Abs(Dot(q, sentRot)) < 0.9999f;

    private static float Dot(Quat a, Quat b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;

    private static Quat Nlerp(Quat a, Quat b, float t)
    {
        if (Dot(a, b) < 0) b = new Quat(-b.X, -b.Y, -b.Z, -b.W);
        var q = new Quat(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, a.W + (b.W - a.W) * t);
        float len = MathF.Sqrt(Dot(q, q));
        return len < 1e-6f ? b : new Quat(q.X / len, q.Y / len, q.Z / len, q.W / len);
    }

    // ---------------------------------------------------------------- report + test commands

    private static void WriteBoxes(Utf8JsonWriter w)
    {
        w.WriteStartArray("net_boxes");
        foreach (var nb in NetBoxes.Values.OrderBy(b => b.Id))
        {
            var box = Il2Cpp.Target(nb.Handle);
            if (!Unity.Alive(box)) continue;
            w.WriteStartObject();
            w.WriteNumber("id", nb.Id);
            w.WriteNumber("owner", nb.Owner);
            w.WriteNumber("amount", *(int*)(box + _boxAmountOff));
            w.WriteBoolean("carried", *(byte*)(box + _boxCarriedOff) != 0);
            w.WriteBoolean("hidden", nb.Hidden || BoxFlags(box) == BoxInRobot);
            w.WriteVec("pos", Pos(box));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("boxes_hidden", WorldBoxes().Count(b => !Flag(_goActiveSelf, Unity.ComponentGameObject(b))));
        w.WriteNumber("boxes_spawned_remotely", BoxesSpawnedRemotely);
        w.WriteNumber("box_poses_applied", BoxPosesApplied);
        w.WriteNumber("box_poses_sent", BoxPosesSent);
        w.WriteNumber("box_sales_blocked", BoxSalesBlocked);
    }

    private static bool? HandleBoxCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "spawn_box":
            {
                // {"cmd":"spawn_box","pos":[x,y,z],"amount":10}: through the game's own spawn (as a full inventory does).
                // "fields":{"35":4} instead of the amount: carrots of these fields.
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                var p = req.GetProperty("pos").ReadVec();
                var q = new Quat(0, 0, 0, 1);
                int amount = req.TryGetProperty("amount", out var a) ? a.GetInt32() : 10;
                nint fields = 0;
                if (req.TryGetProperty("fields", out var of))
                {
                    var counts = Il2Cpp.IntArray(Il2Cpp.Invoke(_cargoByField, world))!; // one for every field
                    Array.Clear(counts);
                    foreach (var f in of.EnumerateObject()) counts[int.Parse(f.Name)] = f.Value.GetInt32();
                    (amount, fields) = (counts.Sum(), Il2Cpp.NewIntArray(counts));
                }
                var box = Il2Cpp.Invoke(Il2Cpp.Method(_worldServiceClass, "SpawnCarrotBox", 4), world, (nint)(&p), (nint)(&q), (nint)(&amount), fields);
                w.WriteNumber("id", box != 0 && BoxByPtr.TryGetValue(box, out var nb) ? nb.Id : -1);
                return true;
            }
            case "box":
            {
                // {"cmd":"box","id":N,"action":"carry|drop|robot|despawn|sell"}; "animate":false: carried at once
                int id = req.GetProperty("id").GetInt32();
                if (!NetBoxes.TryGetValue(id, out var nb)) { w.WriteString("error", $"no box {id}"); return false; }
                var box = Il2Cpp.Target(nb.Handle);
                var inv = Inventory();
                switch (req.GetProperty("action").GetString())
                {
                    case "carry":
                    {
                        byte animate = req.TryGetProperty("animate", out var an) && !an.GetBoolean() ? (byte)0 : (byte)1;
                        var ok = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(Il2Cpp.Method(_inventoryClass, "TryCarryBox", 2), inv, box, (nint)(&animate)));
                        w.WriteBoolean("carried", ok != 0);
                        break;
                    }
                    case "drop":
                    {
                        var ok = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(Il2Cpp.Method(_inventoryClass, "TryDropCarriedBox", 0), inv));
                        w.WriteBoolean("dropped", ok != 0);
                        break;
                    }
                    case "robot": // the steps of a hauler robot's pickup
                    {
                        var bot = FindAll(_robotClass).FirstOrDefault(x => *(byte*)(x + _robotPurchasedOff) != 0);
                        if (bot == 0) { w.WriteString("error", "no robot bought"); return false; }
                        byte ok = 1;
                        foreach (var step in new[] { "TrySetRobotTarget", "TryBeginRobotPickup", "TryPickupByRobot" })
                            if (ok != 0) ok = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(Il2Cpp.Method(_boxClass, step, 1), box, bot));
                        w.WriteBoolean("taken", ok != 0);
                        break;
                    }
                    case "despawn":
                        Il2Cpp.Invoke(_despawnBox, Il2Cpp.Invoke(_gameGetWorld, 0), box);
                        break;
                    case "sell":
                    {
                        var sp = FindAll(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "SellPoint"))
                            .OrderBy(s => Pos(s).DistanceTo(Pos(box))).FirstOrDefault();
                        if (sp == 0) { w.WriteString("error", "no sell point"); return false; }
                        var ok = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "SellPoint"), "TrySellBox", 1), sp, box));
                        w.WriteBoolean("sold", ok != 0);
                        break;
                    }
                    default:
                        w.WriteString("error", "action: carry|drop|robot|despawn|sell");
                        return false;
                }
                return true;
            }
        }
        return null;
    }
}
