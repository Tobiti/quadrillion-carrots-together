// Compares ReliableLink with the one of 1.1.4 (OldReliableLink.cs). No game needed:
//   dotnet run -c Release --project harness/linkcheck
// Same events, same network, same clock: every event must arrive once and in order. When nothing gets lost every datagram
// must be the same byte for byte, else it must send less again and be sooner there. Then time and allocated bytes of each.
using System.Diagnostics;
using Qcmp;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) bad++; }

foreach (var (loss, jitter) in new[] { (0.0, 0), (0.0, 80), (0.05, 40), (0.25, 120) })
{
    var a = Run(new OldEnd(), new OldEnd(), 20_000, loss, jitter, true, bigEvents: true);
    var b = Run(new NewEnd(), new NewEnd(), 20_000, loss, jitter, true, bigEvents: true);
    var name = $"loss {loss:P0}, up to {jitter} ms out of order: ";
    Check(a.InOrder && b.InOrder, name + $"{b.Delivered} events in order (old and new)");
    if (loss == 0 && jitter == 0) Check(a.Wire.SequenceEqual(b.Wire) && b.Resends == 0, name + $"same {b.Wire.Count} datagrams and acks, none resent");
    else Check(b.Resends <= a.Resends * 1.05, name + $"{b.Resends} resent (old: {a.Resends})");
}

// Someone digs while the network loses some: the others see it soon. The old link took what waited behind a lost datagram
// for a slow network, and waited longer and longer before it sent something again.
foreach (var (every, ms, loss, most) in new[] { (100, 60, 0.05, 400), (10, 20, 0.05, 250), (10, 60, 0.02, 400) })
{
    var a = Delay(() => new OldEnd(), every, ms, loss);
    var b = Delay(() => new NewEnd(), every, ms, loss);
    Check(b.ms < most, $"{1000 / every} events a second, {2 * ms} ms round trip, loss {loss:P0}: 98 % are there within {b.ms} ms (old: {a.ms}), {b.resent:F1} resent for each one lost (old: {a.resent:F1})");
}

// What no healthy sender does.
{
    var ready = new List<(byte, byte[])>();
    var from = new ReliableLink();
    from.Enqueue(1, [1, 2, 3]);
    from.Enqueue(1, [4, 5, 6]);
    var packet = from.Flush(0)[0];
    var to = new ReliableLink();
    int threw = 0;
    for (int n = 1; n < packet.Length; n++)
        try { to.Receive(packet.AsSpan(0, n), ready); } catch (Exception) { threw++; }
    Check(threw == packet.Length - 1 && ready.Count == 0 && to.Delivered == 0, "a batch cut short anywhere is refused whole");
    var far = (byte[])packet.Clone();
    BitConverter.TryWriteBytes(far.AsSpan(1), 1_000_000u);
    to.Receive(far, ready);
    to.Receive(packet, ready);
    to.Receive(packet, ready);
    Check(ready.Count == 2 && to.Delivered == 2, "events far ahead are dropped, a repeated batch counts once");

    // The most a sender can have in flight: a full window of empty events, the first batch lost.
    var many = new ReliableLink();
    to = new ReliableLink();
    ready.Clear();
    const int events = 200_000;
    for (int i = 0; i < events; i++) many.Enqueue(1, []);
    byte[]? first = null;
    int widest = 0;
    for (long t = 0; ready.Count < events && t < 100_000; t += 10)
    {
        foreach (var p in many.Flush(t).ToArray())
            // Once the window is wide open, hold one batch back until all behind it is there.
            if (many.Window == 256 && first == null) first = p; else to.Receive(p, ready);
        widest = Math.Max(widest, many.Window);
        many.OnAck(to.Delivered, t);
    }
    // Anything dropped would have to be resent too.
    Check(ready.Count == events && widest == 256 && many.Resends == 1, "a full window of the smallest events, one batch late: only that one is resent");
}

// Whole sessions (Session.cs).
{
    bool Known(Net g) => g.Connected && g.Peers.Count == 3 && Enumerable.Range(0, 4).All(i => i == g.MyId || g.Peers.TryGetValue((byte)i, out var p) && p.Name == "name" + i);
    string Names(Net g) => string.Join(", ", g.Peers.Values.Select(p => $"{p.Id} {p.Name}"));

    // The host is the first to have an id, the friends get theirs in the order they knock. Without bundles here: in one, the
    // names come in the same packet as the Welcome.
    Net.Bundles = false;
    var s = new Session(3) { Delay = (_, type) => type == MsgType.Welcome ? 30 : 0 };
    s.Run(1000);
    Check(s.Games.Skip(1).All(Known), "names that overtake the Welcome: nobody sees themselves as another player: " + Names(s.Games[3]));

    long until = Qcmp.Environment.TickCount64 + 1500;
    s = new Session(3) { Lose = (to, type) => type == MsgType.Name && Qcmp.Environment.TickCount64 < until };
    s.Run(8000);
    Check(s.Games.Skip(1).All(Known), "names that got lost come again: " + Names(s.Games[3]));
    Net.Bundles = true;

    // The password (Door.cs has its own checks in guardcheck). A host that crashed has forgotten who was in.
    void NewHost(string password) { s.Games[0] = s.Start(0); s.Games[0].Password = password; }
    s = new Session(2);
    NewHost("right");
    var (one, two) = (s.Games[1], s.Games[2]);
    one.Password = "right";
    s.Run(1500);
    Check(one.Connected && two.Refused == Net.Refusal.Password, "who has the password is in, the other is asked for it");
    two.Password = "wrong";
    s.Run(4000);
    Check(two.Refused == Net.Refusal.WrongPassword && !two.Connected, "a wrong one is refused");
    NewHost("right");
    two.Password = "right"; // typed while the host was away
    bool blamed = false;
    for (int i = 0; i < 300; i++) { s.Run(100); blamed |= one.Refused != Net.Refusal.None || two.Refused != Net.Refusal.None; }
    Check(one.Connected && two.Connected && !blamed, "the host crashed and is back: both are in, and nobody is told that the password is wrong");
    s.Games[0].Remove(one.MyId);
    s.Run(1000);
    Check(one.Refused == Net.Refusal.Removed && !one.Connected && two.Connected, "a removed player is told so");
    s.Games[0].LetRemovedBack();
    s.Run(7000);
    Check(one.Connected && one.Refused == Net.Refusal.None, "and comes back when the host lets them");

    // How often a connection was away for more than 15 s. cut: nothing gets through to or from game 1.
    bool cut = false;
    int sender = 0;
    s = new Session(2) { Seen = (from, _, _) => sender = from, Lose = (to, _) => cut && (to == 1 || sender == 1) };
    var (h, c) = (s.Games[0], s.Games[1]);
    void Away(int ms) { cut = true; s.Run(ms); cut = false; s.Run(3000); }
    string Breaks() => $"{h.Breaks.Count} {c.Breaks.Count} {s.Games[2].Breaks.Count}";
    string Last() { lock (Log.Infos) return Log.Infos[^1]; }
    s.Run(2000);
    Away(10_000);
    Check(c.Connected && c.Reconnects == 0 && Breaks() == "0 0 0", "10 s without a connection: no long break");
    lock (Log.Infos) Log.Infos.Clear();
    Away(20_000);
    Check(c.Connected && c.Reconnects == 1 && Breaks() == "1 1 0", "20 s: one for the host and one for that player, not for the other: " + Breaks());
    lock (Log.Infos) Check(Log.Infos.Any(t => t.StartsWith("net: the connection to player 1 (name1) was away for 20 s")) && Log.Infos.Any(t => t.StartsWith("net: the connection to the host was away for 2")), "the log says for how long");
    Net.TimeoutMs = 60_000;
    Away(40_000);
    Net.TimeoutMs = 15_000;
    Check(c.Connected && c.Reconnects == 1 && Breaks() == "2 2 0", "40 s with a timeout of 60 s: nobody had to connect again, and it counts all the same: " + Breaks());
    c.Dispose();
    Check(Last().EndsWith("in this session: 2, the longest for 40 s"), "at the end: " + Last());
    s.Run(30_000);
    s.Games[1] = c = s.Start(1);
    s.Run(2000);
    Check(c.Connected && Breaks() == "2 0 0", "who said goodbye and comes back later wasn't away: " + Breaks());
    s.Games[0] = h = s.Start(0);
    cut = true;
    s.Run(20_000);
    cut = false;
    s.Run(3000);
    Check(c.Connected && Breaks() == "0 0 0", "a host that started again is no break in the connection: " + Breaks());
    cut = true;
    s.Run(20_000);
    h.Dispose();
    Check(Last().EndsWith("in this session: 0; 1 never came back"), "a player who never came back: " + Last());
    c.Dispose();
    Check(Last().EndsWith("in this session: 0; 1 never came back"), "the same of the host: " + Last());

    // The log says each name in a line of its own, or LogPack couldn't take it out (emotecheck has the checks of that).
    var said = new List<string>();
    lock (Log.Infos) said.AddRange(Log.Infos);
    var pack = new LogPack(said, [], "");
    var clean = said.Select(pack.Line).OfType<string>().ToList();
    Check(said.Any(l => l.Contains("(name1")) && clean.Count > 10 && !clean.Any(l => l.Contains("name1") || l.Contains("name2")), $"no name is left in {clean.Count} lines of these logs for others");

    for (int i = 0; i < 20; i++) { using var udp = new UdpTransport(0); Thread.Sleep(5); }
    Thread.Sleep(100);
    lock (Log.Errors) Check(Log.Errors.Count == 0, "closing a connection is no error" + string.Concat(Log.Errors.Distinct().Select(e => ": " + e)));
}

VersionChecks.Run(Check);
HoldChecks.Run(Check);
BundleChecks.Run(Check);
PoseChecks.Run(Check);
ShotChecks.Run(Check);
ThrowChecks.Run(Check);
CarrotChecks.Run(Check);

// UDP over this PC's own network, where a thread of its own does the sending.
{
    ulong At(UdpTransport t) => UdpTransport.Address("127.0.0.1", int.Parse(t.Describe(0).Split(':')[^1]));
    var got = new List<int>();
    using (var to = new UdpTransport(0))
    {
        ulong there = At(to);
        for (int round = 0; round < 20; round++)
        {
            var from = new UdpTransport(0);
            for (int i = 0; i < 100; i++)
            {
                if (i == 50) from.Send(there, new byte[70_000]); // too big: Windows refuses it
                from.Send(there, BitConverter.GetBytes(got.Count + i));
            }
            from.Dispose(); // right away: what is still in line goes out first
            for (int wait = 0, until = got.Count + 100; got.Count < until && wait < 1000; wait++)
                if (to.TryReceive(out _, out var data)) got.Add(BitConverter.ToInt32(data)); else Thread.Sleep(1);
        }
    }
    Check(got.SequenceEqual(Enumerable.Range(0, 2000)), $"what is sent over UDP arrives in order, also right before closing and after a send that failed: {got.Count} of 2000");

    // A full game: 20 states and 10 streams a second from everyone, 60 frames a second.
    const int friends = 16;
    var line = new UdpTransport(0);
    var games = new List<Net> { new(line, true, 0, "name0") };
    for (int i = 1; i <= friends; i++) games.Add(new Net(new UdpTransport(0), false, At(line), "name" + i));
    byte[] box = new byte[36];
    (box[0], box[1]) = (1, 1);
    for (int f = 0; f < 180; f++)
    {
        Qcmp.Environment.TickCount64 += 16;
        foreach (var g in games)
        {
            using var sends = g.Frame();
            g.Pump();
            if (f % 3 == 0) g.SendLocalState(default, 0, 0, 1);
            if (f % 6 == 0) g.SendStream(box);
        }
        Thread.Sleep(10);
    }
    var full = games[0];
    Check(games.All(g => g.Connected && g.Peers.Count == friends && g.Peers.Values.All(p => p.HasState)) && games.Skip(1).All(g => g.BundlesIn > 0), $"a host and {friends} friends over UDP: everyone sees everyone");
    full.Dispose();
    for (int i = 0; i < 100 && games.Skip(1).Any(g => !g.HostLeft); i++) { Thread.Sleep(5); foreach (var g in games.Skip(1)) g.Pump(); }
    Check(games.Skip(1).All(g => g.HostLeft), "the host stops: its goodbye reaches everyone");
    foreach (var g in games.Skip(1)) g.Dispose();
}

BundleChecks.Measure(Check);
Console.WriteLine();
Console.WriteLine("host to 7 players, 30-byte events                    old                      new");
foreach (var (loss, jitter) in new[] { (0.0, 0), (0.05, 40) })
{
    Measure(true, loss, jitter); Measure(false, loss, jitter); // warm up
    var o = Measure(true, loss, jitter);
    var n = Measure(false, loss, jitter);
    Console.WriteLine($"20000 events, loss {loss,3:P0}, up to {jitter,2} ms: {o.ms,7:F1} ms {o.bytes / 1048576.0,7:F1} MB    {n.ms,7:F1} ms {n.bytes / 1048576.0,7:F1} MB");
}
{
    long Idle(End e) { e.Flush(0); long x = GC.GetAllocatedBytesForCurrentThread(); for (int i = 0; i < 1000; i++) e.Flush(i); return (GC.GetAllocatedBytesForCurrentThread() - x) / 1000; }
    Console.WriteLine($"a frame with nothing to send, per player: {Idle(new OldEnd())} bytes, {Idle(new NewEnd())} bytes");
}
Console.WriteLine(bad == 0 ? "RESULT: PASS" : $"RESULT: {bad} FAILED");
return bad == 0 ? 0 : 1;

static (double ms, long bytes) Measure(bool old, double loss, int jitter)
{
    GC.Collect();
    double ms = 0;
    long bytes = 0;
    for (int k = 0; k < 7; k++)
    {
        var r = old ? Run(new OldEnd(), new OldEnd(), 20_000, loss, jitter, false, false) : Run(new NewEnd(), new NewEnd(), 20_000, loss, jitter, false, false);
        if (!r.InOrder) throw new Exception("lost events");
        ms += r.LinkMs;
        bytes += r.LinkBytes;
    }
    return (ms, bytes);
}

// How long an event takes to the other side (98 % are faster), and how many datagrams are sent again for each lost one.
static (long ms, double resent) Delay(Func<End> end, int every, int oneWay, double loss)
{
    var took = new List<long>();
    long lost = 0, resends = 0;
    for (int seed = 0; seed < 10; seed++)
    {
        var (from, to, rng) = (end(), end(), new Random(seed));
        var wire = new Queue<(long due, bool ack, byte[] data)>();
        var got = new List<(byte origin, byte[] payload)>();
        for (long now = 0; now < 60_000; now += 10)
        {
            if (now % every == 0) from.Enqueue(1, BitConverter.GetBytes(now));
            foreach (var p in from.Flush(now))
                if (rng.NextDouble() < loss) lost++; else wire.Enqueue((now + oneWay, false, p));
            while (wire.TryPeek(out var m) && m.due <= now)
            {
                wire.Dequeue();
                if (m.ack) { from.OnAck(BitConverter.ToUInt32(m.data), now); continue; }
                to.Receive(m.data, got);
                if (rng.NextDouble() >= loss) wire.Enqueue((now + oneWay, true, BitConverter.GetBytes(to.Delivered)));
            }
            foreach (var (_, payload) in got) took.Add(now - BitConverter.ToInt64(payload));
            got.Clear();
        }
        resends += from.Resends;
    }
    took.Sort();
    return (took[took.Count * 98 / 100], resends / (double)lost);
}

// One link through a network that loses, repeats and reorders, 10 ms per step. Only what happens inside the links is
// timed and counted.
static Result Run(End from, End to, int events, double loss, int jitter, bool record, bool bigEvents)
{
    var res = new Result();
    var rng = new Random(4711);
    var sent = new List<byte[]>(events);
    var wire = new PriorityQueue<(bool ack, byte[] data), (long due, long n)>();
    var got = new List<(byte origin, byte[] payload)>(events);
    long n = 0;
    long ticks = 0, bytes = 0;

    void Post(bool ack, byte[] data, long now)
    {
        if (record) res.Wire.Add(Convert.ToHexString(data));
        for (int copies = rng.NextDouble() < loss / 4 ? 2 : 1; copies > 0; copies--)
            if (rng.NextDouble() >= loss) wire.Enqueue((ack, data), (now + 20 + rng.Next(jitter + 1), n++));
    }
    void Timed(Action work)
    {
        long b = GC.GetAllocatedBytesForCurrentThread(), t = Stopwatch.GetTimestamp();
        work();
        ticks += Stopwatch.GetTimestamp() - t;
        bytes += GC.GetAllocatedBytesForCurrentThread() - b;
    }

    long now = 0;
    byte[][] fresh = [];
    byte[] data = [], ack = [];
    List<byte[]> flushed = [];
    Action enqueue = () => { foreach (var p in fresh) from.Enqueue((byte)(p.Length & 15), p); };
    Action flush = () => flushed = from.Flush(now);
    Action receive = () => to.Receive(data, got);
    Action onAck = () => from.OnAck(BitConverter.ToUInt32(ack), now);
    for (; got.Count < events && now < 10_000_000; now += 10)
    {
        fresh = new byte[Math.Min(events - sent.Count, rng.Next(200))][];
        for (int i = 0; i < fresh.Length; i++)
        {
            int size = !bigEvents ? 30 : rng.Next(100) switch { 0 => rng.Next(1100, 3000), < 5 => 0, _ => rng.Next(1, 60) };
            rng.NextBytes(fresh[i] = new byte[size]);
        }
        sent.AddRange(fresh);
        Timed(enqueue);
        Timed(flush);
        foreach (var p in flushed) Post(false, p, now);
        while (wire.TryPeek(out var m, out var at) && at.due <= now)
        {
            wire.Dequeue();
            if (m.ack) { ack = m.data; Timed(onAck); continue; }
            data = m.data;
            Timed(receive);
            Post(true, BitConverter.GetBytes(to.Delivered), now);
        }
    }
    res.Delivered = got.Count;
    res.InOrder = got.Count == events;
    for (int i = 0; i < got.Count && res.InOrder; i++)
        res.InOrder = got[i].origin == (byte)(sent[i].Length & 15) && got[i].payload.AsSpan().SequenceEqual(sent[i]);
    res.LinkMs = ticks * 1000.0 / Stopwatch.Frequency;
    res.LinkBytes = bytes;
    res.Resends = from.Resends;
    return res;
}

sealed class Result
{
    public List<string> Wire = new();
    public int Delivered;
    public bool InOrder;
    public long Resends, LinkBytes;
    public double LinkMs;
}

/// <summary>One end of either link, used as Net.cs of that version does.</summary>
abstract class End
{
    public abstract void Enqueue(byte origin, byte[] payload);
    public abstract List<byte[]> Flush(long now);
    public abstract void OnAck(uint upTo, long now);
    public abstract void Receive(byte[] packet, List<(byte origin, byte[] payload)> got);
    public abstract uint Delivered { get; }
    public abstract long Resends { get; }
}

sealed class OldEnd : End
{
    private readonly OldReliableLink _l = new();
    public override void Enqueue(byte origin, byte[] payload) => _l.Enqueue(origin, payload);
    public override List<byte[]> Flush(long now) => _l.Flush(now);
    public override void OnAck(uint upTo, long now) => _l.OnAck(upTo, now);
    public override void Receive(byte[] packet, List<(byte origin, byte[] payload)> got)
    {
        using var r = new BinaryReader(new MemoryStream(packet));
        r.ReadByte();
        foreach (var (seq, origin, payload) in OldReliableLink.Unpack(r)) got.AddRange(_l.Receive(seq, origin, payload));
    }
    public override uint Delivered => _l.Delivered;
    public override long Resends => _l.Resends;
}

sealed class NewEnd : End
{
    private readonly ReliableLink _l = new();
    public override void Enqueue(byte origin, byte[] payload) => _l.Enqueue(origin, payload);
    public override List<byte[]> Flush(long now) => _l.Flush(now);
    public override void OnAck(uint upTo, long now) => _l.OnAck(upTo, now);
    public override void Receive(byte[] packet, List<(byte origin, byte[] payload)> got)
    {
        using var r = new BinaryReader(new MemoryStream(packet)); // Net.cs still makes one for every packet
        r.ReadByte();
        _l.Receive(packet, got);
    }
    public override uint Delivered => _l.Delivered;
    public override long Resends => _l.Resends;
}

