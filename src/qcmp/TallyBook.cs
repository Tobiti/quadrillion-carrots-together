using System.Globalization;
using System.Text;

namespace Qcmp;

/// <summary>What is counted, in the order of the columns and of the messages. The robots belong to everybody: what each game saw of them
/// makes one line.</summary>
internal enum Counted { Pulled, Collected, Coins, Blasted, Mandragoras, Emotes, Walked, RobotsPulled, RobotsCollected, RobotsCoins }

/// <summary>A player on the page. Title: what they lead in, if they get one for it. Player: their number in the session, for their colour;
/// whoever isn't here any more has the one they had.</summary>
internal sealed record TallyRow(string Name, byte Player, bool Here, Counted? Title, long[] Counts);

/// <summary>
/// What everyone did in this session, as the page shows it: the host makes it (TallyBook) and sends it to everyone. Nothing in it says who
/// somebody is but the name.
/// </summary>
internal sealed record TallyTable(List<TallyRow> Rows, long[] Robots, int More)
{
    private const byte NoTitle = byte.MaxValue, Nobody = byte.MaxValue;

    /// <summary>The row of the player at this PC, -1: none.</summary>
    public int Me = -1;

    public void Write(BinaryWriter w, int me)
    {
        w.Write(me < 0 ? Nobody : (byte)me);
        w.Write((byte)Rows.Count);
        w.Write((byte)More);
        foreach (long n in Robots) w.Write7BitEncodedInt64(n);
        foreach (var row in Rows)
        {
            w.Write(row.Name);
            w.Write(row.Player);
            w.Write(row.Here);
            w.Write(row.Title is { } title ? (byte)title : NoTitle);
            foreach (long n in row.Counts) w.Write7BitEncodedInt64(n);
        }
    }

    /// <summary>null: that isn't one.</summary>
    public static TallyTable? Read(BinaryReader r, Func<string, string> clean) => TallyBook.Whole(r, () =>
    {
        int me = r.ReadByte(), rows = r.ReadByte(), more = r.ReadByte();
        if (rows > TallyBook.MaxRows || me != Nobody && me >= rows) return null;
        var table = new TallyTable([], TallyBook.Numbers(r, TallyBook.All - TallyBook.Columns), more) { Me = me == Nobody ? -1 : me };
        for (int i = 0; i < rows; i++)
        {
            var (name, player, here, title) = (clean(r.ReadString()), r.ReadByte(), r.ReadBoolean(), r.ReadByte());
            if (title != NoTitle && title >= TallyBook.Columns) return null;
            table.Rows.Add(new(name, player, here, title == NoTitle ? null : (Counted)title, TallyBook.Numbers(r, TallyBook.Columns)));
        }
        return table;
    });
}

/// <summary>
/// The host's book of who did what in this session, by player id, so that whoever comes back goes on counting. Each game says the sum of
/// its own player so far, and with it the number of its run, which is a new one each time it joins: then it begins at zero again, and what
/// it said before is added. No game calls here: harness/tallycheck tests it.
/// </summary>
internal sealed class TallyBook
{
    public const int Columns = (int)Counted.Walked + 1, All = (int)Counted.RobotsCoins + 1;
    /// <summary>As many as can play together. MaxPlayers: of those who came and went in one session.</summary>
    public const int MaxRows = 17, MaxPlayers = 64;
    /// <summary>More than anybody gets, and two of them still fit into a number.</summary>
    public const long Most = 1_000_000_000_000_000_000;

    private sealed class Line
    {
        public string Name = "";
        public byte Number;
        public ulong Run;
        public long Heard;
        public long[] Before = new long[All], Now = new long[All];
        public long Sum(int i) => Math.Min(Most, Before[i] + Now[i]);
        public long this[Counted what] => Sum((int)what);
    }

    private readonly Dictionary<string, Line> _lines = new();
    private long _heard;

    public int Count => _lines.Count;

    public void Report(string player, string name, ulong run, long[] counts, byte number = 0)
    {
        if (!_lines.TryGetValue(player, out var line))
        {
            // Those who are here speak up again and again.
            if (_lines.Count >= MaxPlayers) _lines.Remove(_lines.MinBy(l => l.Value.Heard).Key);
            _lines[player] = line = new() { Run = run };
        }
        if (name.Length > 0) line.Name = name;
        line.Number = number;
        if (line.Run != run)
        {
            for (int i = 0; i < All; i++) line.Before[i] = line.Sum(i);
            line.Run = run;
        }
        (line.Now, line.Heard) = (counts, ++_heard);
    }

    /// <summary>players gets the id of each row: they stay with the host.</summary>
    public TallyTable Table(ICollection<string> here, List<string> players)
    {
        var titles = Titles(_lines.Values);
        // All who are here, if it can't be everybody.
        var shown = Sorted(Sorted(_lines).OrderByDescending(l => here.Contains(l.Key)).Take(MaxRows)).ToList();
        players.Clear();
        players.AddRange(shown.Select(l => l.Key));
        return new(shown.Select(l => new TallyRow(l.Value.Name, l.Value.Number, here.Contains(l.Key), titles.TryGetValue(l.Value, out var title) ? title : null, Sums(l.Value, 0, Columns))).ToList(),
            _lines.Values.Aggregate(new long[All - Columns], (sum, l) => [.. sum.Zip(Sums(l, Columns, All), (a, b) => Math.Min(Most, a + b))]),
            _lines.Count - shown.Count);
    }

    private static long[] Sums(Line line, int from, int to) => [.. Enumerable.Range(from, to - from).Select(line.Sum)];

    private static IEnumerable<KeyValuePair<string, Line>> Sorted(IEnumerable<KeyValuePair<string, Line>> lines) =>
        lines.OrderByDescending(l => l.Value[Counted.Pulled]).ThenByDescending(l => l.Value[Counted.Collected]).ThenByDescending(l => l.Value[Counted.Coins]).ThenBy(l => l.Value.Name, StringComparer.Ordinal);

    /// <summary>Whoever did most of something has a title for it, if nobody did as much. Who leads in several things gets the one they did
    /// the biggest part of.</summary>
    private static Dictionary<Line, Counted> Titles(ICollection<Line> lines)
    {
        var titles = new Dictionary<Line, Counted>();
        if (lines.Count < 2) return titles;
        var parts = new Dictionary<Line, double>();
        for (var what = (Counted)0; (int)what < Columns; what++)
        {
            long most = lines.Max(l => l[what]);
            if (most <= 0 || lines.Count(l => l[what] == most) > 1) continue;
            var leader = lines.First(l => l[what] == most);
            double part = most / lines.Sum(l => (double)l[what]);
            if (part > parts.GetValueOrDefault(leader)) (titles[leader], parts[leader]) = (what, part);
        }
        return titles;
    }

    // ---------------------------------------------------------------- messages

    public static void WriteReport(BinaryWriter w, ulong run, long[] counts)
    {
        w.Write(run);
        foreach (long n in counts) w.Write7BitEncodedInt64(n);
    }

    /// <summary>null: that isn't one.</summary>
    public static (ulong Run, long[] Counts)? ReadReport(BinaryReader r) => Whole<(ulong, long[])?>(r, () => (r.ReadUInt64(), Numbers(r, All)));

    public static long[] Numbers(BinaryReader r, int count)
    {
        var numbers = new long[count];
        for (int i = 0; i < count; i++)
            if ((numbers[i] = r.Read7BitEncodedInt64()) is < 0 or > Most) throw new FormatException();
        return numbers;
    }

    /// <summary>What another PC sent: to its end and no further, or null.</summary>
    public static T? Whole<T>(BinaryReader r, Func<T?> read)
    {
        try { return read() is { } all && r.BaseStream.Position == r.BaseStream.Length ? all : default; }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException) { return default; }
    }
}

/// <summary>What is on the page. TallyUi.cs draws it; Text has it all as a table of letters, for a text of the game that is some 1500 wide, with
/// letters of 36: for the tests, and if it can't be drawn.</summary>
internal static class TallyPage
{
    /// <summary>Where the numbers begin and how wide a column is, of 100.</summary>
    private const double First = 34, Wide = 9.4;
    /// <summary>How many letters of the usual width there is room for: a name with a title behind it and without one. Of those of a title
    /// and a heading, which are smaller, harness/tallycheck counts them in every language.</summary>
    public const double NameWidth = 18, LongNameWidth = 30, TitleWidth = 18, HeadWidth = 12;
    private const string Orange = "<color=#D9720C>", Grey = "<color=#8B9A88>";

    public static string Head(Counted what) => what switch
    {
        Counted.Pulled => Tr("Pulled"),
        Counted.Collected => Tr("Collected"),
        Counted.Coins => Tr("Coins"),
        Counted.Blasted => Tr("Blasted"),
        Counted.Mandragoras => Tr("Mandragoras"),
        Counted.Emotes => Tr("Emotes"),
        Counted.Walked => Tr("Walked"),
        _ => "",
    };

    public static string Title(Counted what) => what switch
    {
        Counted.Pulled => Tr("Mole"),
        Counted.Collected => Tr("Gatherer"),
        Counted.Coins => Tr("Merchant"),
        Counted.Blasted => Tr("Demolition expert"),
        Counted.Mandragoras => Tr("Mandragora hunter"),
        Counted.Emotes => Tr("Entertainer"),
        Counted.Walked => Tr("Hiker"),
        _ => "",
    };

    /// <summary>over: nobody plays together any more. plain: takes the formatting out of a name.</summary>
    public static string Text(TallyTable table, bool over, Func<string, string> plain)
    {
        bool many = table.Rows.Count > 12; // or the last of them and the button are below the screen
        string small = many ? "<size=60%>" : "<size=70%>";
        var sb = new StringBuilder(many ? "<size=85%>" : "");
        sb.Append(over ? Tr("What everyone did in your last session:") : Tr("What everyone has done in this session:")).Append('\n').Append(small);
        for (int i = 0; i < TallyBook.Columns; i++) sb.Append(At(i)).Append(Head((Counted)i));
        sb.Append("</size>");
        for (int n = 0; n < table.Rows.Count; n++)
        {
            var row = table.Rows[n];
            sb.Append('\n');
            if (n == table.Me) sb.Append("<b>");
            if (!row.Here) sb.Append(Grey);
            sb.Append(plain(Fit(row.Name.Length > 0 ? row.Name : "?", row.Title == null ? LongNameWidth : NameWidth)));
            if (row.Title is { } title) sb.Append("  ").Append(small).Append(Orange).Append(Title(title)).Append("</color></size>");
            for (int i = 0; i < TallyBook.Columns; i++)
            {
                bool leads = row.Title == (Counted)i;
                string number = (Counted)i == Counted.Walked ? Distance(row.Counts[i]) : Short(row.Counts[i]);
                sb.Append(At(i)).Append(leads ? Orange : "").Append(number).Append(leads ? "</color>" : "");
            }
            if (!row.Here) sb.Append("</color>");
            if (n == table.Me) sb.Append("</b>");
        }
        if (table.More > 0) sb.Append('\n').Append(Grey).Append(Trf($"and {table.More} more players")).Append("</color>");
        if (table.Robots.Any(n => n > 0))
        {
            sb.Append('\n').Append(Tr("All robots"));
            for (int i = 0; i < table.Robots.Length; i++) sb.Append(At(i)).Append(Short(table.Robots[i])); // the first three, as the players have them
        }
        return sb.ToString();
    }

    private static string At(int column) => string.Create(CultureInfo.InvariantCulture, $"<pos={First + column * Wide:0.#}%>");

    /// <summary>At most 7 letters: 123 456, 1.23M, 45.6B.</summary>
    public static string Short(long n)
    {
        if (n < 1_000_000) return n.ToString("#,0", CultureInfo.InvariantCulture).Replace(',', ' ');
        int unit = 0;
        double of = n / 1e6;
        for (; of >= 1000 && unit < 3; unit++) of /= 1000;
        double step = of < 10 ? 100 : of < 100 ? 10 : 1;
        return (Math.Floor(of * step) / step).ToString(CultureInfo.InvariantCulture) + "MBTQ"[unit]; // the last is a quadrillion
    }

    public static string Distance(long metres) => metres < 1000 ? $"{metres} m"
        : metres < 100_000 ? string.Create(CultureInfo.InvariantCulture, $"{metres / 100 / 10.0:0.0} km") : Short(metres / 1000) + " km";

    /// <summary>About how many letters of the usual width a text is wide: Chinese, Japanese and Korean ones are twice that.</summary>
    public static double Width(string text) => text.Sum(Width);
    private static double Width(char c) => c >= 0x1100 && !char.IsSurrogate(c) ? 2 : char.IsUpper(c) || c is 'm' or 'w' ? 1.3 : 1;

    private static string Fit(string name, double width)
    {
        if (Width(name) <= width) return name;
        int n = 0;
        for (double left = width - 1; (left -= Width(name[n])) >= 0; n++) { }
        if (n > 0 && char.IsHighSurrogate(name[n - 1])) n--;
        return name[..n].TrimEnd() + "...";
    }
}
