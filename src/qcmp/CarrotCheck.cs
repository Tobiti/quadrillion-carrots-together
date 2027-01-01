namespace Qcmp;

/// <summary>
/// Keeps the loose carrots the same in every game.
/// 1. Following: a carrot this game knocked out, hit, raked or collected is followed until it is clear what became of
///    it, and only then the others are told: gone (picked up, sold) or lying at this place. Saying "gone" for every
///    carrot that was hit left carrots only the player who hit them could see.
/// 2. Checking: every 10 s the host sends a hash of its carrots. A client whose carrots differ asks for the parts
///    that differ, and puts right what is still different at a second look. The host's world is the truth, except that
///    a carrot dug up anywhere is dug up everywhere.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvCarrotMoved = (Ev)81, EvCarrotAsk = (Ev)82, EvCarrotBlock = (Ev)83, EvCarrotWant = (Ev)84, EvCarrotRestore = (Ev)85;
    private const byte StreamCarrots = 6;

    private static nint _restoreLoose, _dugSaveClass;
    private static int _dynCollectedOff, _dynPosOff, _dynRotOff, _dynScaleOff, _dynFieldOff, _chunkRotationOff, _chunkScaleOff, _chunkFieldIdOff, _bitsetChunksOff, _bitsetCountOff, _bitsetWordsOff;
    private static int _dsPidOff, _dsFieldOff, _dsPosOff, _dsRotOff, _dsScaleOff, _dsInstancedOff;
    public static long CarrotsMovedSent, CarrotsMovedApplied, CheckGhosts, CheckMissing, CheckDug, CheckHostDug, CheckRestored;

    private static void InitCarrotCheck()
    {
        _dynCollectedOff = Il2Cpp.FieldOffset(_dynCarrotClass, "IsCollected");
        _dynPosOff = Il2Cpp.FieldOffset(_dynCarrotClass, "_position");
        _dynRotOff = Il2Cpp.FieldOffset(_dynCarrotClass, "Rotation");
        _dynScaleOff = Il2Cpp.FieldOffset(_dynCarrotClass, "Scale");
        _dynFieldOff = Il2Cpp.FieldOffset(_dynCarrotClass, "FieldId");
        _chunkRotationOff = Il2Cpp.FieldOffset(_chunkClass, "Rotation");
        _chunkScaleOff = Il2Cpp.FieldOffset(_chunkClass, "Scale");
        _chunkFieldIdOff = Il2Cpp.FieldOffset(_chunkClass, "FieldId");
        var bitset = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "CarrotBitSet");
        _bitsetChunksOff = Il2Cpp.FieldOffset(bitset, "_chunks");
        _bitsetCountOff = Il2Cpp.FieldOffset(bitset, "_count");
        _bitsetWordsOff = Il2Cpp.FieldOffset(Il2Cpp.Nested(bitset, "Chunk"), "Words");
        _dugSaveClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "DugUpCarrotSave");
        _dsPidOff = Il2Cpp.FieldOffset(_dugSaveClass, "PersistentId");
        _dsFieldOff = Il2Cpp.FieldOffset(_dugSaveClass, "FieldId");
        _dsPosOff = Il2Cpp.FieldOffset(_dugSaveClass, "Position");
        _dsRotOff = Il2Cpp.FieldOffset(_dugSaveClass, "Rotation");
        _dsScaleOff = Il2Cpp.FieldOffset(_dugSaveClass, "Scale");
        _dsInstancedOff = Il2Cpp.FieldOffset(_dugSaveClass, "IsInstanced");
        _restoreLoose = Il2Cpp.Method(_cmbClass, "RestoreLooseCarrot", 2);
    }

    // ---------------------------------------------------------------- following

    private enum Follow : byte
    {
        /// <summary>Dug up by something other than a tool or a blast (a robot): the others don't know yet.</summary>
        Dug,
        /// <summary>Was lying or got knocked out by a tool: tell the others where it ends up.</summary>
        Moved,
        /// <summary>Launched by a blast the others replay: only tell them if it's gone.</summary>
        Blast,
    }

    private struct Pose { public Vec3 Pos; public Quat Rot; public float Scale; public int Field; }

    private static readonly Dictionary<(string name, int pid), (Follow kind, int field, float until)> Followed = new();
    /// <summary>Carrots another player moved (restore: that the host has and we don't): where they go, once they have
    /// landed here. Placed together, with one walk over the carrots.</summary>
    private static readonly Dictionary<(string name, int pid), (Pose pose, bool restore, float until)> PendingMoves = new();
    /// <summary>Carrots that lie there for the one who dug them up, but couldn't be knocked out here: the message about where they
    /// came to rest lays them down.</summary>
    private static readonly HashSet<(string name, int pid)> NotLaunched = new();
    private static float _nextFollow;
    private const float FollowEvery = 0.1f, FollowSeconds = 120f;

    private static void FollowCarrot(string name, int pid, Follow kind, int field = -1)
    {
        if (pid < 0 || _net == null || (_net.IsHost && !_net.Peers.Values.Any(p => p.EndPoint != null))) return;
        // The others must hear of a dig first, and a carrot hit after a blast needs its place sent: keep the stronger.
        if (Followed.TryGetValue((name, pid), out var f) && f.kind < kind) return;
        Followed[(name, pid)] = (kind, field, Unity.RealTime + FollowSeconds);
    }

    /// <summary>The game's own list of the carrots that move, some of which are gone already (Moves).</summary>
    private static ReadOnlySpan<nint> MovingCarrots(nint manager) => Il2Cpp.ListSpan(*(nint*)(manager + _cmbInteractableOff));

    private static bool Moves(nint carrot) => carrot != 0 && *(byte*)(carrot + _dynCollectedOff) == 0;

    /// <summary>Ids of the carrots that aren't in a chunk but are in the world: flying, sliding, being raked or lifted.</summary>
    private static HashSet<int> LooseMoving(nint manager)
    {
        var res = new HashSet<int>();
        foreach (var c in MovingCarrots(manager))
            if (Moves(c) && *(int*)(c + _dynPidOff) is >= 0 and var pid) res.Add(pid);
        return res;
    }

    /// <summary>Blast carrots the game has dug up but not launched yet (it spreads them over some frames).</summary>
    private static int WaitingToLaunch(nint manager)
    {
        var pending = *(nint*)(manager + _cmbPendingExplOff);
        return pending == 0 ? 0 : Math.Max(0, *(int*)(pending + 0x18) - *(int*)(manager + _cmbNextPendingOff));
    }

    /// <summary>What is looked for is mostly close together, as the ids in a chunk are: this leaves out nearly all chunks, quickly.</summary>
    private static bool AnyBetween(nint ids, int len, int lo, int hi) => new ReadOnlySpan<int>((void*)ids, len).ContainsAnyInRange(lo, hi);

    /// <summary>Where the wanted carrots lie, in one walk over the chunks. The check looks everywhere: it is there for what went
    /// wrong, so it doesn't rely on the game's count.</summary>
    private static Dictionary<int, (nint chunk, int index)> FindInChunks(nint manager, HashSet<int> wanted, bool everywhere = false)
    {
        var res = new Dictionary<int, (nint, int)>();
        if (wanted.Count == 0) return res;
        var (lo, hi) = (wanted.Min(), wanted.Max());
        foreach (var chunk in LooseChunks(manager, everywhere))
        {
            if (res.Count == wanted.Count) break;
            var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
            if (!AnyBetween(ptr, len, lo, hi)) continue;
            for (int i = 0; i < len; i++)
                if (wanted.Contains(((int*)ptr)[i])) res[((int*)ptr)[i]] = (chunk, i);
        }
        return res;
    }

    /// <summary>Where a carrot is that moves (MovingCarrots); PoseAt: that lies in a chunk.</summary>
    private static Pose PoseOf(nint moving) => new()
    {
        Pos = *(Vec3*)(moving + _dynPosOff),
        Rot = *(Quat*)(moving + _dynRotOff),
        Scale = *(float*)(moving + _dynScaleOff),
        Field = *(int*)(moving + _dynFieldOff),
    };

    private static Pose PoseAt(nint chunk, int index)
    {
        var mat = (float*)(*(nint*)*(nint*)(chunk + _chunkMatricesOff)) + index * 16; // column-major: translation at 12..14
        return new Pose
        {
            Pos = new Vec3(mat[12], mat[13], mat[14]),
            Rot = ((Quat*)*(nint*)*(nint*)(chunk + _chunkRotationOff))[index],
            Scale = ((float*)*(nint*)*(nint*)(chunk + _chunkScaleOff))[index],
            Field = ((int*)*(nint*)*(nint*)(chunk + _chunkFieldIdOff))[index],
        };
    }

    private static void WritePose(BinaryWriter w, Pose p)
    {
        w.Write(p.Pos.X); w.Write(p.Pos.Y); w.Write(p.Pos.Z);
        w.Write(p.Rot.X); w.Write(p.Rot.Y); w.Write(p.Rot.Z); w.Write(p.Rot.W);
        w.Write(p.Scale); w.Write(p.Field);
    }

    private static Pose ReadPose(BinaryReader r) => new()
    {
        Pos = new Vec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
        Rot = new Quat(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
        Scale = r.ReadSingle(), Field = r.ReadInt32(),
    };

    private static void SendTaken(string name, int pid) => Send(EvCarrotTaken, w => { w.Write(name); w.Write(pid); });

    private static void SendDug(string name, int pid, int field, byte how) =>
        Send(Ev.CarrotDug, w => { w.Write(name); w.Write(pid); w.Write(field); w.Write(how); });

    private static void FollowTick(float now)
    {
        if (now < _nextFollow || (Followed.Count == 0 && PendingMoves.Count == 0)) return;
        _nextFollow = now + FollowEvery;
        if (_net == null) { Followed.Clear(); PendingMoves.Clear(); return; }
        foreach (var name in Followed.Keys.Concat(PendingMoves.Keys).Select(k => k.name).Distinct().ToList())
        {
            var m = ManagerByName(name);
            if (m == 0) continue;
            var moving = LooseMoving(m);
            bool launching = WaitingToLaunch(m) > 0;
            var look = new HashSet<int>();
            foreach (var k in Followed.Keys) if (k.name == name && !moving.Contains(k.pid)) look.Add(k.pid);
            // Those still planted here are left alone below.
            foreach (var k in PendingMoves.Keys) if (k.name == name && !moving.Contains(k.pid) && IsCollected(m, k.pid)) look.Add(k.pid);
            var found = look.Count > 0 ? FindInChunks(m, look) : new();
            foreach (var (key, f) in Followed.Where(p => p.Key.name == name).ToList())
            {
                int pid = key.pid;
                bool flies = moving.Contains(pid), lies = found.TryGetValue(pid, out var at);
                // Neither: gone, or a blast has just hit it and it isn't in the air yet.
                if (!flies && !lies && launching && now <= f.until) continue;
                if (f.kind == Follow.Dug)
                {
                    // A robot's dig can leave the carrot on the ground: then it has to lie there for the others too.
                    SendDug(name, pid, f.field, flies || lies ? DugDropped : DugPlain);
                    if (flies || lies) { CarrotsDroppedSent++; Followed[key] = (Follow.Moved, f.field, now + FollowSeconds); }
                    else Followed.Remove(key);
                    continue;
                }
                if (flies)
                {
                    if (now > f.until) Followed.Remove(key); // the check looks after it from here
                    continue;
                }
                Followed.Remove(key);
                if (lies)
                {
                    GoneForAll.Remove((m, pid));
                    if (f.kind != Follow.Moved) continue;
                    var pose = PoseAt(at.chunk, at.index);
                    Send(EvCarrotMoved, w => { w.Write(name); w.Write(pid); WritePose(w, pose); });
                    CarrotsMovedSent++;
                }
                else if (GoneForAll.Add((m, pid)))
                {
                    SendTaken(name, pid);
                    if (f.kind == Follow.Blast) BlastPickupsSent++; else HarvestsSent++;
                }
            }
            // Last: moving a carrot changes the places found above.
            var lift = new HashSet<int>();
            var place = new List<(int pid, Pose pose, bool restore)>();
            foreach (var (key, p) in PendingMoves.Where(p => p.Key.name == name).ToList())
            {
                if (moving.Contains(key.pid) || launching && !found.ContainsKey(key.pid))
                {
                    if (p.restore || now > p.until) PendingMoves.Remove(key);
                    continue;
                }
                PendingMoves.Remove(key);
                // Moved, but not lying here: picked up meanwhile. To put back, but lying here: nothing to do.
                if (found.ContainsKey(key.pid) == p.restore) continue;
                if (p.restore && (!IsCollected(m, key.pid) || PendingTaken.Any(t => t.pid == key.pid && t.manager == name))) continue;
                place.Add((key.pid, p.pose, p.restore));
                if (!p.restore) lift.Add(key.pid);
            }
            var lifted = lift.Count > 0 ? RemoveFromChunks(m, lift) : new();
            foreach (var (pid, pose, restore) in place)
            {
                if (!restore && !lifted.Contains(pid)) continue; // still planted here
                RestoreLying(m, pid, pose);
                if (restore) CheckRestored++; else CarrotsMovedApplied++;
                if (restore && CheckRestored == 1 && FindInChunks(m, [pid]).Count == 0 && !LooseMoving(m).Contains(pid))
                    Log.Warn($"carrot check: carrot {pid} was put back but isn't in the world");
            }
        }
    }

    /// <summary>Lays a dug-up carrot on the ground, as the game does for those in a save. flies: puts it in the air instead.</summary>
    private static void RestoreLying(nint manager, int pid, Pose pose, bool flies = false)
    {
        var save = Il2Cpp.New(_dugSaveClass);
        *(int*)(save + _dsPidOff) = pid;
        *(int*)(save + _dsFieldOff) = pose.Field;
        *(Vec3*)(save + _dsPosOff) = pose.Pos;
        *(Quat*)(save + _dsRotOff) = pose.Rot;
        *(float*)(save + _dsScaleOff) = pose.Scale;
        *(byte*)(save + _dsInstancedOff) = flies ? (byte)0 : (byte)1;
        Il2Cpp.Invoke(_restoreLoose, manager, save, (nint)(&pid));
        GoneForAll.Remove((manager, pid));
    }

    // ---------------------------------------------------------------- checking

    private static readonly Suspects _suspects = new();
    private static float _nextCheck;
    private static int _checkStart;
    /// <summary>How often in a row a manager's list of dug-up carrots couldn't be read. After a few times the check stops for
    /// it: then it's this version of the game, not the moment.</summary>
    private static readonly Dictionary<string, int> _bitsetMisses = new();
    private const int MaxBitsetMisses = 5;
    private static int _fixFrame, _fixedPlanted;
    private static readonly Dictionary<nint, (int frame, CarrotView? view)> Views = new(); // null: couldn't be read
    private const float CheckEvery = 10f;
    private const int MaxBlocksPerAnswer = 32, MaxWanted = 200, HashesPerAsk = 110;

    private static void ForgetCarrotCheck()
    {
        Followed.Clear();
        PendingMoves.Clear();
        NotLaunched.Clear();
        _suspects.Clear();
        Views.Clear();
        _bitsetMisses.Clear();
    }

    /// <summary>The game's CarrotBitSet, read straight from its Dictionary&lt;int, Chunk&gt; (a
    /// Chunk holds a ulong[64]) (asking it carrot by
    /// carrot takes far too long for a whole world). False if it doesn't add up to the set's own count.</summary>
    private static bool ReadBitSet(nint bits, CarrotView view)
    {
        if (bits == 0) return true;
        var dict = *(nint*)(bits + _bitsetChunksOff);
        if (dict == 0) return false;
        var entries = *(nint*)(dict + 0x18); // Dictionary: buckets 0x10, entries 0x18, count 0x20
        int n = *(int*)(dict + 0x20);
        if (entries == 0) return *(int*)(bits + _bitsetCountOff) == 0;
        if (n < 0 || n > *(long*)(entries + 0x18)) return false;
        long total = 0;
        for (int i = 0; i < n; i++)
        {
            var e = entries + 0x20 + i * 24; // Entry: hashCode 0, next 4, key 8, value 16
            if (*(int*)(e + 4) < -1) continue; // a free slot
            int key = *(int*)(e + 8);
            var chunk = *(nint*)(e + 16);
            var words = chunk == 0 ? 0 : *(nint*)(chunk + _bitsetWordsOff);
            if (words == 0 || key < 0 || *(long*)(words + 0x18) != 64) return false;
            for (int w = 0; w < 64; w++)
            {
                ulong v = ((ulong*)(words + 0x20))[w];
                total += System.Numerics.BitOperations.PopCount(v);
                view.AddDug(key * 64 + w, v);
            }
        }
        return total == *(int*)(bits + _bitsetCountOff);
    }

    private static CarrotView? ViewOf(nint manager, string name)
    {
        int misses = _bitsetMisses.GetValueOrDefault(name);
        if (misses >= MaxBitsetMisses) return null;
        int frame = Unity.FrameCount;
        if (Views.TryGetValue(manager, out var kept) && kept.frame == frame) return kept.view;
        var view = new CarrotView();
        if (!ReadBitSet(*(nint*)(manager + _cmbCollectedOff), view))
        {
            Views[manager] = (frame, null);
            _bitsetMisses[name] = ++misses;
            Log.Warn($"carrot check: can't read the list of dug-up carrots of '{name}' " +
                     (misses < MaxBitsetMisses ? $"({misses}. time in a row), trying again" : "in this game version; the check is off for it"));
            return null;
        }
        if (misses > 0) _bitsetMisses.Remove(name);
        foreach (var chunk in Il2Cpp.ListItems(*(nint*)(manager + _cmbChunkListOff)))
        {
            var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
            view.AddInChunk((int*)ptr, len);
        }
        foreach (var pid in LooseMoving(manager)) view.AddBusy(pid);
        foreach (var k in Followed.Keys) if (k.name == name) view.AddBusy(k.pid);
        foreach (var p in PendingTaken) if (p.manager == name) view.AddBusy(p.pid);
        Views[manager] = (frame, view);
        return view;
    }

    /// <summary>Host, every 10 s: a hash of each manager's carrots to everyone.</summary>
    private static void CheckTick(float now)
    {
        if (_net is not { IsHost: true } || now < _nextCheck || _loadingDepth > 0 || WorldBusy()) return;
        _nextCheck = now + CheckEvery;
        if (!_net.Peers.Values.Any(p => p.EndPoint != null)) return;
        var sums = new List<(string name, uint sum)>();
        foreach (var (m, name) in ManagerEntries())
            if (WaitingToLaunch(m) == 0 && ViewOf(m, name) is { } v) sums.Add((name, CarrotView.Total(v.Hashes())));
        if (sums.Count == 0) return;
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(StreamCarrots);
            w.Write((byte)Math.Min(sums.Count, 255));
            foreach (var (name, sum) in sums.Take(255)) { w.Write(name); w.Write(sum); }
        }
        _net.SendStream(ms.ToArray());
    }

    private static bool CanCheck() => _net is { IsHost: false, Connected: true } && _join == JoinState.Idle && !_resync
        && InHostsWorld && _loadingDepth == 0 && !WorldBusy();

    /// <summary>Client: the host's hashes. Where ours differ, send ours part by part and get the host's carrots back.</summary>
    private static void OnCarrotStream(byte origin, BinaryReader r)
    {
        if (origin != 0 || !CanCheck()) return;
        int n = r.ReadByte();
        for (int k = 0; k < n; k++)
        {
            var name = r.ReadString();
            uint sum = r.ReadUInt32();
            var m = ManagerByName(name);
            if (m == 0 || WaitingToLaunch(m) > 0 || ViewOf(m, name) is not { } view) continue;
            var hashes = view.Hashes();
            if (CarrotView.Total(hashes) == sum) continue;
            int from = 0;
            for (int i = 0; i == 0 || i < hashes.Count; i += HashesPerAsk)
            {
                var part = hashes.Skip(i).Take(HashesPerAsk).ToList();
                int to = i + HashesPerAsk >= hashes.Count ? int.MaxValue : part[^1].key;
                int start = from;
                _net!.SendEvent(Packet(EvCarrotAsk, w =>
                {
                    w.Write(name); w.Write(start); w.Write(to); w.Write((ushort)part.Count);
                    foreach (var (key, h) in part) { w.Write(key); w.Write(h); }
                }));
                if (to == int.MaxValue) break;
                from = to + 1;
            }
        }
    }

    /// <summary>The check's own messages, between one client and the host. True when it was one.</summary>
    private static bool OnCarrotCheck(byte origin, Ev kind, BinaryReader r)
    {
        if (kind is not (EvCarrotAsk or EvCarrotBlock or EvCarrotWant or EvCarrotRestore)) return false;
        bool fromClient = kind is EvCarrotAsk or EvCarrotWant;
        if (_net == null || _net.IsHost != fromClient || (!fromClient && origin != 0)) return true;
        if (fromClient ? _loadingDepth > 0 || WorldBusy() : !CanCheck()) return true;
        var name = r.ReadString();
        var m = ManagerByName(name);
        if (m == 0) return true;
        switch (kind)
        {
            case EvCarrotAsk: AnswerAsk(origin, m, name, r); break;
            case EvCarrotBlock: FixBlock(m, name, r.ReadInt32(), CarrotView.Read(r)); break;
            case EvCarrotWant:
            {
                var wanted = new HashSet<int>();
                for (int n = r.ReadUInt16(); n > 0; n--)
                    if (r.ReadInt32() is var id && IsCollected(m, id)) wanted.Add(id);
                foreach (var (pid, (chunk, index)) in FindInChunks(m, wanted, everywhere: true))
                {
                    GoneForAll.Remove((m, pid));
                    var pose = PoseAt(chunk, index);
                    _net.SendEventTo(origin, Packet(EvCarrotRestore, w => { w.Write(name); w.Write(pid); WritePose(w, pose); }));
                }
                break;
            }
            case EvCarrotRestore:
            {
                int pid = r.ReadInt32();
                var pose = ReadPose(r);
                PendingMoves.TryAdd((name, pid), (pose, true, Unity.RealTime + 20f));
                break;
            }
        }
        return true;
    }

    /// <summary>Host: the blocks in which a client's carrots differ from ours, a few at a time.</summary>
    private static void AnswerAsk(byte origin, nint m, string name, BinaryReader r)
    {
        int from = r.ReadInt32(), to = r.ReadInt32();
        var theirs = new Dictionary<int, uint>();
        for (int n = r.ReadUInt16(); n > 0; n--) { int key = r.ReadInt32(); theirs[key] = r.ReadUInt32(); }
        if (WaitingToLaunch(m) > 0 || ViewOf(m, name) is not { } view) return;
        var differing = view.Differing(from, to, theirs);
        // More than fit: not always the same ones.
        int start = differing.Count > MaxBlocksPerAnswer ? _checkStart++ * MaxBlocksPerAnswer % differing.Count : 0;
        for (int i = 0; i < Math.Min(differing.Count, MaxBlocksPerAnswer); i++)
        {
            int key = differing[(start + i) % differing.Count];
            var block = view.Blocks.GetValueOrDefault(key) ?? new CarrotView.Block();
            _net!.SendEventTo(origin, Packet(EvCarrotBlock, w => { w.Write(name); w.Write(key); CarrotView.Write(w, block); }));
        }
    }

    /// <summary>Client: puts right what differs from the host's block and already did at an earlier look.</summary>
    private static void FixBlock(nint m, string name, int key, CarrotView.Block host)
    {
        if (ViewOf(m, name) is not { } view) return;
        float now = Unity.RealTime;
        var wrong = view.Compare(key, host);
        _suspects.Keep(name, key, wrong.ToHashSet());
        var ghosts = new HashSet<int>();
        var want = new List<int>();
        int dug = 0, hostDug = 0;
        var done = new List<string>();
        Dictionary<int, (nint chunk, int index)>? places = null; // a walk over the world, and rarely needed
        if (_fixFrame != Unity.FrameCount) { _fixFrame = Unity.FrameCount; _fixedPlanted = 0; }
        foreach (var (pid, what) in wrong)
        {
            if (what == CarrotView.Wrong.Missing && want.Count >= MaxWanted) continue;
            if (what == CarrotView.Wrong.StillPlanted && _fixedPlanted >= 40) continue; // each is a walk over the world
            if (!_suspects.Confirm(name, pid, what, now)) continue;
            if (done.Count < 6) done.Add($"{pid} {what}");
            switch (what)
            {
                case CarrotView.Wrong.Ghost: ghosts.Add(pid); break;
                case CarrotView.Wrong.Missing: want.Add(pid); break;
                case CarrotView.Wrong.StillPlanted:
                {
                    _applyingRemote = true;
                    try { ApplyCarrotDug(name, pid, -1); }
                    finally { _applyingRemote = false; }
                    dug++;
                    _fixedPlanted++;
                    break;
                }
                case CarrotView.Wrong.HostPlanted:
                {
                    // The host digs it up too. If it lies here it is knocked out there, to lie there as well.
                    // (-1: the host knows its field, if it has the carrot.)
                    places ??= FindInChunks(m, wrong.Where(x => x.Item2 == CarrotView.Wrong.HostPlanted).Select(x => x.Item1).ToHashSet(), everywhere: true);
                    bool lies = places.TryGetValue(pid, out var at);
                    SendDug(name, pid, lies ? PoseAt(at.chunk, at.index).Field : -1, lies ? DugDropped : DugPlain);
                    if (lies) FollowCarrot(name, pid, Follow.Moved); // where it lies, if the host can't knock it out
                    hostDug++;
                    break;
                }
            }
        }
        int removed = ghosts.Count > 0 ? RemoveFromChunks(m, ghosts, everywhere: true).Count : 0;
        if (want.Count > 0) _net!.SendEvent(Packet(EvCarrotWant, w =>
        {
            w.Write(name); w.Write((ushort)want.Count);
            foreach (var pid in want) w.Write(pid);
        }));
        CheckGhosts += removed; CheckMissing += want.Count; CheckDug += dug; CheckHostDug += hostDug;
        if (removed + want.Count + dug + hostDug > 0)
            Log.Info($"carrot check: {removed} only here, {want.Count} only at the host's, {dug} still planted here, {hostDug} not dug up there (block {key}: {string.Join(", ", done)}): put right");
    }
}
