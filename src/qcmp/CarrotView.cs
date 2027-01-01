using System.Numerics;

namespace Qcmp;

/// <summary>
/// The state of every carrot of one manager as bits, in blocks of 256 ids: dug up ("collected"), lying on the ground
/// (dug up and in a chunk), and busy (flying, or with a message about it still under way: not to be judged now).
/// Two games compare a hash per block, then the bits of the blocks that differ. Larger blocks would mean fewer hashes, but where
/// someone digs more to send each time, and more often something else going on in the same one. No game calls in here.
/// </summary>
internal sealed unsafe class CarrotView
{
    public const int BlockBits = Guard.CarrotBlockBits, Words = 1 << (BlockBits - 6);

    public sealed class Block
    {
        public readonly ulong[] Dug = new ulong[Words], Lying = new ulong[Words], Busy = new ulong[Words];
        public void Clear() { Array.Clear(Dug); Array.Clear(Lying); Array.Clear(Busy); }
    }

    // By their number: there are some thousand, with few gaps.
    private Block?[] _blocks = new Block?[2048];

    /// <summary>The blocks are numbered from 0 to below this.</summary>
    public int End => _blocks.Length;
    public Block? this[int key] => (uint)key < (uint)_blocks.Length ? _blocks[key] : null;

    private Block At(int key)
    {
        if (key >= _blocks.Length) Array.Resize(ref _blocks, Math.Max(key + 1, _blocks.Length * 2));
        return _blocks[key] ??= new Block();
    }

    /// <summary>Empty, but with the memory of the last time: a look every second must not feed the garbage collector.</summary>
    public void Clear() { foreach (var b in _blocks) b?.Clear(); }

    /// <summary>64 dug-up flags; index = id / 64. All of them before AddLying.</summary>
    public void AddDug(int index, ulong bits)
    {
        if (bits != 0) At(index >> (BlockBits - 6)).Dug[index & (Words - 1)] |= bits;
    }

    /// <summary>The ids in a chunk: those of them that are dug up lie there. False if none does.</summary>
    public bool AddLying(int* ids, int len)
    {
        bool any = false;
        int last = -1;
        Block? b = null;
        for (int i = 0; i < len; i++)
        {
            int id = ids[i];
            if (id < 0) continue;
            if (id >> BlockBits != last) b = this[last = id >> BlockBits];
            if (b == null) continue;
            int w = id >> 6 & (Words - 1);
            ulong bit = b.Dug[w] & 1UL << (id & 63);
            if (bit == 0) continue;
            b.Lying[w] |= bit;
            any = true;
        }
        return any;
    }

    public void AddBusy(int id)
    {
        if (id >= 0) At(id >> BlockBits).Busy[id >> 6 & (Words - 1)] |= 1UL << (id & 63);
    }

    /// <summary>Over what's dug up and what lies there; 0 for a block where nothing was dug up.</summary>
    public static uint Hash(Block? b)
    {
        if (b == null) return 0;
        ulong h = 0;
        for (int i = 0; i < Words; i++)
        {
            if (b.Dug[i] == 0) continue;
            h = BitOperations.RotateLeft(h ^ b.Dug[i], 23) * 0x9E3779B97F4A7C15UL + (ulong)i;
            h = BitOperations.RotateLeft(h ^ b.Lying[i], 29) * 0xC2B2AE3D27D4EB4FUL + 1;
        }
        return h == 0 ? 0 : (uint)(h ^ h >> 32) | 1;
    }

    /// <summary>Over the hashes of all blocks; of(key): that of one.</summary>
    public static uint Total(int end, Func<int, uint> of)
    {
        uint t = 2166136261;
        for (int key = 0; key < end; key++)
            if (of(key) is not 0 and var h) t = ((t ^ (uint)key) * 16777619 ^ h) * 16777619;
        return t;
    }

    /// <summary>A block, with everything marked as busy that isn't the same as at an earlier look, or was busy then.</summary>
    public static Block Steady(int key, CarrotView now, CarrotView? before)
    {
        Block res = new(), none = new(), a = now[key] ?? none, b = before?[key] ?? none;
        for (int w = 0; w < Words; w++)
        {
            (res.Dug[w], res.Lying[w]) = (a.Dug[w], a.Lying[w]);
            res.Busy[w] = before == null ? ulong.MaxValue : a.Busy[w] | b.Busy[w] | a.Dug[w] ^ b.Dug[w] | a.Lying[w] ^ b.Lying[w];
        }
        return res;
    }

    public enum Wrong : byte
    {
        /// <summary>Dug up in the host's world, still planted here.</summary>
        StillPlanted,
        /// <summary>Dug up here, but not in the host's world: still planted there, or nowhere.</summary>
        HostPlanted,
        /// <summary>Lies here, but not in the host's world.</summary>
        Ghost,
        /// <summary>Lies in the host's world, but not here.</summary>
        Missing,
    }

    /// <summary>What's wrong here compared with the host's block. asked: this block when the host was asked for its own. A carrot
    /// that is busy in one of them isn't judged, nor one that is no longer as it was then.</summary>
    public static List<(int pid, Wrong what)> Compare(int key, Block mine, Block asked, Block host)
    {
        var res = new List<(int, Wrong)>();
        for (int w = 0; w < Words; w++)
        {
            ulong dug = mine.Dug[w], lying = mine.Lying[w];
            ulong unsure = host.Busy[w] | asked.Busy[w] | mine.Busy[w] | dug ^ asked.Dug[w] | lying ^ asked.Lying[w];
            void Add(ulong bits, Wrong what)
            {
                for (bits &= ~unsure; bits != 0; bits &= bits - 1)
                    res.Add(((key << BlockBits) + (w << 6) + BitOperations.TrailingZeroCount(bits), what));
            }
            Add(host.Dug[w] & ~dug, Wrong.StillPlanted);
            Add(dug & ~host.Dug[w], Wrong.HostPlanted);
            Add(lying & host.Dug[w] & ~host.Lying[w], Wrong.Ghost);
            Add(host.Lying[w] & dug & ~lying, Wrong.Missing);
        }
        return res;
    }

    /// <summary>Mostly zeros: for each kind which words aren't, and those.</summary>
    public static void Write(BinaryWriter w, Block b)
    {
        foreach (var words in new[] { b.Dug, b.Lying, b.Busy })
        {
            int which = 0;
            for (int i = 0; i < Words; i++) if (words[i] != 0) which |= 1 << i;
            w.Write((byte)which);
            foreach (ulong x in words) if (x != 0) w.Write(x);
        }
    }

    public static Block Read(BinaryReader r)
    {
        var b = new Block();
        foreach (var words in new[] { b.Dug, b.Lying, b.Busy })
        {
            int which = r.ReadByte();
            for (int i = 0; i < Words; i++) if ((which >> i & 1) != 0) words[i] = r.ReadUInt64();
        }
        return b;
    }
}

/// <summary>What this game saw of one manager's carrots the last two times it looked.</summary>
internal sealed class CarrotLooks
{
    public const float LookEvery = 1f, LeastBetween = 0.5f, AnswerEvery = 0.25f; // s

    public CarrotView Now { get; private set; } = new();
    /// <summary>The look before that; null if there was none.</summary>
    public CarrotView? Before { get; private set; }
    /// <summary>How many looks there were.</summary>
    public int Count { get; private set; }
    /// <summary>The blocks that weren't the same at the look before, and their hash then.</summary>
    public readonly List<(int key, uint was)> Changed = [];
    private uint[] _hashes = [];
    private int[] _changedAt = [];

    /// <summary>The next look: an empty view to fill, and then Done.</summary>
    public CarrotView Next()
    {
        (Now, Before) = (Count > 1 ? Before! : new CarrotView(), Count > 0 ? Now : null);
        Now.Clear();
        Count++;
        return Now;
    }

    public void Done()
    {
        Changed.Clear();
        if (Now.End > _hashes.Length) { Array.Resize(ref _hashes, Now.End); Array.Resize(ref _changedAt, Now.End); }
        for (int key = 0; key < _hashes.Length; key++)
        {
            uint h = CarrotView.Hash(Now[key]);
            if (h == _hashes[key]) continue;
            if (Count > 1) Changed.Add((key, _hashes[key]));
            _hashes[key] = h;
            _changedAt[key] = Count;
        }
        Total = CarrotView.Total(End, Hash);
    }

    public int End => _hashes.Length;
    public uint Total { get; private set; }
    public uint Hash(int key) => (uint)key < (uint)_hashes.Length ? _hashes[key] : 0;
    public int ChangedAt(int key) => (uint)key < (uint)_changedAt.Length ? _changedAt[key] : 0;
}

/// <summary>Host: which blocks have changed, for everyone. Each is told at three looks, as such a packet can get lost.</summary>
internal sealed class CarrotNews
{
    /// <summary>In one packet, for all managers together.</summary>
    public const int Most = 100;
    private readonly SortedDictionary<int, int> _tell = new();
    private int _from;

    public List<(int key, uint hash)> Next(CarrotLooks looks, int most = Most)
    {
        foreach (var (key, _) in looks.Changed) _tell[key] = 3;
        // More than fit: the others next time.
        var now = _tell.Keys.Where(k => k >= _from).Concat(_tell.Keys.Where(k => k < _from)).Take(most).ToList();
        _from = _tell.Count > now.Count && now.Count > 0 ? now[^1] + 1 : 0;
        foreach (int key in now) if (--_tell[key] == 0) _tell.Remove(key);
        return now.ConvertAll(key => (key, looks.Hash(key)));
    }
}

/// <summary>
/// Client: in which blocks its carrots differ from the host's, and which to ask the host for.
/// Most differences are none: a message on its way, a carrot that has landed in one game and still flies in the other. So a
/// block has to differ at two looks in a row before the host is asked for its bits, and a carrot is only judged if it was the same at
/// both of them in this game, and at two looks of the host as well. Messages between two games come in the order they were sent: what the
/// host knew when it answered is known here, and what this game had told when it asked is known there.
/// So a real difference is put right with the first answer after the second look.
/// </summary>
internal sealed class CarrotDoubts(CarrotLooks mine)
{
    private sealed class Doubt { public int Since, Asked, Tries; public uint Mine, Host; }

    /// <summary>Blocks asked for at one look: of those that no longer change, and of those where something goes on.</summary>
    private const int MostAtRest = 16, MostBusy = 6;
    /// <summary>All blocks are compared when the totals differed so many looks in a row and nobody knows why. Not again for a while.</summary>
    private const int Unexplained = 3, AllAgain = 10;
    /// <summary>Looks after which an answer isn't waited for any more.</summary>
    private const int Patience = 15;

    /// <summary>The host's blocks of which something has changed since everything was the same, here or there: its hash, and when it
    /// became that. The others are as here.</summary>
    private readonly Dictionary<int, (uint hash, int look)> _host = new();
    private readonly Dictionary<int, Doubt> _doubts = new();
    /// <summary>Blocks the host was asked for, as they were then, until it has answered.</summary>
    private readonly Dictionary<int, (int look, CarrotView.Block block)> _asked = new();
    private int _unexplained, _allAt = -AllAgain;

    /// <summary>What the host says of one of its blocks.</summary>
    public void Heard(int key, uint hash)
    {
        if (!_host.TryGetValue(key, out var was) || was.hash != hash) _host[key] = (hash, mine.Count);
    }

    /// <summary>The host's answer for a block that is the same there, or what it says when it was sent the hashes of all.</summary>
    public void Answer(int key, uint hash)
    {
        Heard(key, hash);
        _asked.Remove(key);
    }

    /// <summary>After a look, with the host's total and its news (Heard): the blocks to ask the host for (it gets the number of this
    /// look with that, mine.Count), and whether to send it the hashes of all.</summary>
    public (List<int> ask, bool all) Look(uint total)
    {
        if (total == mine.Total)
        {
            _host.Clear(); _doubts.Clear(); _asked.Clear();
            _unexplained = 0;
            return ([], false);
        }
        foreach (var (key, was) in mine.Changed) _host.TryAdd(key, (was, 0)); // it has told of no change there

        int look = mine.Count;
        var differing = _host.Where(h => h.Value.hash != mine.Hash(h.Key)).Select(h => (key: h.Key, h.Value.hash, changed: h.Value.look)).ToList();
        var due = new List<(bool atRest, int asked, int key, Doubt doubt)>();
        foreach (int key in _doubts.Keys.Except(differing.Select(d => d.key)).ToList()) _doubts.Remove(key);
        foreach (var (key, hash, changed) in differing)
        {
            if (!_doubts.TryGetValue(key, out var d)) _doubts[key] = d = new Doubt { Since = look };
            // Asking again brings nothing new as long as nothing happens: less and less often.
            if ((d.Mine, d.Host) != (mine.Hash(key), hash)) (d.Mine, d.Host, d.Tries) = (mine.Hash(key), hash, 0);
            if (d.Since == look || look - d.Asked < 1 << Math.Min(d.Tries, 3)) continue;
            if (_asked.TryGetValue(key, out var open) && look - open.look < Patience) continue;
            due.Add((changed < look && mine.ChangedAt(key) < look, d.Asked, key, d));
        }
        var ask = due.Where(x => x.atRest).OrderBy(x => x.asked).Take(MostAtRest)
            .Concat(due.Where(x => !x.atRest).OrderBy(x => x.asked).Take(MostBusy)).ToList();
        foreach (var (_, _, key, d) in ask)
        {
            d.Asked = look;
            d.Tries++;
            _asked[key] = (look, CarrotView.Steady(key, mine.Now, mine.Before));
        }

        int end = Math.Max(mine.End, _host.Count == 0 ? 0 : _host.Keys.Max() + 1);
        uint known = CarrotView.Total(end, key => _host.TryGetValue(key, out var h) ? h.hash : mine.Hash(key));
        _unexplained = known == total ? 0 : _unexplained + 1;
        bool all = _unexplained >= Unexplained && look - _allAt >= AllAgain;
        if (all) _allAt = look;
        return (ask.ConvertAll(x => x.key), all);
    }

    /// <summary>The host's block that was asked for at this look: what is wrong here. now: as it is at this moment.</summary>
    public List<(int pid, CarrotView.Wrong what)> Answer(int key, int look, CarrotView.Block host, CarrotView now)
    {
        Heard(key, CarrotView.Hash(host));
        // An earlier one doesn't know what was told since.
        if (!_asked.TryGetValue(key, out var asked) || asked.look != look) return [];
        _asked.Remove(key);
        return CarrotView.Compare(key, now[key] ?? new(), asked.block, host);
    }
}
