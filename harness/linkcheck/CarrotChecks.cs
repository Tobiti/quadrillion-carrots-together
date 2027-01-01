using Qcmp;

/// <summary>
/// The carrot check (CarrotView.cs) in some worlds that only exist here. Everyone digs, blasts and picks up at random, over lines
/// that are slow and lose messages, and each game's carrots fly for a different time. Nothing of that may be "put right", and what
/// really went wrong has to be, soon and in every game. Time is simulated.
/// </summary>
static class CarrotChecks
{
    private const int Carrots = 64 * 1024;
    private const float Step = 0.02f;

    public static void Run(Action<bool, string> check)
    {
        Blocks(check);
        foreach (var (what, clients, busy, delay, loss, most, mean) in new[]
        {
            ("nobody does anything", 1, 0f, 0.05f, 0f, 3f, 2f),
            ("four players dig", 3, 8f, 0.05f, 0.01f, 5f, 2.5f),
            ("four players on a bad line", 3, 8f, 0.3f, 0.1f, 12f, 6f),
            ("seventeen players dig", 16, 4f, 0.05f, 0.01f, 12f, 3.5f),
        })
        {
            var s = new Session(clients, busy, delay, loss, seed: clients);
            for (float t = 0; t < 180; t += Step) s.Tick(plant: t is > 5 and < 150);
            var lives = s.Lives.Order().ToList();
            check(s.Wrongly.Count == 0, $"{what}: nothing is put right that wasn't wrong, in {s.Done} digs, blasts and pickups{string.Concat(s.Wrongly.Take(5).Select(x => "; " + x))}");
            check(s.Open == 0 && lives.Count > 30 && lives[^1] <= most && lives.Average() <= mean,
                $"{what}: {lives.Count} differences put right ({s.Open} not): after {lives.Average():F1} s on average, half of them in {lives[lives.Count / 2]:F1}, 9 of 10 in {lives[lives.Count * 9 / 10]:F1}, the last in {lives[^1]:F1}");
            check(s.Differences() == 0, $"{what}: in the end all worlds are the same");
            Console.WriteLine($"     {s.HostOut / 180 / clients:F0} bytes/s to each player, {s.HostIn / 180 / clients:F0} from each");
        }
    }

    private static void Blocks(Action<bool, string> check)
    {
        var rnd = new Random(1);
        CarrotView a = new(), b = new();
        for (int i = 0; i < 3000; i++) foreach (var v in new[] { a, b }) v.AddDug(i * 7 % 900, 1UL << (i % 64));
        unsafe
        {
            int[] ids = [.. Enumerable.Range(0, 2000).Select(_ => rnd.Next(60_000)), -1000, 5_000_000];
            fixed (int* p = ids) foreach (var v in new[] { a, b }) v.AddLying(p, ids.Length);
        }
        b.AddBusy(77);
        bool same = true, small = true;
        for (int key = 0; key < a.End; key++)
        {
            if (a[key] is not { } block) continue;
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) { w.Write((byte)83); w.Write("Carrots"); w.Write(key); w.Write(5); CarrotView.Write(w, block); }
            small &= Guard.Event(0, ms.ToArray());
            ms.Position = 17;
            var back = CarrotView.Read(new BinaryReader(ms));
            same &= back.Dug.SequenceEqual(block.Dug) && back.Lying.SequenceEqual(block.Lying) && back.Busy.SequenceEqual(block.Busy) && ms.Position == ms.Length;
        }
        check(same && small, "a block of carrots arrives as it was sent, and is let through");
        check(Enumerable.Range(0, a.End).All(k => CarrotView.Hash(a[k]) == CarrotView.Hash(b[k])), "what is busy isn't in the hash");

        var looks = new CarrotLooks();
        foreach (ulong bits in new ulong[] { 1, 3, 3 }) { looks.Next().AddDug(0, bits); looks.Done(); }
        check(looks.Changed.Count == 0 && looks.ChangedAt(0) == 2 && looks.Before![0]!.Dug[0] == 3, "two looks are kept, and when a block has changed");
        check(CarrotView.Steady(0, looks.Now, null).Busy.All(x => x == ulong.MaxValue), "after one look nothing is certain");

        // More blocks change at once than fit into a packet.
        var news = new CarrotNews();
        var many = new CarrotLooks();
        many.Next(); many.Done();
        for (int k = 0; k < 250; k++) (k == 0 ? many.Next() : many.Now).AddDug(k * CarrotView.Words, 5);
        many.Done();
        var told = new Dictionary<int, int>();
        for (int n = 0; n < 12; n++)
        {
            foreach (var (key, _) in news.Next(many)) told[key] = told.GetValueOrDefault(key) + 1;
            for (int k = 0; k < 250; k++) (k == 0 ? many.Next() : many.Now).AddDug(k * CarrotView.Words, 5);
            many.Done();
        }
        check(told.Count == 250 && told.Values.All(n => n == 3), "each block that changed is told three times, also when many did");
    }

    private enum Is : byte { Planted, Flying, Lying, Gone }

    private abstract record Message;
    /// <summary>Moves: where it comes to rest is told as well (not for a blast's, which every game plays).</summary>
    private record Dug(int Pid, bool Flies, bool Moves = false) : Message;
    private record Blast(int[] Pids) : Message;
    private record Taken(int Pid) : Message;
    private record Moved(int Pid) : Message;
    private record Ask(int From, int To, List<(int key, uint hash)> Ours) : Message;
    private record News(List<(int key, uint hash)> Blocks) : Message;
    private record Bits(int Key, int Look, CarrotView.Block Block) : Message;
    private record Want(List<int> Pids) : Message;
    private record Restore(int Pid) : Message;

    /// <summary>One line, one way: what has to arrive comes in the order it was sent, whatever gets lost.</summary>
    private sealed class Line
    {
        public readonly Queue<(float at, int origin, Message what)> Sure = new();
        public readonly List<(float at, uint total, List<(int key, uint hash)> news)> Streams = [];
        public float Last;
    }

    private sealed class Game
    {
        public required int Id;
        public readonly Is[] State = new Is[Carrots];
        public readonly Dictionary<int, float> Lands = new(); // those in the air
        /// <summary>To tell, and when: a moment after the player took it, or after nobody else told of it.</summary>
        public readonly Dictionary<int, (float at, Message what)> Tell = new();
        public readonly HashSet<int> Followed = [];
        public readonly Dictionary<int, float> NotLaunched = new(); // waited for until then
        public CarrotLooks Looks = new();
        public CarrotNews News = new();
        public CarrotDoubts Doubts;
        public List<(int origin, Ask what)> Asks = [];
        public float NextLook, NextAnswer, LookedAt = -9;
        public Game() => Doubts = new(Looks);

        public void See(CarrotView v, float now)
        {
            var lying = new List<int>();
            for (int i = 0; i < Carrots; i++)
            {
                if (State[i] != Is.Planted) v.AddDug(i >> 6, 1UL << (i & 63));
                if (State[i] == Is.Lying) lying.Add(i);
                if (State[i] == Is.Flying) v.AddBusy(i);
            }
            unsafe { fixed (int* p = lying.ToArray()) v.AddLying(p, lying.Count); }
            foreach (int pid in Tell.Keys) v.AddBusy(pid);
            foreach (int pid in Followed) v.AddBusy(pid);
            foreach (var (pid, until) in NotLaunched) if (now < until) v.AddBusy(pid);
        }
    }

    private sealed class Session
    {
        private readonly List<Game> _games = [];
        private readonly Dictionary<(int from, int to), Line> _lines = new();
        private readonly Random _r;
        private readonly float _busy, _delay, _loss;
        private readonly Dictionary<int, float> _planted = new(); // what really went wrong, and when
        private readonly HashSet<int> _touched = [];
        private float _now, _nextPlant = 6;
        public readonly List<float> Lives = [];
        public readonly List<string> Wrongly = [];
        public long HostOut, HostIn;
        public int Done;
        public int Open => _planted.Count;

        public Session(int clients, float busy, float delay, float loss, int seed)
        {
            (_busy, _delay, _loss, _r) = (busy, delay, loss, new Random(seed));
            for (int i = 0; i <= clients; i++) _games.Add(new Game { Id = i });
            for (int i = 1; i <= clients; i++) { _lines[(0, i)] = new(); _lines[(i, 0)] = new(); }
            for (int pid = 0; pid < Carrots; pid++) // some have been dug up before
                if (_r.Next(4) is 0 and var _ && _r.Next(3) is var s) foreach (var g in _games) g.State[pid] = s == 0 ? Is.Lying : Is.Gone;
        }

        private float Soon() => _now + _delay * (0.7f + 0.6f * _r.NextSingle());

        private void Send(int from, int to, int origin, Message what, int bytes = 0)
        {
            var line = _lines[(from, to)];
            float at = Soon();
            while (_r.NextSingle() < _loss) at += 0.1f + 2 * _delay; // sent again
            line.Last = Math.Max(line.Last, at);
            line.Sure.Enqueue((line.Last, origin, what));
            if (from == 0) HostOut += bytes; else HostIn += bytes;
        }

        private void Event(Game g, Message what)
        {
            if (g.Id != 0) { Send(g.Id, 0, g.Id, what); return; }
            for (int i = 1; i < _games.Count; i++) Send(0, i, 0, what);
        }

        // ---------------------------------------------------------------- the players

        private void Launch(Game g, int pid) { g.State[pid] = Is.Flying; g.Lands[pid] = _now + 0.2f + 2 * _r.NextSingle(); }

        private void Act(Game g)
        {
            // Everyone digs at a place of their own for a while, and sometimes where another one does.
            int place = (g.Id * 977 + (int)(_now / 20) * 331 + (_r.Next(6) == 0 ? 977 : 0)) % (Carrots - 400), pid = place + _r.Next(300);
            if (_planted.ContainsKey(pid)) return;
            _touched.Add(pid);
            Done++;
            bool held = g.Followed.Contains(pid) || g.Tell.ContainsKey(pid);
            switch (g.State[pid])
            {
                case Is.Planted when _r.Next(8) == 0:
                {
                    var pids = Enumerable.Range(pid, 12).Where(p => g.State[p] == Is.Planted && !_planted.ContainsKey(p)).ToArray();
                    _touched.UnionWith(Enumerable.Range(pid, 16));
                    Event(g, new Blast(pids));
                    foreach (int p in pids)
                    {
                        Event(g, new Dug(p, true));
                        if (_r.Next(4) == 0) { g.State[p] = Is.Gone; g.Tell[p] = (_now + 0.1f, new Taken(p)); } // straight into the bag
                        else Launch(g, p);
                    }
                    break;
                }
                case Is.Planted when _r.Next(2) == 0: g.State[pid] = Is.Gone; Event(g, new Taken(pid)); break;
                case Is.Planted: Launch(g, pid); g.Followed.Add(pid); Event(g, new Dug(pid, true, true)); break;
                case Is.Lying when !held && _r.Next(3) > 0: g.State[pid] = Is.Gone; g.Tell[pid] = (_now + 0.1f * _r.NextSingle(), new Taken(pid)); break;
                case Is.Lying when !held: Launch(g, pid); g.Followed.Add(pid); break; // only knocked away
            }
        }

        /// <summary>Something goes wrong with a carrot nobody has touched: a game forgets it, or still has it, and tells nobody.</summary>
        private void GoWrong()
        {
            for (int tries = 0; tries < 100; tries++)
            {
                int pid = _r.Next(Carrots);
                if (_touched.Contains(pid) || _planted.ContainsKey(pid)) continue;
                var g = _games[_r.Next(_games.Count)];
                var was = g.State[pid];
                g.State[pid] = was switch { Is.Planted => Is.Gone, Is.Lying => Is.Gone, _ => Is.Lying };
                _planted[pid] = _now;
                return;
            }
        }

        // ---------------------------------------------------------------- the games

        private void Receive(Game g, int origin, Message what)
        {
            if (g.Id == 0 && what is Dug or Blast or Taken or Moved)
                for (int i = 1; i < _games.Count; i++) if (i != origin) Send(0, i, origin, what);
            switch (what)
            {
                case Blast b: // played here as well, and not quite the same
                    foreach (int pid in b.Pids) if (_r.Next(10) > 0) Replay(pid);
                    for (int extra = 0; extra < 2; extra++) if (b.Pids.Length > 0) Replay(b.Pids[0] + 12 + _r.Next(4));
                    break;
                    void Replay(int pid)
                    {
                        if (g.State[pid] != Is.Planted || _planted.ContainsKey(pid)) return;
                        Launch(g, pid);
                        g.Tell[pid] = (_now + 1 + 0.5f * g.Id, new Dug(pid, true, true));
                    }
                case Dug d:
                    if (g.Tell.TryGetValue(d.Pid, out var mine) && mine.what is Dug) g.Tell.Remove(d.Pid);
                    if (g.State[d.Pid] != Is.Planted) break;
                    if (!d.Flies) { g.State[d.Pid] = Is.Gone; break; }
                    if (_r.Next(50) > 0) Launch(g, d.Pid);
                    else // now and then the game doesn't
                    {
                        g.State[d.Pid] = Is.Gone;
                        if (d.Moves) g.NotLaunched[d.Pid] = _now + 20;
                        else _planted.TryAdd(d.Pid, _now);
                    }
                    break;
                case Taken t:
                    g.State[t.Pid] = Is.Gone;
                    g.Lands.Remove(t.Pid); g.Tell.Remove(t.Pid); g.Followed.Remove(t.Pid); g.NotLaunched.Remove(t.Pid);
                    break;
                case Moved m: if (g.NotLaunched.Remove(m.Pid) && g.State[m.Pid] == Is.Gone) g.State[m.Pid] = Is.Lying; break;
                case Ask a: g.Asks.Add((origin, a)); break;
                case News n: foreach (var (key, hash) in n.Blocks) g.Doubts.Answer(key, hash); break;
                case Bits b: Fix(g, b); break;
                case Want w: foreach (int pid in w.Pids) if (g.State[pid] == Is.Lying) Send(0, origin, 0, new Restore(pid), 60); break;
                case Restore r: if (g.State[r.Pid] == Is.Gone && !g.Tell.ContainsKey(r.Pid)) { g.State[r.Pid] = Is.Lying; g.NotLaunched.Remove(r.Pid); } break;
            }
        }

        private void Fix(Game g, Bits b)
        {
            var now = new CarrotView();
            g.See(now, _now);
            var want = new List<int>();
            foreach (var (pid, what) in g.Doubts.Answer(b.Key, b.Look, b.Block, now))
            {
                if (!_planted.ContainsKey(pid)) Wrongly.Add($"{_now:F1} s: {pid} {what} in game {g.Id}");
                switch (what)
                {
                    case CarrotView.Wrong.Ghost: g.State[pid] = Is.Gone; break;
                    case CarrotView.Wrong.Missing: want.Add(pid); break;
                    case CarrotView.Wrong.StillPlanted: g.State[pid] = Is.Gone; break;
                    case CarrotView.Wrong.HostPlanted: Event(g, new Dug(pid, false)); break;
                }
            }
            if (want.Count > 0) Send(g.Id, 0, g.Id, new Want(want), 20 + 4 * want.Count);
        }

        private static List<(int key, uint hash)> Hashes(CarrotLooks l) => Enumerable.Range(0, l.End).Select(k => (k, hash: l.Hash(k))).Where(h => h.hash != 0).ToList();

        // As Sync does it in CarrotCheck.cs.
        private void Check(Game g)
        {
            if (g.Id != 0)
            {
                foreach (var s in _lines[(0, g.Id)].Streams.Where(s => s.at <= _now).ToList())
                {
                    _lines[(0, g.Id)].Streams.Remove(s);
                    bool look = _now - g.LookedAt >= CarrotLooks.LeastBetween;
                    if (look) { g.See(g.Looks.Next(), _now); g.Looks.Done(); g.LookedAt = _now; }
                    foreach (var (key, hash) in s.news) g.Doubts.Heard(key, hash);
                    if (!look) continue;
                    var (ask, all) = g.Doubts.Look(s.total);
                    if (ask.Count > 0) Send(g.Id, 0, g.Id, new Ask(g.Looks.Count, -1, ask.ConvertAll(k => (k, g.Looks.Hash(k)))), 25 + 8 * ask.Count);
                    if (all) Send(g.Id, 0, g.Id, new Ask(0, int.MaxValue, Hashes(g.Looks)), 25 + 8 * Hashes(g.Looks).Count);
                }
                return;
            }
            if (g.Asks.Count > 0 && _now >= g.NextAnswer)
            {
                g.NextAnswer = _now + CarrotLooks.AnswerEvery;
                var now = new CarrotView();
                g.See(now, _now);
                foreach (var (origin, a) in g.Asks)
                {
                    var same = new List<(int, uint)>();
                    if (a.To >= 0)
                    {
                        var theirs = a.Ours.ToDictionary(h => h.key, h => h.hash);
                        for (int key = 0; key < now.End; key++) if (CarrotView.Hash(now[key]) is var h && h != theirs.GetValueOrDefault(key)) same.Add((key, h));
                    }
                    else foreach (var (key, hash) in a.Ours)
                        if (CarrotView.Hash(now[key]) is var h && h == hash) same.Add((key, h));
                        else
                        {
                            var block = CarrotView.Steady(key, now, g.Looks.Before);
                            var ms = new MemoryStream();
                            CarrotView.Write(new BinaryWriter(ms), block);
                            Send(0, origin, 0, new Bits(key, a.From, block), 24 + (int)ms.Length);
                        }
                    if (same.Count > 0) Send(0, origin, 0, new News(same), 20 + 8 * same.Count);
                }
                g.Asks.Clear();
            }
            if (_now < g.NextLook) return;
            g.NextLook = _now + CarrotLooks.LookEvery;
            g.See(g.Looks.Next(), _now);
            g.Looks.Done();
            var news = g.News.Next(g.Looks);
            for (int i = 1; i < _games.Count; i++)
            {
                HostOut += 25 + 8 * news.Count;
                if (_r.NextSingle() >= _loss) _lines[(0, i)].Streams.Add((Soon(), g.Looks.Total, news));
            }
        }

        public void Tick(bool plant)
        {
            _now += Step;
            foreach (var g in _games)
            {
                if (_now < 170 && _r.NextSingle() < _busy * Step) Act(g);
                foreach (int pid in g.Lands.Where(l => l.Value <= _now).Select(l => l.Key).ToList())
                {
                    g.Lands.Remove(pid);
                    g.State[pid] = Is.Lying;
                    if (g.Followed.Remove(pid)) Event(g, new Moved(pid));
                }
                foreach (var (pid, (at, what)) in g.Tell.ToList())
                {
                    if (at > _now) continue;
                    g.Tell.Remove(pid);
                    Event(g, what);
                    if (what is not Dug) continue;
                    if (g.State[pid] == Is.Flying) g.Followed.Add(pid); else Event(g, new Moved(pid));
                }
            }
            foreach (var ((_, to), line) in _lines)
                while (line.Sure.TryPeek(out var m) && m.at <= _now) { line.Sure.Dequeue(); Receive(_games[to], m.origin, m.what); }
            foreach (var g in _games) Check(g);
            if (plant && _now >= _nextPlant) { _nextPlant = _now + 0.5f + _r.NextSingle(); GoWrong(); }
            foreach (var (pid, since) in _planted.ToList())
                if (_games.All(g => g.State[pid] == _games[0].State[pid]) && (_now - since) > Step) { _planted.Remove(pid); _touched.Add(pid); Lives.Add(_now - since); }
        }

        public int Differences() => Enumerable.Range(0, Carrots).Count(pid => _games.Any(g => g.State[pid] != _games[0].State[pid]));
    }
}
