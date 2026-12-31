using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The boss's carrots for everyone (the host's boss_carrots). Carrots knocked out of the boss have no id in the game, so
/// games can't talk about them, and each hit's fall in the game of whoever hit it (EvBossLoot). With the option on they fall
/// in the host's game, whoever hits. The host gives each an id of its own, far below zero: to the game any id below zero
/// is none, but the carrot keeps it, in the air and on the ground. The others get the same carrots, flying the same
/// way, and hear where each one came to rest.
/// Every game looks whether the carrots with such an id are still in its world. One that isn't was picked up there, by the
/// player, a robot, a sell point: the game tells the host, and the host decides. Whoever was first keeps it, and it goes in
/// all the other games; whoever was too late gives one back.
/// Such ids aren't in the save. So the host's loose carrots get new ones when its world is loaded, and who joins leaves
/// out those in the world they got and is told about them instead.
/// Players on versions that don't know this never ask for them: they get their own as before, and see no others.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvLootShare = (Ev)87, EvLootAsk = (Ev)88, EvLootTaken = (Ev)89, EvLootMoved = (Ev)93;
    /// <summary>The id of loose carrots that stay each player's own: who was here before the option was on may have copies.</summary>
    private const int OwnLoot = Guard.FirstLoot + 1;
    private const float LootEvery = 0.2f, LootSamePlace = 0.05f;

    private sealed class LootCarrot
    {
        public required string Manager;
        public int Field;
        /// <summary>It flies here, or did and nobody was told yet where it lies.</summary>
        public bool Moving;
        /// <summary>Client: the host says where it comes to rest (Target, once it did).</summary>
        public bool Awaited;
        public Pose? Target;
    }

    private static readonly Dictionary<int, LootCarrot> Loot = new();
    /// <summary>Host: the managers whose lying carrots have been looked at since the option came on.</summary>
    private static readonly HashSet<nint> LootNumbered = new();
    /// <summary>Host: some of those stayed its own, as another player may have had copies.</summary>
    private static bool _ownLoot;
    /// <summary>The fields of carrots this player picked up too late, to be given back.</summary>
    private static int[] _lootOwed = [];
    private static int _nextLoot = Guard.FirstLoot; // counts down; a former host may have used some of them in this world
    private static bool _lootAsked;
    private static float _nextLootLook;
    public static long LootReturned;

    /// <summary>Client: the host shares them (Tweaks.cs).</summary>
    public static bool HostSharesLoot;
    /// <summary>Host: there are shared ones, or will be.</summary>
    public static bool SharesLoot => Tweaks.BossCarrots || Loot.Count > 0;

    private static nint _removeDynamic;
    private static int _cmbReadyOff, _chunkLooseOff, _dynPosOff, _dynVelocityOff, _dynSpinOff, _dynRotOff, _dynScaleOff, _dynFieldOff,
        _wsaveManagersOff, _msaveDroppedOff, _msavePendingOff;

    private static void InitLoot()
    {
        _removeDynamic = Il2Cpp.Method(_cmbClass, "RemoveDynamicCarrot", 1);
        _cmbReadyOff = Il2Cpp.FieldOffset(_cmbClass, "_isReady");
        _chunkLooseOff = Il2Cpp.FieldOffset(_chunkClass, "<LooseCount>k__BackingField");
        _dynPosOff = Il2Cpp.FieldOffset(_dynCarrotClass, "_position");
        _dynVelocityOff = Il2Cpp.FieldOffset(_dynCarrotClass, "Velocity");
        _dynSpinOff = Il2Cpp.FieldOffset(_dynCarrotClass, "AngularVelocity");
        _dynRotOff = Il2Cpp.FieldOffset(_dynCarrotClass, "Rotation");
        _dynScaleOff = Il2Cpp.FieldOffset(_dynCarrotClass, "Scale");
        _dynFieldOff = Il2Cpp.FieldOffset(_dynCarrotClass, "FieldId");
        _wsaveManagersOff = Il2Cpp.FieldOffset(_worldSaveClass, "CarrotManagers");
        var save = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "CarrotManagerSave");
        _msaveDroppedOff = Il2Cpp.FieldOffset(save, "DroppedCarrots");
        _msavePendingOff = Il2Cpp.FieldOffset(save, "PendingDrops");
    }

    /// <summary>Another world: its carrots have none of these ids.</summary>
    private static void ForgetLoot()
    {
        Loot.Clear();
        LootNumbered.Clear();
        _lootOwed = [];
        _ownLoot = _lootAsked = false;
    }

    /// <summary>A session starts or ends. The carrots keep their ids: they are still in this world, which this player may host next.</summary>
    private static void ForgetLootSession()
    {
        foreach (var l in Loot.Values) (l.Awaited, l.Target) = (false, null); // nobody says any more where they come to rest
        FlungElsewhere.RemoveWhere(f => f.pid <= Guard.FirstLoot);
        LootNumbered.Clear();
        _lootOwed = [];
        _ownLoot = _lootAsked = HostSharesLoot = false;
    }

    /// <summary>Host: the players who get them.</summary>
    private static List<byte> LootSharers() => _net!.Peers.Values.Where(p => p.SharesLoot).Select(p => p.Id).ToList();

    /// <summary>Client, before the host's world is built: without the loose carrots that have no id. The host tells about them.</summary>
    private static void LeaveOutLoot(nint worldSave)
    {
        if (worldSave == 0 || !HostSharesLoot || !_loadsHosts || _net is not { IsHost: false }) return;
        var managers = *(nint*)(worldSave + _wsaveManagersOff);
        var entries = managers == 0 ? 0 : *(nint*)(managers + 0x18); // Dictionary: entries 0x18, count 0x20
        if (entries == 0) return;
        int left = 0;
        for (int i = 0; i < *(int*)(managers + 0x20); i++)
        {
            var e = entries + 0x20 + i * 24; // Entry: hashCode 0, next 4, key 8, value 16
            var save = *(int*)(e + 4) < -1 ? 0 : *(nint*)(e + 16);
            if (save == 0) continue;
            foreach (int off in new[] { _msaveDroppedOff, _msavePendingOff })
                if (*(nint*)(save + off) is not 0 and var list) { left += *(int*)(list + 0x18); *(int*)(list + 0x18) = 0; }
        }
        Log.Info($"loot: left out {left} loose carrots of the host's world: it shares them");
    }

    // ---------------------------------------------------------------- finding them

    /// <summary>A carrot of the game's list of moving ones that is still in the world.</summary>
    private static IEnumerable<nint> MovingCarrots(nint manager) =>
        Il2Cpp.ListItems(*(nint*)(manager + _cmbInteractableOff)).Where(c => c != 0 && *(byte*)(c + _dynCollectedOff) == 0);

    private static IEnumerable<nint> LooseChunks(nint manager) =>
        Il2Cpp.ListItems(*(nint*)(manager + _cmbChunkListOff)).Where(c => *(int*)(c + _chunkLooseOff) > 0);

    /// <summary>Where this game's shared carrots are, and the managers that can be asked now.</summary>
    private static (HashSet<string> ready, Dictionary<int, nint> flying, Dictionary<int, (nint chunk, int index)> lying) FindLoot()
    {
        var ready = new HashSet<string>();
        var flying = new Dictionary<int, nint>();
        var lying = new Dictionary<int, (nint, int)>();
        foreach (var (m, name) in ManagerEntries())
        {
            if (*(byte*)(m + _cmbReadyOff) == 0) continue;
            ready.Add(name);
            foreach (var c in MovingCarrots(m))
                if (*(int*)(c + _dynPidOff) is <= Guard.FirstLoot and var pid) flying[pid] = c;
            foreach (var chunk in LooseChunks(m))
            {
                var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
                for (int i = 0; i < len; i++)
                    if (((int*)ptr)[i] is <= Guard.FirstLoot and var pid) lying[pid] = (chunk, i);
            }
        }
        return (ready, flying, lying);
    }

    /// <summary>Host: gives the loose carrots without an id one, and tells the others about those. What already lies there when the option
    /// comes on stays the host's own while someone is here who may have a copy of it.</summary>
    private static void NumberLoot()
    {
        bool copies = _net!.Peers.Values.Any(p => p.HasWorld);
        if (_ownLoot && !copies) { LootNumbered.Clear(); _ownLoot = false; }
        var added = new List<int>();
        foreach (var (m, name) in ManagerEntries())
        {
            if (*(byte*)(m + _cmbReadyOff) == 0) continue;
            bool all = LootNumbered.Add(m), own = all && copies;
            _ownLoot |= own;

            void Number(int* pid, int field, bool moving)
            {
                if (*pid >= 0 || !(*pid == -1 || all) || Loot.ContainsKey(*pid)) return;
                while (Loot.ContainsKey(_nextLoot)) _nextLoot--;
                if (*pid > Guard.FirstLoot) *pid = own ? OwnLoot : _nextLoot--;
                if (*pid > Guard.FirstLoot) return;
                Loot[*pid] = new LootCarrot { Manager = name, Field = field, Moving = moving };
                added.Add(*pid);
            }

            foreach (var c in MovingCarrots(m)) Number((int*)(c + _dynPidOff), *(int*)(c + _dynFieldOff), true);
            if (!all) continue;
            foreach (var chunk in LooseChunks(m))
            {
                var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
                for (int i = 0; i < len; i++) Number((int*)ptr + i, PoseAt(chunk, i).Field, false);
            }
        }
        if (added.Count > 0) ShareLoot(added, LootSharers());
    }

    // ---------------------------------------------------------------- telling

    /// <summary>One message for so many of them at a time, to these players (a client: to the host).</summary>
    private static void TellLoot<T>(Ev kind, IEnumerable<T> items, int atOnce, IEnumerable<byte> to, Action<BinaryWriter, T> write, Action<BinaryWriter>? first = null)
    {
        foreach (var part in items.Chunk(atOnce))
        {
            var packet = Packet(kind, w =>
            {
                first?.Invoke(w);
                w.Write((ushort)part.Length);
                foreach (var item in part) write(w, item);
            });
            if (_net!.IsHost) foreach (var id in to) _net.SendEventTo(id, packet);
            else _net.SendEvent(packet);
        }
    }

    private static void ShareLoot(IEnumerable<int> pids, IReadOnlyCollection<byte> to)
    {
        if (to.Count == 0) return;
        var (_, flying, lying) = FindLoot();
        foreach (var group in pids.Where(p => flying.ContainsKey(p) || lying.ContainsKey(p)).GroupBy(p => Loot[p].Manager))
            TellLoot(EvLootShare, group, 14, to, (w, pid) =>
            {
                w.Write(pid);
                bool flies = flying.TryGetValue(pid, out var c);
                WritePose(w, flies
                    ? new Pose { Pos = *(Vec3*)(c + _dynPosOff), Rot = *(Quat*)(c + _dynRotOff), Scale = *(float*)(c + _dynScaleOff), Field = *(int*)(c + _dynFieldOff) }
                    : PoseAt(lying[pid].chunk, lying[pid].index));
                w.Write(flies);
                if (!flies) return;
                WriteVec(w, *(Vec3*)(c + _dynVelocityOff));
                WriteVec(w, *(Vec3*)(c + _dynSpinOff));
            }, w => w.Write(group.Key));
    }

    /// <summary>late: to those who picked them up after someone else.</summary>
    private static void TellTaken(List<(int pid, int field)> taken, bool late, IEnumerable<byte> to) =>
        TellLoot(EvLootTaken, taken, 100, to, (w, t) => { w.Write(t.pid); w.Write(t.field); }, w => w.Write(late));

    private static void TellMoved(List<(int pid, Pose pose)> moved) =>
        TellLoot(EvLootMoved, moved, 24, LootSharers(), (w, t) => { w.Write(t.pid); WritePose(w, t.pose); });

    // ---------------------------------------------------------------- watching

    /// <summary>Once per frame in gameplay, not while a world loads.</summary>
    private static void LootTick()
    {
        if (_net is not { } net) return;
        if (net.IsHost)
        {
            if (Tweaks.BossCarrots) NumberLoot(); else LootNumbered.Clear();
        }
        else if (HostSharesLoot && !_lootAsked && net.Connected && InHostsWorld && _join == JoinState.Idle && !_resync)
        {
            _lootAsked = true;
            net.SendEvent([(byte)EvLootAsk]);
        }
        if (Unity.RealTime < _nextLootLook) return;
        _nextLootLook = Unity.RealTime + LootEvery;
        LootLook();
        if (_lootOwed.Length == 0 || Inventory() == 0) return;
        int owed = _lootOwed.Length;
        _lootOwed = UndoCarrots(_lootOwed);
        LootReturned += owed - _lootOwed.Length;
    }

    /// <summary>What became of the shared carrots in this game since the last look: picked up, or lying somewhere else.</summary>
    private static void LootLook()
    {
        if (Loot.Count == 0) return;
        var (ready, flying, lying) = FindLoot();
        var taken = new List<(int, int)>();
        var moved = new List<(int, Pose)>();
        var place = new List<(int, Pose)>();
        foreach (var (pid, l) in Loot)
        {
            if (flying.ContainsKey(pid)) l.Moving = true;
            else if (lying.TryGetValue(pid, out var at))
            {
                if (!l.Moving || (l.Awaited && l.Target == null)) continue;
                if (l.Target is { } target)
                {
                    place.Add((pid, target));
                    FlungElsewhere.Remove((ManagerByName(l.Manager), pid)); // whoever knocks it away from now on sells it
                }
                else moved.Add((pid, PoseAt(at.chunk, at.index)));
                l.Moving = l.Awaited = false;
                l.Target = null;
            }
            else if (ready.Contains(l.Manager)) taken.Add((pid, l.Field));
        }
        foreach (var (pid, _) in taken) Loot.Remove(pid);
        PlaceLoot(place);
        TellTaken(taken, false, LootSharers());
        TellMoved(moved);
    }

    /// <summary>The game launches this one (HarvestCarrot, RemoveCarrotAt): it can be down again before the next look.</summary>
    private static void LootStirred(int pid)
    {
        if (pid <= Guard.FirstLoot && Loot.TryGetValue(pid, out var l)) l.Moving = true;
    }

    private static void PlaceLoot(List<(int pid, Pose pose)> place)
    {
        if (place.Count == 0) return;
        var lying = FindLoot().lying;
        place.RemoveAll(p => !lying.TryGetValue(p.pid, out var at) || PoseAt(at.chunk, at.index).Pos.DistanceTo(p.pose.Pos) < LootSamePlace);
        RemoveLoot(place.Select(p => p.pid).ToHashSet());
        foreach (var (pid, pose) in place)
            if (ManagerByName(Loot[pid].Manager) is not 0 and var m) RestoreLying(m, pid, pose);
    }

    private static void RemoveLoot(HashSet<int> pids)
    {
        if (pids.Count == 0) return;
        foreach (var m in Managers())
        {
            foreach (var c in MovingCarrots(m).ToList())
                if (pids.Contains(*(int*)(c + _dynPidOff))) Il2Cpp.Invoke(_removeDynamic, m, c);
            foreach (var chunk in LooseChunks(m))
                for (int i = NativeIntList(chunk, _chunkPersistentIdOff).len - 1; i >= 0; i--)
                {
                    if (!pids.Contains(ChunkPid(chunk, i))) continue;
                    int index = i; // the last one moves here
                    Il2Cpp.Invoke(_removeAt, chunk, (nint)(&index));
                    *(byte*)(chunk + _chunkRenderDirtyOff) = 1;
                    *(byte*)(chunk + _chunkSaveDirtyOff) = 1;
                }
        }
    }

    // ---------------------------------------------------------------- hearing

    private static void AddLoot(string name, int pid, Pose pose, bool flies, Vec3 velocity, Vec3 spin)
    {
        var m = ManagerByName(name);
        if (m == 0 || !Loot.TryAdd(pid, new LootCarrot { Manager = name, Field = pose.Field, Moving = flies, Awaited = flies })) return;
        RestoreLying(m, pid, pose, flies);
        if (!flies) return;
        FlungElsewhere.Add((m, pid)); // it can hit a sell point in both games: the host's sells it
        foreach (var c in MovingCarrots(m))
        {
            if (*(int*)(c + _dynPidOff) != pid) continue;
            *(Vec3*)(c + _dynVelocityOff) = velocity;
            *(Vec3*)(c + _dynSpinOff) = spin;
        }
    }

    private static bool ApplyLootEvent(byte origin, Ev kind, BinaryReader r)
    {
        if (kind is not (EvLootShare or EvLootAsk or EvLootTaken or EvLootMoved)) return false;
        if (!Mod.InGameplay || WorldBusy()) return true; // on its way out of this world
        LootLook(); // whatever was picked up here until now was before this
        if (kind == EvLootAsk)
        {
            if (_net!.Peers.TryGetValue(origin, out var peer)) peer.SharesLoot = true;
            ShareLoot(Loot.Keys, [origin]);
            return true;
        }
        if (kind == EvLootShare)
        {
            var name = r.ReadString();
            for (int n = r.ReadUInt16(); n > 0; n--)
            {
                int pid = r.ReadInt32();
                var pose = ReadPose(r);
                bool flies = r.ReadBoolean();
                AddLoot(name, pid, pose, flies, flies ? ReadVec(r) : default, flies ? ReadVec(r) : default);
            }
            return true;
        }
        if (kind == EvLootTaken)
        {
            bool late = r.ReadBoolean();
            List<(int pid, int field)> taken = [], tooLate = [];
            for (int n = r.ReadUInt16(); n > 0; n--)
            {
                (int pid, int field) t = (r.ReadInt32(), r.ReadInt32());
                (!late && Loot.Remove(t.pid) ? taken : tooLate).Add(t);
            }
            RemoveLoot(taken.Select(t => t.pid).ToHashSet());
            if (_net!.IsHost)
            {
                TellTaken(taken, false, LootSharers().Where(id => id != origin));
                TellTaken(tooLate, true, [origin]);
            }
            else if (late) _lootOwed = [.. _lootOwed, .. tooLate.Select(t => t.field)];
            // Not late, but gone here as well: the host has heard of that and answers.
            return true;
        }
        var place = new List<(int, Pose)>();
        for (int n = r.ReadUInt16(); n > 0; n--)
        {
            int pid = r.ReadInt32();
            var pose = ReadPose(r);
            if (!Loot.TryGetValue(pid, out var l)) continue;
            if (l.Awaited) l.Target = pose;
            else if (!l.Moving) place.Add((pid, pose)); // else someone knocked it away here: this game says where it ends up
        }
        PlaceLoot(place);
        if (_net!.IsHost) TellMoved(place); // to who sent it as well: of two who moved the same one, all end up with the later place
        return true;
    }

    // ---------------------------------------------------------------- tests

    /// <summary>{"cmd":"loot"}: the shared carrots of this game, and how many loose ones it has without a shared id.
    /// {"cmd":"loot_take","pids":[..]}: the player picks these up where they lie, with a tool that picks up. With "knock":true
    /// the player only knocks them away.</summary>
    private static bool? HandleLootCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        if (cmd is not ("loot" or "loot_take")) return null;
        if (cmd == "loot_take")
        {
            int taken = 0, canPickup = Il2Cpp.FieldOffset(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "ToolStats"), "CanPickup"),
                stats = Il2Cpp.FieldOffset(_toolClass, "_stats");
            byte force = req.TryGetProperty("knock", out var k) && k.GetBoolean() ? (byte)1 : (byte)0;
            var tool = force != 0 ? DropTool() : FindAll(_toolClass).FirstOrDefault(t => *(nint*)(t + stats) is not 0 and var s && *(byte*)(s + canPickup) != 0);
            if (tool == 0) { w.WriteString("error", "no tool that picks up"); return false; }
            foreach (int pid in req.GetProperty("pids").EnumerateArray().Select(p => p.GetInt32()))
            {
                if (!Loot.TryGetValue(pid, out var l) || !FindLoot().lying.TryGetValue(pid, out var at)) continue;
                Il2Cpp.Invoke(_removeCarrotAt, ManagerByName(l.Manager), at.chunk, (nint)(&at.index), (nint)(&force), tool, 0);
                taken++;
            }
            w.WriteNumber("taken", taken);
        }
        var (_, flying, lying) = FindLoot();
        w.WriteStartArray("shared");
        foreach (var pid in flying.Keys.Concat(lying.Keys).Order())
        {
            w.WriteStartObject();
            w.WriteNumber("pid", pid);
            w.WriteBoolean("flies", flying.TryGetValue(pid, out var c));
            var pose = c != 0 ? new Pose { Pos = *(Vec3*)(c + _dynPosOff), Field = *(int*)(c + _dynFieldOff) } : PoseAt(lying[pid].chunk, lying[pid].index);
            w.WriteVec("pos", pose.Pos);
            w.WriteNumber("field", pose.Field);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        int own = 0, ownFlying = 0;
        foreach (var m in Managers())
        {
            ownFlying += MovingCarrots(m).Count(c => *(int*)(c + _dynPidOff) is < 0 and > Guard.FirstLoot);
            foreach (var chunk in LooseChunks(m))
            {
                var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
                for (int i = 0; i < len; i++) if (((int*)ptr)[i] is < 0 and > Guard.FirstLoot) own++;
            }
        }
        w.WriteNumber("own", own);
        w.WriteNumber("own_flying", ownFlying);
        w.WriteNumber("known", Loot.Count);
        w.WriteNumber("sharers", _net == null ? 0 : LootSharers().Count);
        w.WriteBoolean("host_shares", HostSharesLoot);
        w.WriteNumber("returned", LootReturned);
        w.WriteNumber("owed", _lootOwed.Length);
        return true;
    }
}
