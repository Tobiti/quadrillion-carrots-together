// The harvest contest (ContestNode.cs) between a host and some clients. No game needed:
//   dotnet run -c Release --project harness/contestcheck
// Every PC here has a clock of its own, and the network does what the real one (Net.cs) can do: any delay, silence that is over soon,
// silence after which someone counts as away, a connection that is lost and made again with another id, a game that is started anew.
using System.Text;
using Qcmp;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) bad++; }
const ContestNode.Phase None = ContestNode.Phase.None, On = ContestNode.Phase.On, Over = ContestNode.Phase.Over;
const string Begins = "Harvest contest: whoever gets the most carrots out of the ground before the time is up wins.",
    Stopped = "The host stopped the harvest contest.", NoCarrot = "The harvest contest is over. Nobody harvested a carrot.";
const int Long = 60_000;

// ---------------------------------------------------------------- from the start to the end

{
    var s = new Sim(3);
    var (h, a, b, c) = (s.All[0], s.All[1], s.All[2], s.All[3]);
    a.Harvested = 5000; // before it
    Check(h.Node.CanStart && !a.Node.CanStart && !a.Node.Start(Long), "only the host starts it");
    Check(!h.Node.Start(0) && !h.Node.Start(-5) && !h.Node.Start(ContestNode.MaxMs + 1), "not for no time at all, nor for longer than an hour");
    Check(h.Node.Start(Long) && !h.Node.CanStart && h.Node.Running, "it starts");
    s.Run(1000);
    Check(s.All.All(p => p.Node.Shown == On && p.Node.StartsIn is 4 or 5 && p.Said.SequenceEqual([Begins])), "everyone counts down the same seconds, and has read it once");
    Check(s.All.All(p => p.Node.Ranking.Count == 4 && p.Node.Ranking.All(e => e is { Here: true, Sum: 0, Place: 1 })), "all four are in the list");
    s.Run(3000);
    a.Harvested += 30;
    s.Run(1500);
    Check(s.All.All(p => p.Node.StartsIn == 0 && p.Node.Left is 59 or 60), $"it runs ({string.Join(" ", s.All.Select(p => p.Node.Left))} s left)");
    h.Harvested += 3; a.Harvested += 7; b.Harvested += 5;
    s.Run(2500);
    Check(s.All.All(p => p.List() == "1 P1 7, 2 P2 5, 3 P0 3, 4 P3 0"), $"the same ranking everywhere, without what was harvested before the start ({c.List()})");
    Check(!h.Node.Start(Long) && h.Node.Number == 1, "a second press while it runs does nothing");
    s.Run(50_000);
    Check(s.All.All(p => p.List() == "1 P1 7, 2 P2 5, 3 P0 3, 4 P3 0" && p.Node.Shown == On), "it stays like that");
    s.Run(7500);
    Check(s.All.All(p => p.Node.Shown == Over && p.Said[^1] == "P1 wins the harvest contest! Carrots: 7" && p.Said.Count == 2), "everyone is told once who won");
    h.Harvested += 100; a.Harvested += 100;
    s.Run(5000);
    Check(s.All.All(p => p.Node.Shown == Over && p.List() == "1 P1 7, 2 P2 5, 3 P0 3, 4 P3 0"), "what comes after the end doesn't count");
    s.Run(10_000);
    Check(s.All.All(p => p.Node.Shown == None && p.Said.Count == 2), "the result is gone after 15 seconds");
    int sent = s.Sent;
    s.Run(60_000);
    Check(s.Sent == sent, "and nobody sends anything any more");
}

// Their clocks say something else, and the way is long for some: all have the same time.
{
    var s = new Sim(3) { Jitter = 150 };
    var (h, a, b, c) = (s.All[0], s.All[1], s.All[2], s.All[3]);
    (a.Delay, b.Delay, c.Delay) = (10, 400, 900);
    s.Steady = 10; // carrots a second each, from now to the end of all days
    h.Node.Start(Long);
    s.Run(30_000);
    Check(s.All.All(p => Math.Abs(p.Node.Left - 35) <= 2), $"the clocks go alike in spite of the delay ({string.Join(" ", s.All.Select(p => p.Node.Left))})");
    var shown = s.All.Select(p => p.Node.Left).ToArray();
    bool back = false;
    for (int i = 0; i < 300; i++)
    {
        s.Run(100);
        for (int k = 0; k < 4; k++) { back |= p(k) > shown[k]; shown[k] = p(k); }
        int p(int k) => s.All[k].Node.Left;
    }
    Check(!back, "and none of them ever goes back up");
    s.Run(ContestNode.CountdownMs + 5000);
    Check(s.All.All(p => p.Node.Shown == Over) && h.Node.Ranking.All(e => e.Sum is >= 595 and <= 605),
        $"who harvests as much has as much at the end, however far away ({h.List()})");
    Check(s.All.All(p => p.List() == h.List()), "and all see the same end");
}

// The line gets slow in the middle: what is said later is not taken for the better clock.
{
    var s = new Sim(1);
    var (h, a) = (s.All[0], s.All[1]);
    h.Node.Start(Long);
    s.Run(20_000);
    a.Delay = 2500;
    s.Run(10_000);
    Check(Math.Abs(a.Node.Left - h.Node.Left) <= 1, $"a line that gets slow doesn't put the clock back ({a.Node.Left}, {h.Node.Left})");
}

// The last carrot before the end, and its number still on its way.
{
    var s = new Sim(2);
    var (h, a, b) = (s.All[0], s.All[1], s.All[2]);
    a.Delay = b.Delay = 600;
    h.Node.Start(Long + 500); // in the middle between two of the sums that they send every second
    s.Run(10_000);
    s.RunUntil(() => a.Node.Left == 0);
    Check(h.Node.Shown == On && h.Node.Left == 0, "the time is over, and the host waits for the last numbers");
    Check(a.Node.Own == 0, "nothing harvested yet");
    s.Run(800);
    Check(h.Node.Shown == Over, "not longer than they take");
    var late = s.Join("P3");
    s.Run(1500);
    Check(late.Node.Shown == Over && late.List() == h.List() && !h.List().Contains("P3") && late.Said.Count == 1, "who comes now sees the result, and isn't in it");

    s = new Sim(2);
    (h, a, b) = (s.All[0], s.All[1], s.All[2]);
    a.Delay = b.Delay = 600;
    h.Node.Start(Long);
    s.RunUntil(() => h.Node.Left == 0);
    a.Harvested += 9; // 600 ms behind the host: for a it isn't over
    s.RunUntil(() => a.Node.Left == 0);
    s.Run(200);
    b.Harvested += 50; // too late
    s.Run(3000);
    Check(s.All.All(p => p.List() == "1 P1 9, 2 P0 0, 2 P2 0" && p.Said[^1].StartsWith("P1 wins")), $"a carrot in the last moment counts, one after it doesn't ({h.List()})");

    s = new Sim(2);
    (h, a, b) = (s.All[0], s.All[1], s.All[2]);
    h.Node.Start(Long);
    s.Run(10_000);
    b.Harvested = 4;
    s.Run(54_000);
    b.Frozen = true; // its game stands still, as it does while it loads
    s.RunUntil(() => h.Node.Left == 0);
    s.Run(ContestNode.LastSumsMs - 300);
    bool waits = h.Node.Shown == On;
    s.Run(600);
    Check(waits && h.Node.Shown == Over && h.List().StartsWith("1 P2 4"), "for one who says nothing the host waits 3 seconds, and takes the last number it has");
    b.Frozen = false;
    s.Run(2000);
    Check(b.Node.Shown == Over && b.List() == h.List() && b.Said.Count == 2, "and that one sees the result too");
}

// ---------------------------------------------------------------- coming and going

{
    var s = new Sim(2);
    var (h, a, b) = (s.All[0], s.All[1], s.All[2]);
    h.Node.Start(5 * Long);
    s.Run(6000);
    a.Harvested += 40; h.Harvested += 10;
    s.Run(10_000);
    var c = s.Join("P3", harvested: 777, inWorld: false);
    s.Run(1500);
    c.Harvested += 20; // in a world of its own
    Check(c.Node.Shown == On && c.List() == h.List() && h.List().EndsWith("P3 0") && c.Said.SequenceEqual([Begins]), $"who comes in the middle takes part from zero ({h.List()})");
    c.InWorld = true;
    s.Run(1000);
    c.Harvested += 6;
    s.Run(3000);
    Check(s.All.All(p => p.List() == "1 P1 40, 2 P0 10, 3 P3 6, 4 P2 0"), $"and what it harvests in this world counts ({h.List()})");
    Check(c.Node.Left == h.Node.Left || Math.Abs(c.Node.Left - h.Node.Left) == 1, "with the time that is left for all");

    s.Leave(a);
    s.Run(1500);
    Check(s.All.All(p => p.Node.Ranking[0] is { Place: 1, Id: ContestNode.Gone, Here: false, Name: "P1", Sum: 40 }), "who leaves stays in the ranking, greyed");
    Check(a.Node.Shown == None && a.Said.Count == 1, "and sees nothing more of it, without a word");
    var d = s.Join("P4");
    Check(d.Id == 1, "someone else gets the id");
    s.Run(1500);
    d.Harvested += 1;
    s.Run(2500);
    Check(h.List() == "1 P1 40, 2 P0 10, 3 P3 6, 4 P4 1, 5 P2 0", $"and only a place of their own ({h.List()})");
    var a2 = s.Join("P1", harvested: 3); // the game was started anew
    s.Run(1500);
    a2.Harvested += 2;
    s.Run(2500);
    Check(a2.Id != 1 && s.All.All(p => p.List() == "1 P1 42, 2 P0 10, 3 P3 6, 4 P4 1, 5 P2 0") && h.Node.Ranking[0].Here, $"who comes back goes on from there ({h.List()})");

    s.Reconnect(b); // a new connection in the same game
    b.Harvested += 8;
    s.Run(3000);
    b.Harvested += 1;
    s.Run(2500);
    Check(h.List().Contains("P2 1"), $"also over a new connection: what was harvested without one doesn't count ({h.List()})");
    Check(b.Said.Count(t => t == Stopped) == 0 && h.Said.Count == 1, "nobody is told that it stopped");
}

// Nothing is heard of someone for a while, but the connection holds.
{
    var s = new Sim(2);
    var (h, a, b) = (s.All[0], s.All[1], s.All[2]);
    h.Node.Start(3 * Long);
    s.Run(10_000);
    a.Harvested += 5;
    s.Run(2000);
    s.Cut(a);
    s.Run(8000);
    a.Harvested += 5;
    Check(a.Node.Shown == On, "a short silence is not worth a word");
    s.Run(12_000);
    Check(a.Node.Shown == None && !h.Node.Ranking.First(e => e.Name == "P1").Here && h.List().StartsWith("1 P1 5"), "a long one: out of sight there, greyed for the others");
    a.Harvested += 5;
    s.Mend(a);
    s.Run(3000);
    Check(s.All.All(p => p.Node.Shown == On && p.List() == "1 P1 15, 2 P0 0, 2 P2 0") && a.Said.Count == 1, $"back again, all of it counts ({h.List()})");
    Check(Math.Abs(a.Node.Left - h.Node.Left) <= 1, "and the clock is right");

    s.Cut(a);
    s.Run(20_000);
    a.Harvested += 100;
    s.RunUntil(() => h.Node.Left == 0);
    long end = s.Now;
    s.RunUntil(() => h.Node.Shown == Over);
    Check(h.List().StartsWith("1 P1 15") && s.Now - end < 500, $"away at the end: nobody waits, the last number counts ({s.Now - end} ms)");
    s.Run(5000);
    s.Mend(a);
    s.Run(1500);
    Check(a.Node.Shown == Over && a.List() == h.List() && a.Said[^1].StartsWith("P1 wins"), "back while the result is there: it is there too");
    s.Run(10_000);
    Check(s.All.All(p => p.Node.Shown == None), "and goes with the others'");

    h.Node.Start(Long);
    s.Run(10_000);
    s.Cut(a);
    s.Run(20_000);
    h.Node.Stop();
    s.Run(1000);
    s.Mend(a);
    int said = a.Said.Count, sent = a.Sent;
    s.Run(60_000);
    Check(a.Node.Shown == None && a.Said.Count == said && a.Sent == sent, "stopped meanwhile: it doesn't come back, and a doesn't go on sending");
}

// ---------------------------------------------------------------- the ends that are not the end

{
    var s = new Sim(2);
    var (h, a, b) = (s.All[0], s.All[1], s.All[2]);
    h.Node.Start(Long);
    s.Run(20_000);
    a.Node.Stop();
    s.Run(500);
    Check(h.Node.Shown == On, "a client can't stop it");
    h.Node.Stop();
    s.Run(300);
    Check(s.All.All(p => p.Node.Shown == None && p.Said.SequenceEqual([Begins, Stopped])), "the host stops it: gone everywhere at once, and said");
    h.Node.Stop();
    Check(h.Said.Count == 2, "there is nothing to stop any more");

    h.Node.Start(Long); // two in a row
    h.Node.Stop();
    Check(h.Node.Start(Long), "stopped and started again at once");
    s.Run(300);
    Check(s.All.All(p => p.Node.Shown == On && p.Node.Number == h.Node.Number && p.Node.StartsIn == 5), "and everyone is in the new one");
    s.Run(10_000);
    a.Harvested += 30;
    s.RunUntil(() => h.Node.Shown == Over);
    a.Delay = 800;
    s.Run(3000);
    Check(h.Node.CanStart, "the next can begin while the result is still there");
    a.Harvested += 1000;
    h.Node.Start(Long);
    h.Node.Counted(1, Sum(h.Node.Number - 1, 30));
    s.Run(7000);
    h.Node.Counted(1, Sum(h.Node.Number - 1, 31));
    s.Run(1000);
    Check(s.All.All(p => p.Node.Shown == On && p.List() == "1 P0 0, 1 P1 0, 1 P2 0"), $"it begins at zero, whatever still comes from the one before ({h.List()})");

    h.InWorld = false; // the main menu, or another world
    s.Run(1500);
    Check(s.All.All(p => p.Node.Shown == None && p.Said[^1] == Stopped), "the host leaves its world: over");
    Check(!h.Node.CanStart, "and none can begin there");
    h.InWorld = true;
    h.Node.Start(Long);
    s.Run(20_000);
    int said = a.Said.Count;
    s.HostGone();
    s.Run(200);
    Check(a.Node.Shown == None && b.Node.Shown == None && a.Said.Count == said, "the host is gone: over, without noise");
    h.Node.Forget();
    Check(h.Node.Shown == None, "for the host too, when the session ends");
}

{
    var s = new Sim(1);
    var (h, a) = (s.All[0], s.All[1]);
    s.Cut(a);
    s.Run(16_000);
    Check(!h.Node.CanStart && !h.Node.Start(Long), "not with someone who is away");
    s.Mend(a);
    s.Run(500);
    Check(h.Node.CanStart, "but when they are back");
    h.Counts = false;
    Check(!h.Node.CanStart && !h.Node.Start(Long), "not in a game that can't count (Groups.Tally)");
    h.Counts = true;
    s.Leave(a);
    Check(!h.Node.CanStart && !h.Node.Start(Long), "not alone");
}

// ---------------------------------------------------------------- who wins

{
    var s = new Sim(4);
    var h = s.All[0];
    h.Node.Start(Long);
    s.Run(6000);
    foreach (var (p, n) in s.All.Zip([12, 30, 12, 30, 1])) p.Harvested += n;
    s.Run(3000);
    Check(s.All.All(p => p.List() == "1 P1 30, 1 P3 30, 3 P0 12, 3 P2 12, 5 P4 1"), $"the same number is the same place ({h.List()})");
    s.RunUntil(() => h.Node.Shown == Over);
    s.Run(500);
    Check(s.All.All(p => p.Said[^1] == "The harvest contest ends in a tie: P1, P3. Carrots: 30") && h.Node.Winners.Count() == 2, "a tie is a tie");

    h.Node.Start(Long);
    s.Run(7000);
    s.RunUntil(() => h.Node.Shown == Over);
    s.Run(500);
    Check(s.All.All(p => p.Said[^1] == NoCarrot) && !h.Node.Winners.Any(), "nobody harvested, nobody won");
}

{
    var s = new Sim(16);
    var h = s.All[0];
    h.Node.Start(Long);
    s.Run(6000);
    foreach (var p in s.All) p.Harvested += 100 - p.Id;
    s.Run(3000);
    Check(s.All.All(p => p.Node.Ranking.Count == 17 && p.List() == h.List()), "with seventeen players too");
    string Shown(Pc p) => string.Join(" ", p.Node.ToShow().Select(e => e.Place));
    Check(Shown(h) == "1 2 3 4 5" && Shown(s.All[4]) == "1 2 3 4 5" && Shown(s.All[11]) == "1 2 3 4 5 12", $"the first five and oneself are shown ({Shown(s.All[11])})");
    Check(string.Join(" ", s.All[11].Node.ToShow(3).Select(e => e.Place)) == "1 2 3 12" && s.All[1].Node.ToShow(3).Count() == 3, "or fewer, where there is less room, and oneself all the same");
    Check(h.Node.LeftPart is > 0.9f and < 1 && Math.Abs(s.All[11].Node.LeftPart - h.Node.LeftPart) < 0.05f, $"and how much of the time is left ({h.Node.LeftPart:0.000})");
    foreach (var p in s.All) p.Harvested += p.Id; // all alike
    s.RunUntil(() => h.Node.Shown == Over);
    Check(h.Said[^1] == "The harvest contest ends in a tie: P0, P1, P2, P3, P4, .... Carrots: 100", $"and a tie of all isn't a list of all ({h.Said[^1]})");
}

// ---------------------------------------------------------------- what another PC can make up

{
    var s = new Sim(2);
    var (h, a, b) = (s.All[0], s.All[1], s.All[2]);
    BinaryReader Told(int sum, int number = 1) => Sum(number, sum);
    byte[] Raw(int number, int sum, byte last) => [(byte)Ev.ContestCount, .. BitConverter.GetBytes(number), .. BitConverter.GetBytes(sum), last];
    h.Node.Counted(1, Told(5));
    h.Node.Start(Long);
    s.Run(1000);
    h.Node.Counted(1, Told(50));
    Check(h.Node.Ranking.All(e => e.Sum == 0), "nothing counts before the start");
    s.Run(5000);
    h.Node.Counted(1, Told(1_000_000_000));
    h.Node.Counted(1, Told(200_000));
    Check(h.Node.Ranking.All(e => e.Sum == 0), "more than anyone can harvest in a second doesn't count");
    h.Node.Counted(1, Told(900));
    h.Node.Counted(1, Told(3));
    h.Node.Counted(1, Told(5000, number: 2));
    h.Node.Counted(1, Told(5000, number: 0));
    h.Node.Counted(7, Told(5000));
    h.Node.Counted(0, Told(5000));
    h.Node.Counted(ContestNode.Gone, Told(5000));
    Check(h.Node.Ranking.Single(e => e.Sum != 0) is { Sum: 900, Name: "P1" }, "a sum never falls, and one for another contest or of nobody doesn't count");
    Check(!Guard.Event(1, Raw(1, -1, 0)) && !Guard.Event(1, Raw(1, 1_000_000_001, 0)) && !Guard.Event(1, Raw(1, 1, 9)) && Guard.Event(1, Raw(1, 1, 1))
          && !Guard.Event(0, Raw(1, 1, 1)) && !Guard.Event(1, Raw(1, 1, 1)[..^1]), "numbers that can't be, or from the wrong side, don't get that far");
    int sent = s.Sent;
    for (int i = 0; i < 100_000; i++) h.Node.Counted(2, Told(i % 1000));
    Check(s.Sent == sent && h.Node.Ranking.Count == 3, "a flood of them is answered with nothing and leaves nothing behind");
    b.Harvested = long.MaxValue / 2;
    s.Run(1500);
    Check(b.Node.Own == 1_000_000_000 && h.List().Contains("P2 999"), "not even a number that doesn't fit into a message breaks it");

    bool all = true;
    for (int i = 0; i < 200; i++)
    {
        var p = s.Join("X" + i);
        s.Run(1100);
        all &= h.Node.Ranking.Any(e => e.Here && e.Name == p.Name);
        p.Harvested += i;
        s.Run(1100);
        s.Leave(p);
        if (h.Node.Shown != On) { h.Node.Start(ContestNode.MaxMs); s.Run(5500); }
    }
    s.Run(1500);
    Check(all && h.Node.Ranking.Count == ContestNode.MaxEntries && h.Node.Ranking.Count(e => e.Here) == 3 && a.List() == h.List(),
        $"two hundred come and go: {h.Node.Ranking.Count} in the list, and those who are here are among them");
}

// A host that says nonsense.
{
    var s = new Sim(1);
    var a = s.All[1];
    byte[] Host(int number, byte phase, int left, int length, params (byte Id, int Sum, string Name)[] rows)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write((byte)Ev.Contest); w.Write(number); w.Write(phase); w.Write(left); w.Write(length); w.Write((byte)rows.Length);
        foreach (var (id, sum, name) in rows) { w.Write(id); w.Write(true); w.Write(sum); w.Write(name); }
        return ms.ToArray();
    }
    void Hear(byte[] m) { if (!Guard.Event(0, m)) throw new InvalidDataException("the check's own message isn't right"); var r = new BinaryReader(new MemoryStream(m)); r.ReadByte(); a.Node.Told(r); }

    Hear(Host(9, 0, 0, 0));
    Check(a.Node.Shown == None && a.Said.Count == 0, "one that was stopped and never heard of");
    Hear(Host(9, 3, 1000, 1000));
    Check(a.Node.Shown == None, "a kind of message that there isn't");
    Hear(Host(10, 1, int.MaxValue, int.MaxValue, [.. Enumerable.Repeat(((byte)1, 1_000_000_000, new string('W', 5000)), 255)]));
    Check(a.Node.Shown == On && a.Node.Left <= 3605 && a.Node.Ranking.Count == ContestNode.MaxEntries && a.Node.Ranking.All(e => e.Name.Length <= 32) && a.Node.ToShow().Any(),
        "no end in sight, and 255 times the same player with an endless name: cut to size");
    Hear(Host(10, 1, 0, int.MaxValue));
    Check(a.Node.Left == 0 && a.Node.Ranking.Count == 0, "nobody in the list");
    Hear(Host(10, 2, int.MaxValue, 5));
    Check(a.Said[^1] == NoCarrot, "over without a winner");
    Hear(Host(10, 1, 5000, 5000));
    Check(a.Node.Shown == Over, "and it isn't undone");
    s.Run(20_000);
    Check(a.Sent == 0 || a.Node.Shown != On, "the player's game goes on");
    Check(!Guard.Event(1, Host(1, 1, 5, 5)) && !Guard.Event(0, Host(1, 1, -5, 5)) && !Guard.Event(0, Host(1, 4, 5, 5)) && !Guard.Event(0, Host(1, 1, 5, 5, (1, -1, ""))), "what a client says for the host, and numbers that can't be, don't get that far");
}

// A PC that slept: its clock stood still.
{
    var s = new Sim(1);
    var (h, a) = (s.All[0], s.All[1]);
    h.Node.Start(5 * Long);
    s.Run(10_000);
    a.Asleep = true;
    s.Run(8000);
    a.Asleep = false;
    s.Run(1200);
    Check(Math.Abs(a.Node.Left - h.Node.Left) <= 1, $"a client that slept has the time that is left ({a.Node.Left}, {h.Node.Left})");
    h.Asleep = true;
    s.Run(40_000);
    Check(a.Node.Shown == None, "nothing heard of the host for 40 seconds: out of sight");
    h.Asleep = false;
    s.Run(1200);
    Check(a.Node.Shown == On && Math.Abs(a.Node.Left - h.Node.Left) <= 1, $"and if the host did, it has the host's again ({a.Node.Left}, {h.Node.Left})");
}

Check(ContestNode.Fit("Anna", 6) == "Anna" && ContestNode.Fit("Annabella", 6) == "Annab\u2026" && ContestNode.Fit("\u6797\u6797\u6797\u6797", 6) == "\u6797\u6797\u2026"
      && ContestNode.Fit("\U0001F955\U0001F955\U0001F955", 4) == "\U0001F955\u2026" && ContestNode.Fit("", 3) == "", "a name that is too long is cut, not in the middle of a sign");

Console.WriteLine(bad == 0 ? "all good" : $"{bad} FAILED");
return bad == 0 ? 0 : 1;

static BinaryReader Sum(int number, int sum, bool last = false)
{
    var ms = new MemoryStream();
    var w = new BinaryWriter(ms);
    w.Write(number); w.Write(sum); w.Write(last);
    ms.Position = 0;
    return new BinaryReader(ms);
}

// ---------------------------------------------------------------- the other PCs, and what is between them

/// <summary>One player's game.</summary>
sealed class Pc(Sim sim) : IContestGame
{
    public ContestNode Node = null!;
    public byte Id;
    public string Key = "", Name = "";
    public long Offset, Harvested; // Offset: what its clock says beyond the real time
    public bool InWorld = true, Counts = true, Frozen, Asleep, Connected = true, IsHost;
    public int Times, Delay = 20, Sent;
    public long CutAt = -1;      // since when nothing gets through, -1: it does
    public bool Away => CutAt >= 0 && sim.Now - CutAt > 15_000; // Net.TimeoutMs
    public readonly List<string> Said = [];
    /// <summary>What is on its way to it, and from it to the host: in order, as the reliable link hands it on.</summary>
    public readonly Queue<(long At, byte[] Data)> In = new(), Out = new();

    public string List() => string.Join(", ", Node.Ranking.Select(e => $"{e.Place} {e.Name} {e.Sum}"));

    long IContestGame.NowMs => sim.Now + Offset;
    bool IContestGame.IsHost => IsHost;
    byte IContestGame.MyId => Id;
    string IContestGame.MyName => Name;
    (object? Session, int Times) IContestGame.Link => Connected ? (this, Times) : default;
    bool IContestGame.InWorld => InWorld;
    IEnumerable<(byte Id, string Key, string Name, bool Here)> IContestGame.Others => IsHost ? sim.All.Where(p => !p.IsHost).Select(p => (p.Id, p.Key, p.Name, !p.Away)) : [];
    long IContestGame.Harvested => Harvested;
    bool IContestGame.Counts => Counts;
    void IContestGame.Send(byte[] payload) { Sent++; sim.Send(this, payload); }
    void IContestGame.Say(string text) => Said.Add(text);
    string IContestGame.CleanName(string name) => name.Length <= 32 ? name : name[..32];
}

sealed class Sim
{
    public long Now = 1_000_000;
    public readonly List<Pc> All = [];
    public int Jitter, Steady, Sent;
    private readonly Random _random = new(1);

    public Sim(int clients)
    {
        for (int i = 0; i <= clients; i++) All.Add(New($"P{i}", (byte)i));
    }

    private Pc New(string name, byte id)
    {
        var p = new Pc(this) { Id = id, IsHost = id == 0, Name = name, Key = "id of " + name, Offset = 3_600_000L * id - 500_000 * (id % 2) };
        p.Node = new ContestNode(p);
        return p;
    }

    /// <summary>Someone comes: the first id that is free is theirs.</summary>
    public Pc Join(string name, long harvested = 0, bool inWorld = true)
    {
        byte id = 1;
        while (All.Exists(p => p.Id == id)) id++;
        var p = New(name, id);
        (p.Harvested, p.InWorld) = (harvested, inWorld);
        All.Add(p);
        return p;
    }

    public void Leave(Pc p)
    {
        All.Remove(p);
        p.Connected = false;
        p.Node.Tick();
    }

    /// <summary>The connection is given up and made again.</summary>
    public void Reconnect(Pc p)
    {
        p.In.Clear(); p.Out.Clear();
        p.Connected = false;
        Run(1000);
        p.Connected = true;
        p.Times++;
    }

    public void HostGone()
    {
        foreach (var p in All) { p.In.Clear(); p.Out.Clear(); if (!p.IsHost) p.Connected = false; }
        All.RemoveAt(0);
    }

    public void Cut(Pc p) => p.CutAt = Now;

    /// <summary>Everything gets through again. After a long silence what is good for the moment only doesn't count any more (Gap.Skip).</summary>
    public void Mend(Pc p)
    {
        if (p.Away) { p.In.Clear(); p.Out.Clear(); }
        p.CutAt = -1;
    }

    public void Send(Pc from, byte[] payload)
    {
        Sent++;
        if (!Guard.Event(from.Id, payload)) throw new InvalidDataException($"the guard refuses what player {from.Id} says: {Convert.ToHexString(payload)}");
        if (from.IsHost) foreach (var p in All) { if (!p.IsHost) Put(p, p.In); }
        else Put(from, from.Out);

        void Put(Pc client, Queue<(long At, byte[] Data)> way)
        {
            if (client.Away || !client.Connected) return;
            way.Enqueue((Now + client.Delay + _random.Next(Jitter + 1), payload));
        }
    }

    public void Run(int ms)
    {
        for (long end = Now + ms; Now < end;)
        {
            Now += 10;
            var host = All.Find(p => p.IsHost);
            if (Steady > 0 && Now % (1000 / Steady) == 0) foreach (var p in All) p.Harvested++;
            foreach (var p in All.ToArray())
            {
                if (p.Asleep) { p.Offset -= 10; continue; }
                if (p.CutAt < 0)
                {
                    if (!p.Frozen) Hand(p.In, r => p.Node.Told(r));
                    if (host is { Frozen: false, Asleep: false }) Hand(p.Out, r => host.Node.Counted(p.Id, r));
                }
                if (!p.Frozen && (Now / 10 + p.Id) % 10 == 0) p.Node.Tick();
            }
        }
    }

    private void Hand(Queue<(long At, byte[] Data)> way, Action<BinaryReader> to)
    {
        while (way.TryPeek(out var first) && first.At <= Now)
        {
            var r = new BinaryReader(new MemoryStream(way.Dequeue().Data), Encoding.UTF8);
            r.ReadByte();
            to(r);
        }
    }

    public void RunUntil(Func<bool> there)
    {
        for (int i = 0; !there(); i++)
        {
            if (i > 100_000) throw new TimeoutException("it never comes to that");
            Run(10);
        }
    }
}
