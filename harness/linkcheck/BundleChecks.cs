// Several messages for one player in one packet (Bundle.cs), for linkcheck: that nothing else changes, that broken ones do no harm,
// and what it saves.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Qcmp;

internal static class BundleChecks
{
    private static readonly byte[] Box = [1, 1, .. new byte[24]];       // a stream: one box
    private static readonly byte[] Bye = [(byte)MsgType.Bye, 0];        // the host's goodbye: who takes it in is out
    private static readonly byte[] NameX = [(byte)MsgType.Name, 3, 1, (byte)'x', 0];

    private static byte[] Together(params byte[][] messages) => [(byte)MsgType.Bundle, .. messages.SelectMany(m => (byte[])[(byte)m.Length, (byte)(m.Length >> 8), .. m])];

    public static void Run(Action<bool, string> check)
    {
        // The same session with and without them.
        var (now, before) = (Listen(bundles: true), Listen(bundles: false));
        bool same = now.Messages.Zip(before.Messages).All(p => p.First.SequenceEqual(p.Second));
        check(same && now.Bundles > 0 && before.Bundles == 0,
            $"bundles: each friend gets the same {before.Messages.Sum(m => m.Count)} messages in the same order and the same frame, in {now.Packets} packets instead of {before.Packets}");

        foreach (var (loss, jitter) in new[] { (0.0, 0), (0.05, 60), (0.1, 60) })
        {
            var (a, b) = (Events(false, loss, jitter), Events(true, loss, jitter));
            // With a tenth lost the delay is a matter of luck in both.
            check(a.InOrder && b.InOrder && b.ToHost > 0 && b.ToFriends > 0 && a.ToHost + a.ToFriends == 0 && (loss >= 0.1 || b.Late < a.Late * 1.25 + 20),
                $"bundles, loss {loss:P0}, up to {jitter} ms out of order: {b.Count} events once and in order, 98 % within {b.Late} ms (without: {a.Late})");
        }

        // What no healthy host sends. Addresses: the host 1, its friends 2 to 4.
        var s = new Session(3);
        s.Run(1000);
        var (host, one) = (s.Games[0], s.Games[1]);
        bool In() { s.Run(100); return one is { Connected: true, HostLeft: false } && host.Peers.ContainsKey(one.MyId); }
        s.Forge(77, 1, Together(Bye, Bye));
        check(In(), "a bundle from a stranger does nothing");
        s.Forge(1, 1, Together(Together(Bye, Bye)));
        s.Forge(1, 1, Together(NameX, Together(Bye, Bye)));
        check(In(), "nor does one inside another");
        var good = Together(NameX, Bye);
        for (int n = 1; n < good.Length; n++) s.Forge(1, 1, good[..n]);
        foreach (int length in new[] { 0, 1, 3, 255, 65535 }) s.Forge(1, 1, [(byte)MsgType.Bundle, (byte)length, (byte)(length >> 8), .. Bye, .. Together(Bye)[1..]]);
        s.Forge(1, 1, Together(Enumerable.Repeat(Bye, 400).ToArray()));
        check(In(), "nor one that is cut short, has a wrong length in it or is longer than the mod makes them");
        byte[] mine = [(byte)MsgType.Bye, one.MyId];
        int answers = 0;
        s.Seen = (from, to, data) => { if (from == 0 && to > 3 && data[0] == (byte)MsgType.Reset) answers++; };
        s.Lose = (to, _) => to > 3;
        for (int i = 0; i < 50; i++) s.Forge(77, 0, Together(mine, mine));
        s.Forge(2, 0, Together(Together(mine, mine)));
        s.Forge(2, 0, Together(mine, mine)[..^1]);
        check(In() && answers == 1, "a host takes none from a stranger, who is told once to say hello, and none of these from a friend");
        s.Seen = null;
        s.Forge(1, 1, Together([(byte)MsgType.State, 2], NameX));
        check(In() && one.Peers[3].Name == "x", "a broken message in one doesn't cost the others");
        s.Forge(1, 1, good);
        s.Run(10);
        check(one.HostLeft, "and a whole one counts");
        s.Forge(3, 0, Together([(byte)MsgType.State, 2], [(byte)MsgType.Bye, s.Games[2].MyId]));
        s.Run(10);
        check(!host.Peers.ContainsKey(2) && host.Peers.ContainsKey(3), "for a host too");

        // In the middle of a frame, with other things for them waiting.
        s = new Session(3);
        s.Run(1000);
        void Once(Action<Net> what) { bool done = false; s.EachFrame = g => { if (!g.IsHost || done) return; done = true; g.SendStream(Box); what(g); }; }
        Once(g => g.Drop(1));
        s.Run(2000);
        check(s.Games[1] is { Connected: true, Reconnects: 1 } && s.Games[2].Reconnects == 0, "a player who has to connect again is told so");
        Once(g => g.Remove(2));
        s.Run(1000);
        check(s.Games[2].Refused == Net.Refusal.Removed && s.Games[1].Connected && !s.Games[1].Peers.ContainsKey(2), "a removed player too, and the others");
        Once(g => g.Dispose());
        s.Run(40);
        check(s.Games[1].HostLeft && s.Games[3].HostLeft, "the host stops in the middle of a frame: its goodbye goes out");
    }

    /// <summary>What the host sends each of three friends, message by message, with the time. Everyone does all sorts of things.</summary>
    private static (List<string>[] Messages, int Packets, int Bundles) Listen(bool bundles)
    {
        Net.Bundles = bundles;
        var got = Enumerable.Range(0, 3).Select(_ => new List<string>()).ToArray();
        int packets = 0, together = 0, n = 0;
        long start = Environment.TickCount64;
        var s = new Session(3);
        s.Seen = (from, to, data) =>
        {
            if (from != 0) return;
            packets++;
            bool bundle = data[0] == (byte)MsgType.Bundle;
            if (bundle) together++;
            foreach (var m in bundle ? Bundle.Split(data) : [data])
                if (m[0] != (byte)MsgType.Welcome) got[to - 1].Add($"{Environment.TickCount64 - start}: {Convert.ToHexString(m)}"); // it has a random number in it
        };
        s.EachFrame = g =>
        {
            n++;
            if (n % 7 == 0) g.SendStream(Box);
            if (n % 11 == 0) g.SendEvent([24, .. BitConverter.GetBytes(n)]);
            if (n % 101 == 0) g.SendEvent([91, .. new byte[n % 1500]]); // some fill a packet, some need more than one
            if (n % 1009 == 0) for (int i = 0; i < 300; i++) g.SendEvent([91, .. new byte[30]]);
        };
        s.Run(20_000);
        Net.Bundles = true;
        return (got, packets, together);
    }

    /// <summary>A host and three friends, each of whom tells the others something every 50 ms.</summary>
    private static (bool InOrder, int Count, long Late, int ToFriends, int ToHost) Events(bool bundles, double loss, int jitter)
    {
        Net.Bundles = bundles;
        var rng = new Random(7);
        int toFriends = 0, toHost = 0, sent = 0, heard = Net.EventsHeard[24], boxes = Net.StreamsHeard[Box[0]];
        bool rough = false, talk = false;
        var s = new Session(3) { Lose = (_, _) => rough && rng.NextDouble() < loss, Delay = (_, _) => rough ? rng.Next(jitter + 1) : 0 };
        s.Seen = (_, to, data) => { if (data[0] == (byte)MsgType.Bundle) { if (to == 0) toHost++; else toFriends++; } };
        var got = new Dictionary<(Net, byte), List<int>>();
        var took = new List<long>();
        var at = new List<long>();
        foreach (var g in s.Games)
            g.OnEvent = (origin, payload) =>
            {
                if (!got.TryGetValue((g, origin), out var list)) got[(g, origin)] = list = [];
                list.Add(BitConverter.ToInt32(payload, 1));
                took.Add(Environment.TickCount64 - at[list[^1]]);
            };
        s.EachFrame = g =>
        {
            if (!talk) return;
            if (g.IsHost && Environment.TickCount64 % 50 == 0) { sent++; at.Add(Environment.TickCount64); }
            if (Environment.TickCount64 % 50 == 0) g.SendEvent([24, .. BitConverter.GetBytes(sent - 1)]);
            if (Environment.TickCount64 % 100 == 0) g.SendStream(Box);
        };
        s.Run(1000);
        (rough, talk) = (true, true);
        s.Run(120_000);
        talk = false;
        s.Run(30_000);
        took.Sort();
        Net.Bundles = true;
        return (got.Count == 12 && got.Values.All(l => l.SequenceEqual(Enumerable.Range(0, sent))) && Net.EventsHeard[24] - heard == took.Count && Net.StreamsHeard[Box[0]] > boxes, took.Count, took[took.Count * 98 / 100], toFriends, toHost);
    }

    // ---------------------------------------------------------------- what it saves

    /// <summary>Frames of a host whose friends each move (20 times a second), carry a box (10 streams) and do something now and then
    /// (2 events), not all in the same frame. Only its main thread is timed.</summary>
    private static (double Ms, double Packets, double Bytes) Frames(int friends, bool bundles, bool udp)
    {
        Net.Bundles = bundles;
        const int warm = 20, frames = 100;
        using var line = new Line(udp);
        var host = new Net(line, true, 0, "host");
        for (int i = 1; i <= friends; i++)
        {
            var hello = new MemoryStream();
            using var w = new BinaryWriter(hello);
            w.Write((byte)MsgType.Hello); w.Write(Net.ProtocolVersion); w.Write("name" + i); w.Write("0"); w.Write(new byte[32]); w.Write((uint)i); w.Write((byte)0);
            line.In.Enqueue(((ulong)i, hello.ToArray()));
        }
        var links = Enumerable.Range(0, friends + 1).Select(_ => new ReliableLink()).ToArray();
        long ticks = 0, packets = 0, bytes = 0;
        for (int f = 0; f < warm + frames; f++)
        {
            long now = Environment.TickCount64 += 16;
            for (int i = 1; i <= friends; i++)
            {
                if ((f + i) % 3 == 0) line.In.Enqueue(((ulong)i, [(byte)MsgType.State, (byte)i, .. BitConverter.GetBytes((ushort)f), .. new byte[18]]));
                if ((f + i) % 6 == 0) line.In.Enqueue(((ulong)i, [(byte)MsgType.Stream, (byte)i, .. Box]));
                if ((f + 7 * i) % 30 == 0) links[i].Enqueue((byte)i, [24, 1, 0, 0, 0]);
                foreach (var p in links[i].Flush(now)) line.In.Enqueue(((ulong)i, p));
            }
            // What came in the last frame is acknowledged in this one.
            foreach (var (to, packet) in line.Out)
                foreach (var m in packet[0] == (byte)MsgType.Bundle ? Bundle.Split(packet) : [packet])
                    if (m[0] == (byte)MsgType.Ack) links[to].OnAck(BitConverter.ToUInt32(m, 1), now);
                    else if (m[0] == (byte)MsgType.Event) line.In.Enqueue((to, [(byte)MsgType.Ack, .. BitConverter.GetBytes(BitConverter.ToUInt32(m, 1) + BitConverter.ToUInt16(m, 5) - 1)]));
            line.Out.Clear();

            long t = Stopwatch.GetTimestamp();
            using (host.Frame())
            {
                host.Pump();
                if (f % 3 == 0) host.SendLocalState(default, 0, 0, 1);
                if (f % 6 == 0) host.SendStream(Box);
            }
            t = Stopwatch.GetTimestamp() - t;
            if (f >= warm) { ticks += t; packets += line.Out.Count; bytes += line.Out.Sum(p => p.data.Length); }
            if (udp) for (long done = Stopwatch.GetTimestamp(); Stopwatch.GetElapsedTime(done).TotalMilliseconds < 2;) Thread.Yield(); // its thread sends them
        }
        return (ticks * 1e3 / Stopwatch.Frequency / frames, packets / (double)frames, bytes / (double)frames);
    }

    /// <summary>Packets and bytes a frame of one of those friends: what the others do comes in, and is acknowledged.</summary>
    private static (double Packets, double Bytes) FriendFrames(int friends, bool bundles)
    {
        Net.Bundles = bundles;
        const int warm = 20, frames = 600;
        using var line = new Line(false);
        var me = new Net(line, false, 77, "me");
        me.Pump(); // says hello
        line.In.Enqueue((77, [(byte)MsgType.Welcome, 1, 9, 0, 0, 0, 1, (byte)'0']));
        var link = new ReliableLink();
        int packets = 0, bytes = 0;
        for (int f = 0; f < warm + frames; f++)
        {
            long now = Environment.TickCount64 += 16;
            for (int i = 2; i <= friends; i++) if ((f + 7 * i) % 30 == 0) link.Enqueue((byte)i, [24, 1, 0, 0, 0]);
            foreach (var p in link.Flush(now)) line.In.Enqueue((77, p));
            foreach (var (_, packet) in line.Out)
                foreach (var m in packet[0] == (byte)MsgType.Bundle ? Bundle.Split(packet) : [packet])
                    if (m[0] == (byte)MsgType.Ack) link.OnAck(BitConverter.ToUInt32(m, 1), now);
                    else if (m[0] == (byte)MsgType.Event) line.In.Enqueue((77, [(byte)MsgType.Ack, .. BitConverter.GetBytes(BitConverter.ToUInt32(m, 1) + BitConverter.ToUInt16(m, 5) - 1)]));
            line.Out.Clear();
            using (me.Frame())
            {
                me.Pump();
                if (f % 3 == 0) me.SendLocalState(default, 0, 0, 1);
                if (f % 6 == 0) me.SendStream(Box);
                if (f % 30 == 0) me.SendEvent([24, 1, 0, 0, 0]);
            }
            if (f >= warm) { packets += line.Out.Count; bytes += line.Out.Sum(p => p.data.Length); }
        }
        return (packets / (double)frames, bytes / (double)frames);
    }

    /// <summary>To friends who are made up: over UDP to a socket of this PC, or only counted. Steam takes each packet in a call on
    /// the main thread; what that takes can't be told without it.</summary>
    internal sealed class Line : ITransport
    {
        public readonly Queue<(ulong, byte[])> In = new();
        public readonly List<(ulong to, byte[] data)> Out = new();
        private readonly UdpTransport? _udp;
        private readonly Socket? _there;
        private readonly ulong _at;

        public Line(bool udp)
        {
            if (!udp) return;
            _there = Sink();
            _at = UdpTransport.Address("127.0.0.1", ((IPEndPoint)_there.LocalEndPoint!).Port);
            _udp = new UdpTransport(0);
        }

        public void Send(ulong to, byte[] data) { Out.Add((to, data)); _udp?.Send(_at, data); }
        public void Pump() { }
        public bool TryReceive(out ulong from, out byte[] data)
        {
            bool any = In.TryDequeue(out var m);
            (from, data) = any ? m : (0, []);
            return any;
        }
        public string Describe(ulong addr) => addr.ToString();
        public ulong Person(ulong addr) => addr;
        public void Dispose() { _udp?.Dispose(); _there?.Dispose(); }
    }

    /// <summary>A socket that someone could read: what comes in is thrown away once it is full.</summary>
    private static Socket Sink()
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return s;
    }

    public static void Measure(Action<bool, string> check)
    {
        const int runs = 5;
        string Spread(IEnumerable<double> of, string format) { var l = of.Order().ToList(); return $"{l[l.Count / 2].ToString(format)} ({l[0].ToString(format)} to {l[^1].ToString(format)})"; }

        // What Windows takes for one: on the sending thread.
        double one;
        using (var from = new UdpClient(0))
        using (var there = Sink())
        {
            var times = new List<double>();
            for (int k = 0; k < runs; k++)
            {
                long t = Stopwatch.GetTimestamp();
                for (int i = 0; i < 300; i++) from.Send(Box, Box.Length, (IPEndPoint)there.LocalEndPoint!);
                times.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds / 300);
            }
            one = times.Order().ElementAt(runs / 2);
        }

        foreach (bool udp in new[] { true, false }) foreach (bool bundles in new[] { false, true }) Frames(16, bundles, udp); // warm up
        Console.WriteLine();
        Console.WriteLine($"a host's frame, {runs} runs of 100, the middle one (lowest to highest)      one by one                   bundled");
        foreach (int friends in new[] { 16, 3 })
        {
            var (before, now) = (new List<(double Ms, double Packets, double Bytes)>[2], new List<(double Ms, double Packets, double Bytes)>[2]);
            for (int way = 0; way < 2; way++)
            {
                (before[way], now[way]) = ([], []);
                for (int k = 0; k < runs; k++) { before[way].Add(Frames(friends, false, way == 0)); now[way].Add(Frames(friends, true, way == 0)); }
            }
            void Row(string what, Func<List<(double Ms, double Packets, double Bytes)>, string> cell) => Console.WriteLine($"{friends,2} friends, {what,-54} {cell(before[0]),-28} {cell(now[0])}");
            Row("packets (over Steam: calls on the main thread)", l => $"{l[0].Packets:F1}");
            Row("bytes, with 28 for each packet's IP and UDP header", l => $"{l[0].Bytes + 28 * l[0].Packets:F0}");
            Row("main thread over UDP, ms", l => Spread(l.Select(r => r.Ms), "F3"));
            Console.WriteLine($"{friends,2} friends, {"main thread over Steam without Steam's own part, ms",-54} {Spread(before[1].Select(r => r.Ms), "F3"),-28} {Spread(now[1].Select(r => r.Ms), "F3")}");
            Row($"sending thread over UDP, {one * 1000:F1} us a packet, ms", l => $"{l[0].Packets * one:F3}");
            var (alone, together) = (FriendFrames(friends, false), FriendFrames(friends, true));
            Console.WriteLine($"{friends,2} friends, {"one of them: packets",-54} {alone.Packets,-28:F2} {together.Packets:F2}");
            Console.WriteLine($"{friends,2} friends, {"one of them: bytes, with 28 for each packet",-54} {alone.Bytes + 28 * alone.Packets,-28:F1} {together.Bytes + 28 * together.Packets:F1}");
            if (friends == 16) check(now[0][0].Packets * 5 < before[0][0].Packets, "bundles: not even a fifth of the packets with 16 friends");
        }
    }
}
