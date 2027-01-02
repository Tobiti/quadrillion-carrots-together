using System.Text;

namespace Qcmp;

/// <summary>What ContestNode needs from the game (Contest.cs; harness/contestcheck has a fake one).</summary>
internal interface IContestGame
{
    long NowMs { get; }
    bool IsHost { get; }
    byte MyId { get; }
    string MyName { get; }
    /// <summary>The session, and on a client which connection to the host it is: equal as long as it's the same one. (null, 0): none.</summary>
    (object? Session, int Times) Link { get; }
    /// <summary>This player is in the host's world.</summary>
    bool InWorld { get; }
    /// <summary>Host: the others. Key is who it is, also when they come back with another id. Here: not away (Net.HoldMs).</summary>
    IEnumerable<(byte Id, string Key, string Name, bool Here)> Others { get; }
    /// <summary>What this player harvested so far: it only ever grows, whatever it began with. Counts: the game can tell.</summary>
    long Harvested { get; }
    bool Counts { get; }
    /// <summary>The host's goes to everyone, a client's to the host.</summary>
    void Send(byte[] payload);
    void Say(string text);
    /// <summary>A name from another PC, as it may be shown.</summary>
    string CleanName(string name);
}

/// <summary>
/// The rules of the harvest contest. No game calls in here; Contest.cs is the rest, ContestUi.cs shows it.
///
/// Everybody counts their own carrots from the start to the end, by their own clock, and tells the host the sum about once a second. The host
/// tells everyone the ranking and how much time is left, as often. It is the whole of it each time, so whoever comes in the middle, or
/// was away for a while, has it a second later, and none of these messages has to wait for anyone (Gap.Skip).
///   - The clocks: a message says what is left, never a time of day, and it is right at the moment it was sent. So the one that was quickest
///     on its way is the best. Everyone begins and ends later than the host by as much as it takes to hear from it: all have the same time.
///   - The end: a game whose time is over says so along with its last sum. The host waits for those who are here, but not for long.
///   - Who it is: ids are given to the next player who comes, so the host goes by what lasts. Whoever comes back goes on from the sum the
///     host has, also with a game that began anew and counts from zero.
///   - It ends with the session, and for a client with the connection. If only nothing is heard, it is out of sight until something is.
/// </summary>
internal sealed class ContestNode(IContestGame game)
{
    public enum Phase : byte { None, On, Over } // sent as numbers; None: the host stopped it

    public const int CountdownMs = 5000, LastSumsMs = 3000, ResultMs = 15_000, SilentMs = 10_000, MaxMs = 60 * 60 * 1000;
    private const int EveryMs = 1000;
    /// <summary>A sum above this isn't believed. By far more than anyone can harvest: it is there for broken and made-up numbers, not for
    /// those who cheat with care.</summary>
    public const long AtOnce = 100_000, PerSecond = 10_000;
    /// <summary>With those who left. 17 can be here.</summary>
    public const int MaxEntries = 40;
    public const int Top = 5;
    private const long MaxSum = 1_000_000_000; // Part.Amount
    public const byte Gone = 255;

    public sealed class Entry
    {
        public byte Id = Gone;
        public string? Key; // host only; null: the host itself
        public string Name = "";
        public long Sum;
        public bool Here, Last; // Last: no more will come
        public int Place;
    }

    private (object? Session, int Times) _link;
    private int _number; // which contest: sums of the one before don't count for the next. 0 on a client: none heard of
    private Phase _phase;
    private long _startAt, _endAt, _nextMs, _heardMs;
    private List<Entry> _list = [];
    /// <summary>Harvested when it began for this player; what the host had of us before that (null: not told yet); the sum at the end.</summary>
    private long? _base, _before, _final;
    private bool _finalSaid;

    /// <summary>Goes up when there is something new to show, apart from the clock.</summary>
    public int Revision { get; private set; }
    public IReadOnlyList<Entry> Ranking => _list;
    public int Number => _number;

    /// <summary>What there is to see now.</summary>
    public Phase Shown
    {
        get
        {
            long now = game.NowMs;
            return _phase switch
            {
                Phase.On when game.IsHost || now - _heardMs < SilentMs => Phase.On,
                Phase.Over when now < _endAt => Phase.Over,
                _ => Phase.None,
            };
        }
    }

    /// <summary>Seconds to go until it begins: 0 once it has.</summary>
    public int StartsIn => Seconds(_startAt);
    public int Left => Seconds(_endAt);
    /// <summary>How much of the time there is to harvest is left, of 1.</summary>
    public float LeftPart => _endAt > _startAt ? Math.Clamp((_endAt - game.NowMs) / (float)(_endAt - _startAt), 0, 1) : 0;
    private int Seconds(long until) => (int)Math.Clamp((until - game.NowMs + 999) / 1000, 0, MaxMs / 1000);

    /// <summary>What this player harvested in it, as far as their own game knows.</summary>
    public long Own => Math.Clamp((_before ?? 0) + (_final ?? (_base is { } b ? game.Harvested - b : 0)), 0, MaxSum);

    /// <summary>The first ones and this player.</summary>
    public IEnumerable<Entry> ToShow(int first = Top) => _list.Where((e, i) => i < first || e.Id == game.MyId);

    // ---------------------------------------------------------------- the host's buttons

    public bool Running => game.IsHost && _phase == Phase.On;
    public bool CanStart => game is { IsHost: true, InWorld: true, Counts: true } && _phase != Phase.On && game.Others.Any(p => p.Here);

    public bool Start(int ms)
    {
        Relink();
        if (!CanStart || ms is <= 0 or > MaxMs) return false;
        Begin(_number + 1);
        (_phase, _before) = (Phase.On, 0);
        _startAt = game.NowMs + CountdownMs;
        _endAt = _startAt + ms;
        Tell();
        SayStart();
        return true;
    }

    public void Stop()
    {
        if (!Running) return;
        _phase = Phase.None;
        Tell();
        SayStopped();
    }

    // ---------------------------------------------------------------- its course

    public void Forget() => Begin(0);

    private void Begin(int number)
    {
        (_number, _phase, _list, _base, _before, _final, _finalSaid) = (number, Phase.None, [], null, null, null, false);
        Revision++;
    }

    /// <summary>With the connection the contest is over, without a word. After a new one the host's next message is like the first.</summary>
    private void Relink()
    {
        var link = game.Link;
        if (link.Equals(_link)) return;
        _link = link;
        Forget();
    }

    /// <summary>Some times a second.</summary>
    public void Tick()
    {
        Relink();
        if (_phase == Phase.None) return;
        long now = game.NowMs;
        if (_phase == Phase.Over)
        {
            if (game.IsHost && now >= _nextMs && now < _endAt) Tell(); // for those who come back just now
            return;
        }
        // Not what they harvest in a world of their own, before they are in the host's.
        if (_base == null && now >= _startAt && game.InWorld) _base = game.Harvested;
        if (now >= _endAt) _final ??= _base is { } b ? game.Harvested - b : 0;
        if (game.IsHost) HostTick(now); else ClientTick(now);
    }

    private void HostTick(long now)
    {
        if (!game.InWorld) { Stop(); return; }
        if (now >= _endAt)
        {
            Refresh();
            if (now >= _endAt + LastSumsMs || _list.TrueForAll(e => !e.Here || e.Last || e.Key == null))
            {
                Self.Sum = Own;
                _phase = Phase.Over;
                (_startAt, _endAt) = (now, now + ResultMs);
                Tell();
                game.Say(Result());
                return;
            }
        }
        if (now >= _nextMs) Tell();
    }

    private void ClientTick(long now)
    {
        // Not to a host that says nothing: it may have stopped it meanwhile.
        if (_before == null || now < _startAt || now - _heardMs >= SilentMs) return;
        bool last = _final != null;
        if (now < _nextMs && (!last || _finalSaid)) return;
        _nextMs = now + EveryMs;
        _finalSaid = last;
        game.Send(Packet(Ev.ContestCount, w => { w.Write(_number); w.Write((int)Own); w.Write(last); }));
    }

    // ---------------------------------------------------------------- what the games tell each other

    private Entry Self => _list.Find(e => e.Key == null)!; // host, after Refresh

    /// <summary>Host: who is here. Those who left stay in the list.</summary>
    private void Refresh()
    {
        if (Self == null) _list.Add(new Entry { Id = game.MyId, Here = true, Name = game.MyName });
        var others = game.Others.ToList();
        foreach (var e in _list)
        {
            if (e.Key == null) continue;
            int i = others.FindIndex(p => p.Key == e.Key);
            (e.Id, e.Here) = i < 0 ? (Gone, false) : (others[i].Id, others[i].Here);
            if (i >= 0) e.Name = others[i].Name;
        }
        if (_phase != Phase.On) return; // too late to take part
        foreach (var (id, key, name, here) in others)
        {
            if (_list.Exists(e => e.Key == key)) continue;
            // They come and go: of those who left, the last in the ranking makes room.
            if (_list.Count >= MaxEntries && _list.Where(e => e.Id == Gone).MinBy(e => e.Sum) is { } least) _list.Remove(least);
            _list.Add(new Entry { Id = id, Key = key, Name = name, Here = here });
        }
    }

    /// <summary>Host: how it stands, to everyone.</summary>
    private void Tell()
    {
        long now = game.NowMs;
        _nextMs = now + EveryMs;
        Refresh();
        if (_phase == Phase.On) Self.Sum = Own;
        Rank();
        var list = _phase == Phase.None ? [] : _list;
        game.Send(Packet(Ev.Contest, w =>
        {
            w.Write(_number);
            w.Write((byte)_phase);
            w.Write((int)Math.Max(0, _endAt - now));
            w.Write((int)(_endAt - _startAt));
            w.Write((byte)list.Count);
            foreach (var e in list) { w.Write(e.Id); w.Write(e.Here); w.Write((int)e.Sum); w.Write(e.Name); }
        }));
    }

    /// <summary>Those with the same sum share a place.</summary>
    private void Rank()
    {
        _list = [.. _list.OrderByDescending(e => e.Sum)];
        for (int i = 0; i < _list.Count; i++) _list[i].Place = i > 0 && _list[i].Sum == _list[i - 1].Sum ? _list[i - 1].Place : i + 1;
        Revision++;
    }

    /// <summary>Client: how it stands, from the host.</summary>
    public void Told(BinaryReader r)
    {
        if (game.IsHost) return;
        Relink();
        long now = game.NowMs;
        int number = r.ReadInt32();
        var phase = (Phase)r.ReadByte();
        long left = Math.Min(r.ReadInt32(), MaxMs + CountdownMs), length = Math.Min(r.ReadInt32(), MaxMs);
        if (phase > Phase.Over || _link.Session == null) return;
        var was = number == _number ? _phase : Phase.None;
        if (phase == Phase.None)
        {
            if (was == Phase.On) SayStopped();
            if (was != Phase.None) Begin(number);
            return;
        }
        if (was == Phase.Over && phase == Phase.On) return; // what is over stays over
        if (number != _number) { Begin(number); if (phase == Phase.On) SayStart(); }
        (_phase, _heardMs) = (phase, now);
        // Much later than we thought: one of the two PCs slept.
        long end = now + left;
        if (phase != was || end < _endAt || end > _endAt + 5000)
        {
            _endAt = end;
            if (phase == Phase.On && end > now) (_final, _finalSaid) = (null, false);
        }
        _startAt = _endAt - length;

        var list = new List<Entry>();
        for (int n = r.ReadByte(); n > 0; n--)
        {
            var e = new Entry { Id = r.ReadByte(), Here = r.ReadByte() != 0, Sum = r.ReadInt32(), Name = game.CleanName(r.ReadString()) };
            if (list.Count < MaxEntries) list.Add(e);
        }
        _list = list;
        Rank();
        if (phase == Phase.On) _before ??= _list.Find(e => e.Id == game.MyId)?.Sum;
        else if (was != Phase.Over) game.Say(Result());
        Tick();
    }

    /// <summary>Host: what a player has so far.</summary>
    public void Counted(byte player, BinaryReader r)
    {
        long ran = game.NowMs - _startAt;
        if (!Running || r.ReadInt32() != _number || ran < 0) return;
        long sum = r.ReadInt32();
        bool last = r.ReadByte() != 0;
        if (_list.Find(e => e.Key != null && e.Id == player) is not { } entry) return;
        if (sum <= AtOnce + ran * PerSecond / 1000) entry.Sum = Math.Max(entry.Sum, sum); // it only ever grows
        entry.Last = last;
    }

    private static byte[] Packet(Ev kind, Action<BinaryWriter> body)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write((byte)kind);
            body(w);
        }
        return ms.ToArray();
    }

    // ---------------------------------------------------------------- what is said about it

    public IEnumerable<Entry> Winners => _list.Where(e => e is { Place: 1, Sum: > 0 });

    private void SayStart() => game.Say(Tr("Harvest contest: whoever gets the most carrots out of the ground before the time is up wins."));
    private void SayStopped() => game.Say(Tr("The host stopped the harvest contest."));

    private string Result()
    {
        var first = Winners.ToList();
        if (first.Count == 0) return Tr("The harvest contest is over. Nobody harvested a carrot.");
        long sum = first[0].Sum;
        if (first.Count == 1) return Trf($"{first[0].Name} wins the harvest contest! Carrots: {sum}");
        string names = string.Join(", ", first.Take(Top).Select(e => e.Name)) + (first.Count > Top ? ", ..." : "");
        return Trf($"The harvest contest ends in a tie: {names}. Carrots: {sum}");
    }

    /// <summary>A name that is no wider than so many letters, as a line of the ranking has no more room. Chinese, Japanese and Korean signs
    /// are twice as wide.</summary>
    public static string Fit(string name, int letters)
    {
        static int Width(Rune r) => r.Value >= 0x1100 ? 2 : 1;
        if (name.EnumerateRunes().Sum(Width) <= letters) return name;
        var sb = new StringBuilder();
        int width = 1; // the dots
        foreach (var r in name.EnumerateRunes())
            if ((width += Width(r)) > letters) break;
            else sb.Append(r.ToString());
        return sb.ToString().TrimEnd() + "\u2026";
    }
}
