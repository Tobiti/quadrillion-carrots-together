using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Keeps the loose carrots the same in every game.
/// 1. Following: a carrot this game knocked out, hit, raked or collected is followed until it is clear what became of
///    it, and only then the others are told: gone (picked up, sold) or lying at this place. Saying "gone" for every
///    carrot that was hit left carrots only the player who hit them could see.
/// 2. Checking: once a second the host sends a hash of its carrots and says which blocks of them have changed. A client
///    whose carrots differ at two looks in a row asks for those blocks, and puts right what no message explains
///    (CarrotDoubts): after 1 to 3 s. The host's world is the truth, except that a carrot dug up anywhere is dug up everywhere.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvCarrotMoved = (Ev)81, EvCarrotAsk = (Ev)82, EvCarrotBlock = (Ev)83, EvCarrotWant = (Ev)84, EvCarrotRestore = (Ev)85, EvCarrotNews = (Ev)96;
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
        /// <summary>Dug up by a robot, or only here by a blast that every game plays for itself (ReplayTick): the others don't know yet.</summary>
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
    /// came to rest lays them down. Until then (or this time, if it never comes) the check leaves them alone: on the host they would
    /// look like gone for good.</summary>
    private static readonly Dictionary<(string name, int pid), float> NotLaunched = new();
    private const float NotLaunchedSeconds = 20f;
    private static float _nextFollow;
    private const float FollowEvery = 0.1f, FollowSeconds = 120f;

    private static void FollowCarrot(string name, int pid, Follow kind, int field)
    {
        if (pid < 0 || _net == null || (_net.IsHost && !_net.Peers.Values.Any(p => p.EndPoint != null))) return;
        // The others must hear of a dig first, and a carrot hit after a blast needs its place sent: keep the stronger.
        if (Followed.TryGetValue((name, pid), out var f))
        {
            if (f.kind < kind) return;
            if (field < 0) field = f.field;
        }
        Followed[(name, pid)] = (kind, field, Unity.RealTime + FollowSeconds);
    }

    /// <summary>The game's own list of the carrots that move, some of which are gone already (Moves).</summary>
    private static ReadOnlySpan<nint> MovingCarrots(nint manager) => Il2Cpp.ListSpan(*(nint*)(manager + _cmbInteractableOff));

    private static bool Moves(nint carrot) => carrot != 0 && *(byte*)(carrot + _dynCollectedOff) == 0;

    /// <summary>Ids of the carrots that aren't in a chunk but are in the world: flying, sliding, being raked or lifted, or about
    /// to be launched by a blast.</summary>
    private static HashSet<int> LooseMoving(nint manager)
    {
        var res = WaitingToLaunch(manager).ToHashSet();
        foreach (var c in MovingCarrots(manager))
            if (Moves(c)) res.Add(*(int*)(c + _dynPidOff));
        return res;
    }

    /// <summary>Ids of the carrots a blast has dug up but not launched yet: it spreads that over some frames, and until then they
    /// are neither in a chunk nor among the MovingCarrots.</summary>
    private static List<int> WaitingToLaunch(nint manager)
    {
        var res = new List<int>();
        var (items, count) = Il2Cpp.ListData(*(nint*)(manager + _cmbPendingExplOff));
        for (int i = *(int*)(manager + _cmbNextPendingOff); i < count; i++) res.Add(*(int*)(items + i * _pendingSize + _pendingPidOff));
        return res;
    }

    /// <summary>What is looked for is mostly close together, as the ids in a chunk are: this leaves out nearly all chunks, quickly.</summary>
    private static bool AnyBetween(nint ids, int len, int lo, int hi) => new ReadOnlySpan<int>((void*)ids, len).ContainsAnyInRange(lo, hi);

    /// <summary>Where the wanted carrots lie, in one walk over the chunks. everywhere: for when the check puts something right, which
    /// must not depend on the game's count.</summary>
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
            var look = new HashSet<int>();
            foreach (var k in Followed.Keys) if (k.name == name && !moving.Contains(k.pid)) look.Add(k.pid);
            // Those still planted here are left alone below.
            foreach (var k in PendingMoves.Keys) if (k.name == name && !moving.Contains(k.pid) && IsCollected(m, k.pid)) look.Add(k.pid);
            var found = look.Count > 0 ? FindInChunks(m, look) : new();
            foreach (var (key, f) in Followed.Where(p => p.Key.name == name).ToList())
            {
                int pid = key.pid;
                bool flies = moving.Contains(pid), lies = found.TryGetValue(pid, out var at);
                if (f.kind == Follow.Dug)
                {
                    Followed.Remove(key);
                    if (!flies && !lies) { Took(m, name, pid, f.field); continue; }
                    // A robot's dig can leave the carrot on the ground: then it has to lie there for the others too.
                    SendDug(name, pid, f.field, DugDropped);
                    CarrotsDroppedSent++;
                    Followed[key] = (Follow.Moved, f.field, now + FollowSeconds);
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
                else if (Took(m, name, pid, f.field))
                {
                    if (f.kind == Follow.Blast) BlastPickupsSent++; else HarvestsSent++;
                }
            }
            // Last: moving a carrot changes the places found above.
            var lift = new HashSet<int>();
            var place = new List<(int pid, Pose pose, bool restore)>();
            foreach (var (key, p) in PendingMoves.Where(p => p.Key.name == name).ToList())
            {
                if (moving.Contains(key.pid))
                {
                    if (p.restore || now > p.until) PendingMoves.Remove(key);
                    continue;
                }
                PendingMoves.Remove(key);
                // Moved, but not lying here: picked up meanwhile. To put back, but lying here: nothing to do.
                if (found.ContainsKey(key.pid) == p.restore) continue;
                if (p.restore && (!IsCollected(m, key.pid) || _told.Any(t => t.pid == key.pid && t.manager == name))) continue;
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

    private const int MaxBlocks = 32, MaxWanted = 200, HashesPerMessage = 110;
    /// <summary>In so many looks all chunks are walked once, a part of them at each (Fill).</summary>
    private const int LooksPerRound = 30;
    /// <summary>How often in a row a manager's list of dug-up carrots may be unreadable. Then the check stops for it: it's this
    /// version of the game, not the moment.</summary>
    private const int MaxMisses = 10;

    /// <summary>What the check knows of one manager.</summary>
    private sealed class ManagerCheck
    {
        public readonly CarrotLooks Looks = new();
        public readonly CarrotNews News = new(); // host
        public readonly CarrotDoubts Doubts; // client
        public float LookedAt = float.NegativeInfinity;
        public int Misses, Walked;
        /// <summary>Chunks in which carrots lie although the game counts none there. None so far, ever.</summary>
        public readonly HashSet<nint> Uncounted = [];
        /// <summary>How it is right now, kept until the next frame or message.</summary>
        public readonly CarrotView Fresh = new();
        public (int frame, int message) FreshAt = (-1, 0);
        public ManagerCheck() => Doubts = new(Looks);
    }

    private static readonly Dictionary<string, ManagerCheck> Checks = new();
    /// <summary>Host: blocks that clients asked for. to = -1: only those named, with their bits; from is a number that goes back with them.
    /// Else the hashes of all from..to that differ.</summary>
    private static List<(byte origin, string name, int from, int to, Dictionary<int, uint> theirs)> _asks = [];
    private static bool _toldOff; // that the check stopped for a manager
    public static bool UnreadableForTest;
    private static float _nextLook, _nextAnswer;
    private static int _messageNo, _fixFrame, _fixedPlanted;
    private static long _lookTicks, _lookWorst, _looks, _blocksAsked, _blocksSent;

    private static void ForgetCarrotCheck()
    {
        Followed.Clear();
        PendingMoves.Clear();
        NotLaunched.Clear();
        Checks.Clear();
        _asks.Clear();
        _toldOff = false;
    }

    private static ManagerCheck CheckOf(string name) => Checks.TryGetValue(name, out var c) ? c : Checks[name] = new();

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

    /// <summary>Reads how the carrots are now. Half a million are planted and some thousand lie around, so only the chunks are
    /// looked at in which the game counts some that lie: a tenth of the time. That count has always been right, but the check is there
    /// for what goes wrong: at each look it also walks a part of the others (all: every one). False if it can't be read.</summary>
    private static bool Fill(CarrotView view, nint manager, string name, ManagerCheck c, bool all = false)
    {
        if (c.Misses >= MaxMisses) return false;
        if (UnreadableForTest || !ReadBitSet(*(nint*)(manager + _cmbCollectedOff), view))
        {
            if (++c.Misses is 1 or MaxMisses)
                Log.Warn($"carrot check: can't read the list of dug-up carrots of '{name}' " +
                         (c.Misses == 1 ? "right now, trying again" : "in this game version; the check is off for it"));
            if (c.Misses == MaxMisses && !_toldOff)
            {
                _toldOff = true;
                Chat.Notice(Tr("The mod can't compare the carrots with the other players' any more. If some are missing, or only you see them, go back to the main menu and into this world again."));
            }
            return false;
        }
        c.Misses = 0;
        var chunks = Il2Cpp.ListSpan(*(nint*)(manager + _cmbChunkListOff));
        int from = all ? 0 : c.Walked < chunks.Length ? c.Walked : 0, to = all ? chunks.Length : from + chunks.Length / LooksPerRound + 1;
        c.Walked = to;
        for (int i = 0; i < chunks.Length; i++)
        {
            var chunk = chunks[i];
            bool counted = *(int*)(chunk + _chunkLooseOff) > 0 || c.Uncounted.Count > 0 && c.Uncounted.Contains(chunk);
            if (!counted && (i < from || i >= to)) continue;
            var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
            if (!view.AddLying((int*)ptr, len) || counted) continue;
            if (c.Uncounted.Count == 0) Log.Warn($"carrot check: carrots lie in a chunk of '{name}' where the game counts none");
            c.Uncounted.Add(chunk);
        }
        foreach (var pid in LooseMoving(manager)) view.AddBusy(pid);
        foreach (var k in Followed.Keys) if (k.name == name) view.AddBusy(k.pid);
        foreach (var k in PendingMoves.Keys) if (k.name == name) view.AddBusy(k.pid);
        foreach (var k in DugInReplay.Keys) if (k.name == name) view.AddBusy(k.pid); // told a moment later
        foreach (var (k, until) in NotLaunched) if (k.name == name && Unity.RealTime < until) view.AddBusy(k.pid);
        foreach (var t in _told) if (t.manager == name) view.AddBusy(t.pid);
        return true;
    }

    /// <summary>The next of the regular looks at a manager's carrots.</summary>
    private static bool Look(nint manager, string name, float now, out ManagerCheck c)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        c = CheckOf(name);
        c.LookedAt = now;
        if (!Fill(c.Looks.Next(), manager, name, c, all: c.Looks.Count <= 1))
        {
            Checks[name] = new() { Misses = c.Misses }; // what it knew is no longer in step
            return false;
        }
        c.Looks.Done();
        long took = System.Diagnostics.Stopwatch.GetTimestamp() - began;
        _looks++;
        _lookTicks += took;
        if (c.Looks.Count > 1) _lookWorst = Math.Max(_lookWorst, took);
        return true;
    }

    private static CarrotView? Fresh(nint manager, string name, ManagerCheck c)
    {
        var at = (Unity.FrameCount, _messageNo);
        if (c.FreshAt == at) return c.Fresh;
        c.FreshAt = (-1, 0);
        c.Fresh.Clear();
        if (!Fill(c.Fresh, manager, name, c)) return null;
        c.FreshAt = at;
        return c.Fresh;
    }

    private static void WriteHashes(BinaryWriter w, IReadOnlyCollection<(int key, uint hash)> blocks)
    {
        w.Write((ushort)blocks.Count);
        foreach (var (key, hash) in blocks) { w.Write(key); w.Write(hash); }
    }

    private static List<(int key, uint hash)> ReadHashes(BinaryReader r)
    {
        var res = new List<(int, uint)>();
        for (int n = r.ReadUInt16(); n > 0; n--) res.Add((r.ReadInt32(), r.ReadUInt32()));
        return res;
    }

    /// <summary>Host, once a second: for each manager a hash of all carrots to everyone, and those of the blocks that changed lately.</summary>
    private static void CheckTick(float now)
    {
        bool answer = _asks.Count > 0 && now >= _nextAnswer, look = now >= _nextLook;
        if (_net is not { IsHost: true } || !answer && !look || _loadingDepth > 0 || WorldBusy()) return;
        if (answer)
        {
            // Together: each needs a look at how it is now.
            _nextAnswer = now + CarrotLooks.AnswerEvery;
            var asks = _asks;
            _asks = [];
            foreach (var (origin, name, from, to, theirs) in asks)
                if (ManagerByName(name) is not 0 and var m) Answer(origin, m, name, from, to, theirs);
        }
        if (!look) return;
        _nextLook = now + CarrotLooks.LookEvery;
        if (!_net.Peers.Values.Any(p => p.EndPoint != null)) { Checks.Clear(); return; }
        var ms = new MemoryStream();
        int n = 0, room = CarrotNews.Most;
        using (var w = new BinaryWriter(ms))
        {
            w.Write(StreamCarrots);
            w.Write((byte)0);
            foreach (var (m, name) in ManagerEntries().Take(255))
            {
                if (!Look(m, name, now, out var c)) continue;
                var news = c.News.Next(c.Looks, room);
                room -= news.Count;
                w.Write(name); w.Write(c.Looks.Total); WriteHashes(w, news);
                n++;
            }
        }
        if (n == 0) return;
        var packet = ms.ToArray();
        packet[1] = (byte)n;
        _net.SendStream(packet);
    }

    private static bool CanCheck() => _net is { IsHost: false, Connected: true } && _join == JoinState.Idle && !_resync
        && InHostsWorld && _loadingDepth == 0 && !WorldBusy();

    /// <summary>Client: what the host says of its carrots. This is when a client looks at its own, and asks for what differs.</summary>
    private static void OnCarrotStream(byte origin, BinaryReader r)
    {
        if (origin != 0 || !CanCheck()) return;
        float now = Unity.RealTime;
        for (int n = r.ReadByte(); n > 0; n--)
        {
            var name = r.ReadString();
            uint total = r.ReadUInt32();
            var news = ReadHashes(r);
            var m = ManagerByName(name);
            if (m == 0) continue;
            // Two that come right after each other are one look: what is the same at both has to have been so for a while.
            bool look = now - CheckOf(name).LookedAt >= CarrotLooks.LeastBetween;
            if (look && !Look(m, name, now, out _)) continue;
            var c = CheckOf(name);
            foreach (var (key, hash) in news) c.Doubts.Heard(key, hash);
            if (!look) continue;
            var (ask, all) = c.Doubts.Look(total);
            _blocksAsked += ask.Count;
            if (ask.Count > 0) Ask(name, c.Looks.Count, -1, ask.ConvertAll(key => (key, c.Looks.Hash(key))));
            if (!all) continue;
            var hashes = Enumerable.Range(0, c.Looks.End).Select(key => (key, hash: c.Looks.Hash(key))).Where(h => h.hash != 0).ToList();
            for (int i = 0, from = 0; i == 0 || i < hashes.Count; i += HashesPerMessage)
            {
                var part = hashes.Skip(i).Take(HashesPerMessage).ToList();
                int to = i + HashesPerMessage >= hashes.Count ? int.MaxValue : part[^1].key;
                Ask(name, from, to, part);
                from = to + 1; // not used after the last
            }
        }
    }

    private static void Ask(string name, int from, int to, List<(int key, uint hash)> ours) =>
        _net!.SendEvent(Packet(EvCarrotAsk, w => { w.Write(name); w.Write(from); w.Write(to); WriteHashes(w, ours); }));

    /// <summary>The check's own messages, between one client and the host. True when it was one.</summary>
    private static bool OnCarrotCheck(byte origin, Ev kind, BinaryReader r)
    {
        if (kind is not (EvCarrotAsk or EvCarrotNews or EvCarrotBlock or EvCarrotWant or EvCarrotRestore)) { _messageNo++; return false; }
        bool fromClient = kind is EvCarrotAsk or EvCarrotWant;
        if (_net == null || _net.IsHost != fromClient || (!fromClient && origin != 0)) return true;
        if (fromClient ? _loadingDepth > 0 || WorldBusy() : !CanCheck()) return true;
        var name = r.ReadString();
        var m = ManagerByName(name);
        if (m == 0) return true;
        switch (kind)
        {
            case EvCarrotAsk:
                if (_asks.Count < 200) _asks.Add((origin, name, r.ReadInt32(), r.ReadInt32(), ReadHashes(r).DistinctBy(h => h.key).ToDictionary(h => h.key, h => h.hash)));
                break;
            case EvCarrotNews: foreach (var (key, hash) in ReadHashes(r)) CheckOf(name).Doubts.Answer(key, hash); break;
            case EvCarrotBlock: FixBlock(m, name, r.ReadInt32(), r.ReadInt32(), CarrotView.Read(r)); break;
            case EvCarrotWant:
            {
                TakeTold(); // not one that someone just took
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
                NotLaunched.Remove((name, pid)); // it lies here then: who dug it up only moves it
                break;
            }
        }
        return true;
    }

    private static void Answer(byte origin, nint m, string name, int from, int to, Dictionary<int, uint> theirs)
    {
        var c = CheckOf(name);
        if (Fresh(m, name, c) is not { } view) return;
        var hashes = new List<(int key, uint hash)>();
        if (to < 0)
            foreach (var (key, h) in theirs.Take(MaxBlocks))
            {
                uint ours = CarrotView.Hash(view[key]);
                if (ours == h) { hashes.Add((key, ours)); continue; } // the news of it got lost
                var block = CarrotView.Steady(key, view, c.Looks.Before);
                _net!.SendEventTo(origin, Packet(EvCarrotBlock, w => { w.Write(name); w.Write(key); w.Write(from); CarrotView.Write(w, block); }));
                _blocksSent++;
            }
        else
            for (int key = from, end = Math.Max(view.End, theirs.Count == 0 ? 0 : theirs.Keys.Max() + 1); key <= to && key < end; key++)
                if (CarrotView.Hash(view[key]) is var ours && ours != theirs.GetValueOrDefault(key)) hashes.Add((key, ours));
        foreach (var part in hashes.Chunk(HashesPerMessage))
            _net!.SendEventTo(origin, Packet(EvCarrotNews, w => { w.Write(name); WriteHashes(w, part); }));
    }

    /// <summary>Client: puts right what differs from the host's block and can't be a message on its way.</summary>
    private static void FixBlock(nint m, string name, int key, int look, CarrotView.Block host)
    {
        var c = CheckOf(name);
        if (Fresh(m, name, c) is not { } view) return;
        var wrong = c.Doubts.Answer(key, look, host, view);
        if (wrong.Count == 0) return;
        // A walk over the world, and rarely needed: nothing is done because of a count of the game that is wrong.
        var places = FindInChunks(m, wrong.Select(x => x.pid).ToHashSet(), everywhere: true);
        var ghosts = new HashSet<int>();
        var want = new List<int>();
        int dug = 0, hostDug = 0;
        var done = new List<string>();
        if (_fixFrame != Unity.FrameCount) { _fixFrame = Unity.FrameCount; _fixedPlanted = 0; }
        foreach (var (pid, what) in wrong)
        {
            bool here = places.TryGetValue(pid, out var at);
            switch (what)
            {
                case CarrotView.Wrong.Ghost when here: ghosts.Add(pid); break;
                case CarrotView.Wrong.Missing when !here && want.Count < MaxWanted: want.Add(pid); break;
                case CarrotView.Wrong.StillPlanted when here && _fixedPlanted < 40: // each is a walk over the world
                {
                    DigHereOnly(name, pid);
                    dug++;
                    _fixedPlanted++;
                    break;
                }
                case CarrotView.Wrong.HostPlanted:
                {
                    // The host digs it up too. If it lies here it is knocked out there, to lie there as well.
                    // (-1: the host knows its field, if it has the carrot.)
                    int field = here ? PoseAt(at.chunk, at.index).Field : -1;
                    SendDug(name, pid, field, here ? DugDropped : DugPlain);
                    if (here) FollowCarrot(name, pid, Follow.Moved, field); // where it lies, if the host can't knock it out
                    hostDug++;
                    break;
                }
                default: continue;
            }
            if (done.Count < 6) done.Add($"{pid} {what}");
        }
        int removed = ghosts.Count > 0 ? RemoveFromChunks(m, ghosts, everywhere: true).Count : 0;
        if (want.Count > 0) _net!.SendEvent(Packet(EvCarrotWant, w =>
        {
            w.Write(name); w.Write((ushort)want.Count);
            foreach (var pid in want) w.Write(pid);
        }));
        CheckGhosts += removed; CheckMissing += want.Count; CheckDug += dug; CheckHostDug += hostDug;
        if (done.Count > 0)
            Log.Info($"carrot check: {removed} only here, {want.Count} only at the host's, {dug} still planted here, {hostDug} not dug up there (block {key}: {string.Join(", ", done)}): put right");
    }

    private static void WriteCheck(Utf8JsonWriter w)
    {
        w.WriteNumber("check_ghosts", CheckGhosts);
        w.WriteNumber("check_missing", CheckMissing);
        w.WriteNumber("check_restored", CheckRestored);
        w.WriteNumber("check_dug", CheckDug);
        w.WriteNumber("check_host_dug", CheckHostDug);
        double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        w.WriteNumber("looks", _looks);
        w.WriteNumber("look_ms", Math.Round(_lookTicks * ms / Math.Max(1, _looks), 3));
        w.WriteNumber("look_worst_ms", Math.Round(_lookWorst * ms, 2));
        w.WriteNumber("blocks_asked", _blocksAsked); // client
        w.WriteNumber("blocks_sent", _blocksSent); // host
    }
}
