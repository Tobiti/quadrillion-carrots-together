// A connection that is away for longer than the timeout and comes back (Net.HoldMs), for linkcheck: who was in the host's world goes on
// there, and everything said meanwhile arrives once and in order. In every other case they connect again, which loads the world again.
namespace Qcmp;

internal static class HoldChecks
{
    /// <summary>A host and its friends, all in its world. Everyone says something ten times a second, whether the others hear it or not.</summary>
    private sealed class Play
    {
        public readonly Session S;
        /// <summary>The connections that are cut: [from, to].</summary>
        public readonly bool[,] Cut;
        /// <summary>What each game heard from each other one; what each said. By game, not by player number.</summary>
        public readonly List<int>[,] Got;
        public readonly List<int>[] Said;
        /// <summary>The door as each game has it.</summary>
        public readonly byte[]?[] Door;
        public readonly List<byte[]>[] Others;
        public readonly List<string>[] Seen;
        public bool Talking = true;
        private readonly int _n;
        private int _from, _frame;

        public Play(int friends)
        {
            _n = friends + 1;
            (Cut, Got, Said) = (new bool[_n, _n], new List<int>[_n, _n], new List<int>[_n]);
            (Door, Others, Seen) = (new byte[]?[_n], new List<byte[]>[_n], new List<string>[_n]);
            for (int i = 0; i < _n; i++) (Said[i], Others[i], Seen[i]) = ([], [], []);
            for (int i = 0; i < _n * _n; i++) Got[i / _n, i % _n] = [];
            S = new Session(friends) { Seen = (from, _, _) => _from = from, Lose = (to, _) => Cut[_from, to], EachFrame = Frame };
            for (int i = 0; i < _n; i++) Joins(i);
            S.Run(1500);
        }

        public Net Host => S.Games[0];

        /// <summary>Game i is in the world, and hears what the others say. Also for one that was started again.</summary>
        public void Joins(int i)
        {
            var g = S.Games[i];
            g.InItsWorld = () => true;
            g.ShouldRelay = p => Messages.Event(p[0]) is { Way: Way.Everyone };
            g.OnEvent = (origin, p) =>
            {
                if (p[0] == (byte)Ev.ToolUnlocked) Got[i, BitConverter.ToInt32(p, 1) / 1_000_000].Add(BitConverter.ToInt32(p, 1));
                else if (p[0] == (byte)Ev.DoorState) Door[i] = p;
                else Others[i].Add(p);
            };
        }

        private void Frame(Net g)
        {
            int i = Array.IndexOf(S.Games, g);
            if (g.IsHost) { _frame++; foreach (var p in g.Peers.Values) p.HasWorld = true; }
            foreach (var p in g.Peers.Values)
            {
                var now = $"{p.Id} {(p.Away ? "away" : "here")}";
                if (Seen[i].FindLast(x => x.StartsWith($"{p.Id} ")) != now) Seen[i].Add(now);
            }
            if (Talking && _frame % 10 == i && g.Connected) Say(i);
        }

        public void Say(int i)
        {
            int what = i * 1_000_000 + Said[i].Count;
            Said[i].Add(what);
            S.Games[i].SendEvent([(byte)Ev.ToolUnlocked, .. BitConverter.GetBytes(what)]);
        }

        public void UseDoor(int i, bool open)
        {
            byte[] p = [(byte)Ev.DoorState, 1, (byte)'d', open ? (byte)1 : (byte)0, .. new byte[16]];
            Door[i] = p;
            S.Games[i].SendEvent(p);
        }

        /// <summary>Nothing gets through to or from this game.</summary>
        public void Line(int i, bool up) { for (int k = 0; k < _n; k++) Cut[i, k] = Cut[k, i] = !up; }

        /// <summary>After all had time to arrive: what is missing, came twice or in another order.</summary>
        public string Wrong()
        {
            Talking = false;
            S.Run(3000);
            Talking = true;
            var bad = new List<string>();
            for (int i = 0; i < _n; i++)
                for (int k = 0; k < _n; k++)
                    if (i != k && !Got[i, k].SequenceEqual(Said[k])) bad.Add($"game {i} heard {Got[i, k].Count} of {Said[k].Count} from {k}");
            return string.Join("; ", bad);
        }

        public string Reconnects => string.Join(" ", S.Games.Skip(1).Select(g => g.Reconnects));
    }

    public static void Run(Action<bool, string> check)
    {
        foreach (int s in new[] { 5, 20, 60, 110, 130 })
        {
            var p = new Play(2);
            p.Line(1, false);
            p.S.Run(s * 1000);
            bool heldThere = p.S.Games[1].Away, connected = p.S.Games[1].Connected;
            var seen = string.Join(", ", p.Seen[2]);
            p.Line(1, true);
            p.S.Run(3000);
            var (wrong, after) = (s < 120 ? p.Wrong() : "", string.Join(", ", p.Seen[2].Where(x => x.StartsWith("1 "))));
            bool held = s is > 15 and < 120;
            check(wrong == "" && p.Reconnects == (s < 120 ? "0 0" : "1 0") && heldThere == held && connected == s < 120
                && (!held || after == "1 here, 1 away, 1 here") && p.Host.Peers.Count == 2 && p.S.Games[2].Peers.Count == 2,
                $"{s} s without a connection: {(s < 120 ? "goes on in the same world, all that was said arrives once and in order" : "the world is loaded again")}; the other friend sees: {after} {wrong}");
        }

        {
            var p = new Play(3);
            p.Line(1, false);
            p.S.Run(10_000);
            p.Line(2, false);
            p.S.Run(30_000);
            p.Line(1, true);
            p.S.Run(20_000);
            p.Line(2, true);
            p.S.Run(3000);
            check(p.Wrong() is "" && p.Reconnects == "0 0 0", "two away at once, for 40 and 50 s: " + p.Wrong());
        }

        // A lot was said before the connection was known to be gone, and while it was. It doesn't come one by one.
        {
            var p = new Play(2);
            p.S.Delay = (_, _) => 30;
            p.S.Run(1000);
            p.Line(1, false);
            for (int s = 0; s < 600; s++)
            {
                for (int i = 0; i < 2; i++) p.Say(i);
                p.S.Run(100);
            }
            var (fromHost, toHost) = (p.Said[0].Count, p.Said[1].Count);
            p.Line(1, true);
            int ms = 0;
            for (; ms < 30_000 && (p.Got[1, 0].Count < fromHost || p.Got[0, 1].Count < toHost); ms += 50) p.S.Run(50);
            check(ms < 2000 && p.Wrong() is "", $"60 s with {fromHost} and {toHost} events on a line of 100 ms: all of them are there after {ms} ms {p.Wrong()}");
        }

        // Only one direction is broken. Whoever isn't heard doesn't know it, as the host goes silent for them only then.
        foreach (bool up in new[] { true, false })
        {
            var p = new Play(2);
            (p.Cut[1, 0], p.Cut[0, 1]) = (up, !up);
            p.S.Run(40_000);
            (p.Cut[1, 0], p.Cut[0, 1]) = (false, false);
            p.S.Run(5000);
            check(p.Wrong() is "" && p.Reconnects == "0 0", $"nothing {(up ? "to" : "from")} the host for 40 s: " + p.Wrong());
        }

        // A bad line on top: packets get lost, come twice and out of order, and it breaks again and again.
        {
            var rng = new Random(5);
            var p = new Play(3);
            var (lose, seen) = (p.S.Lose, p.S.Seen!);
            p.S.Lose = (to, type) => lose(to, type) || rng.Next(20) == 0;
            p.S.Delay = (_, _) => rng.Next(60);
            p.S.Seen = (from, to, data) => { seen(from, to, data); if (!lose(to, 0) && rng.Next(20) == 0) p.S.Forge((ulong)from + 1, to, data); };
            for (int i = 0; i < 25; i++)
            {
                int who = rng.Next(1, 4);
                p.Line(who, false);
                p.S.Run(rng.Next(1000, 90_000));
                if (rng.Next(3) > 0) p.Line(who, true);
                p.S.Run(rng.Next(100, 20_000));
                for (int k = 1; k < 4; k++) p.Line(k, true);
                p.S.Run(rng.Next(3000, 20_000)); // long enough to hear each other, or two breaks are one that is too long
            }
            p.S.Run(10_000);
            check(p.Wrong() is "" && p.Reconnects == "0 0 0" && p.Said[1].Count > 1000, $"25 breaks on a bad line: all of {p.Said.Sum(x => x.Count)} events once and in order {p.Wrong()} {p.Reconnects}");
        }

        // What each message is worth then (the column Gap).
        {
            var p = new Play(2);
            var (host, one) = (p.Host, p.S.Games[1]);
            p.Line(1, false);
            p.S.Run(1000);
            one.SendEvent([(byte)Ev.PropTakeAsk, 6, 0, 0, 0, one.MyId]); // nobody knows yet that the line is cut
            host.SendEvent([(byte)Ev.BossEffect, .. new byte[21]]);
            p.S.Run(16_000);
            one.SendEvent([(byte)Ev.PropTakeAsk, 7, 0, 0, 0, one.MyId]);
            one.SendEvent([(byte)Ev.Chat, 1, (byte)'x']);
            host.SendEvent([(byte)Ev.BossEffect, .. new byte[21]]);
            p.UseDoor(1, true);
            p.S.Run(20_000);
            p.UseDoor(0, false);
            p.S.Run(5000);
            p.Line(1, true);
            p.S.Run(3000);
            check(p.Others[0] is [[(byte)Ev.Chat, ..]] && p.Others[1].Count == 0 && p.Others[2].Count == 3 && p.Reconnects == "0 0",
                "what was good for that moment only isn't kept for who is away, the others have it");
            check(p.Door.All(d => d != null && d.AsSpan().SequenceEqual(p.Door[0])), "both used the same door meanwhile: it is the same in every game");
            one.SendEvent([(byte)Ev.PropTakeAsk, 8, 0, 0, 0, one.MyId]);
            host.SendEvent([(byte)Ev.BossEffect, .. new byte[21]]);
            p.S.Run(1000);
            check(p.Others[0].Count == 2 && p.Others[1].Count == 1, "and after the break it counts again");

            // Used again right after the break, on a line so slow that what the host did during it comes only after that.
            p.Line(1, false);
            p.S.Run(20_000);
            p.UseDoor(0, true);
            p.S.Delay = (_, _) => 400;
            p.Line(1, true);
            for (int ms = 0; ms < 5000 && p.Host.Peers[1].Away; ms += 50) p.S.Run(50);
            p.S.Run(100);
            p.UseDoor(1, false);
            p.S.Run(5000);
            p.S.Delay = (_, _) => 0;
            check(p.Door.All(d => d!.AsSpan().SequenceEqual(p.Door[0])), "the door was used again before all from the break was there: it is the same in every game");
            p.Line(1, false);
            p.S.Run(1000);
            host.SendEventTo(1, [(byte)Ev.WorldSnapshot]);
            p.S.Run(20_000);
            p.Line(1, true);
            p.S.Run(3000);
            check(p.Reconnects == "1 0", "something that can't come late was on its way: the world is loaded again");
        }

        // Too much for one who is away, on either side.
        foreach (int who in new[] { 0, 1 })
        {
            var p = new Play(2);
            p.Line(1, false);
            p.S.Run(20_000);
            bool kept = p.Host.Peers.Values.Count(x => x.Away) == 1 && p.S.Games[1].Away;
            for (int i = 0; i < 100; i++) p.S.Games[who].SendEvent([(byte)Ev.Emotes, .. new byte[50_000]]);
            p.S.Run(1000);
            kept &= who == 0 ? p.Host.Peers.Count == 1 && p.S.Games[1].Away : p.Host.Peers.Count == 2 && !p.S.Games[1].Connected;
            p.Line(1, true);
            p.S.Run(3000);
            check(kept && p.Reconnects == "1 0" && p.Host.Peers.Count == 2, $"too much is waiting for {(who == 0 ? "a friend" : "the host")}: given up, and the world is loaded again");
        }

        // Somebody isn't where a place could be kept for them.
        foreach (var (why, prepare) in new (string, Action<Play>)[]
        {
            ("their game isn't in the host's world", p => p.S.Games[1].InItsWorld = () => false),
            ("the host changed its world", p => p.Host.Drop(1)),
            ("that is turned off", _ => Net.HoldMs = 0),
        })
        {
            var p = new Play(2);
            p.Line(1, false);
            p.S.Run(14_000);
            prepare(p);
            p.S.Run(6000);
            p.Line(1, true);
            p.S.Run(3000);
            check(p.Reconnects == "1 0", $"{why}: the world is loaded again");
            Net.HoldMs = 120_000;
        }
        {
            var p = new Play(2);
            bool? anew = null;
            p.S.Games[1].OnReconnected = fresh => anew = fresh;
            p.Line(1, false);
            p.S.Run(20_000);
            p.S.Games[0] = p.S.Start(0);
            p.Joins(0);
            p.S.Run(10_000);
            bool away = p.S.Games[1].Away;
            p.Line(1, true);
            p.S.Run(3000);
            check(away && anew == true && p.Reconnects == "1 1", "the host's game started again meanwhile: the world is loaded again");
        }
        {
            var p = new Play(2);
            p.Line(1, false);
            p.S.Run(20_000);
            p.UseDoor(0, true);
            p.Line(1, true);
            p.S.Run(3000);
            p.S.Games[1] = p.S.Start(1);
            p.Joins(1);
            p.S.Run(3000);
            p.UseDoor(1, false);
            p.Door[1] = null;
            p.S.Run(1000);
            check(p.Door[1] == null && p.Door[0]![3] == 0 && p.Host.Peers.Count == 2, "one who was away starts their game again: what they do isn't said back to them any more");
        }
        {
            var p = new Play(2);
            p.Line(1, false);
            p.S.Run(20_000);
            p.Host.Remove(1);
            p.S.Run(1000);
            p.Line(1, true);
            p.S.Run(3000);
            check(p.S.Games[1] is { Connected: false, Refused: Net.Refusal.Removed } && p.Host.Peers.Count == 1, "removed by the host meanwhile: told so when the connection is there again");
        }

        // Strangers, and someone who got the address of the one who is away. Addresses: the host 1, its friends 2 and 3.
        {
            var p = new Play(2);
            uint number = 0;
            var seen = p.S.Seen!;
            int asked = 0, resets = 0;
            p.S.Seen = (from, to, data) =>
            {
                seen(from, to, data);
                foreach (var m in data[0] == (byte)MsgType.Bundle ? Bundle.Split(data) : [data])
                {
                    if (from == 1 && m[0] == (byte)MsgType.Back) number = BitConverter.ToUInt32(m, 2);
                    if (from == 0 && to == 1 && m[0] == (byte)MsgType.Back) asked++;
                    if (from == 0 && to == 1 && m[0] == (byte)MsgType.Reset) resets++;
                }
            };
            byte[] Back(byte id, uint n) => [(byte)MsgType.Back, id, .. BitConverter.GetBytes(n), 0, 0, 0, 0];
            bool Kept() { p.S.Run(200); return p.Host.Peers[1] is { Away: true, Name: "name1" } && p.Host.Peers.Count == 2; }
            // Once for real, to know the number.
            p.Line(1, false); p.S.Run(20_000); p.Line(1, true); p.S.Run(3000);
            bool right = number != 0 && p.Reconnects == "0 0";
            p.Line(1, false);
            p.S.Run(20_000);
            (asked, resets) = (0, 0);
            byte[] state = [(byte)MsgType.State, 1, 255, 255, .. new byte[19]];
            byte[] speech = [(byte)MsgType.Event, .. BitConverter.GetBytes((uint)p.Said[1].Count), 1, 0, 1, 3, 0, (byte)Ev.Chat, 1, (byte)'x'];
            p.S.Forge(2, 0, state);
            p.S.Forge(2, 0, speech);
            check(right && Kept() && asked == 1 && resets == 0 && p.Others[0].Count == 0, "from the address of the one who is away: nothing counts, it is asked for the number");
            p.S.Forge(2, 0, Back(1, number ^ 1));
            p.S.Forge(2, 0, Back(2, number));
            check(Kept() && resets > 0, "a wrong number doesn't get the place");
            p.S.Forge(3, 0, Back(1, number));
            p.S.Forge(77, 0, Back(1, number));
            check(Kept(), "nor does the right one from another address");
            byte[] hello = [(byte)MsgType.Hello, Net.ProtocolVersion, 5, .. "name1"u8, 9, .. "linkcheck"u8, .. new byte[32], .. BitConverter.GetBytes(number), 0];
            p.S.Lose = (to, _) => to > 2;
            p.S.Forge(77, 0, hello);
            p.S.Run(200);
            check(p.Host.Peers.Count == 3 && p.Host.Peers[1].Away && p.Host.Peers[3] is { Name: "name1", Away: false }, "the same name and number from another address: a new player, the place stays kept");
        }

        // A full game.
        {
            int limit = Net.ClientLimit;
            Net.ClientLimit = 2;
            var p = new Play(3);
            p.S.Run(6000);
            int late = Enumerable.Range(1, 3).Single(i => !p.S.Games[i].Connected);
            var (a, b) = late == 1 ? (2, 3) : late == 2 ? (1, 3) : (1, 2);
            p.Line(late, false);
            p.Line(a, false);
            p.S.Run(2000);
            p.Line(b, false);
            p.S.Run(20_000);
            bool kept = p.Host.Peers.Values.Count(x => x.Away) == 2;
            p.Line(late, true);
            p.S.Run(7000);
            bool given = p.S.Games[late].Connected && p.Host.Peers.Count == 2 && p.Host.Peers.Values.Any(x => x.Name == "name" + b && x.Away);
            p.Line(b, true);
            p.S.Run(2000);
            p.Line(a, true);
            p.S.Run(7000);
            check(kept && given && p.S.Games[a].Refused == Net.Refusal.Full && p.S.Games[b] is { Connected: true, Reconnects: 0 },
                "a full game: who comes gets the place of the one who is away longest, and only that one");
            Net.ClientLimit = limit;
        }

        // Leaving is no break, also if the word of it gets lost twice.
        {
            var p = new Play(2);
            int byes = 0;
            var lose = p.S.Lose;
            p.S.Lose = (to, type) => lose(to, type) || type == MsgType.Bye && byes++ < 2;
            p.S.Games[1].Dispose();
            p.S.EachFrame = null;
            p.S.Run(50);
            check(p.Host.Peers.Count == 1, "who leaves is gone at once");
        }
    }
}
