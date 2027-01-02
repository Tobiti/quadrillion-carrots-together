// What everyone did this evening (TallyBook.cs): the host's book, who gets which title, the message about it, and the page. No game needed:
//   dotnet run -c Release --project harness/tallycheck
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Qcmp;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) bad++; }

long[] Did(long pulled = 0, long collected = 0, long coins = 0, long blasted = 0, long mandragoras = 0, long emotes = 0, long walked = 0, long robotsPulled = 0, long robotsCollected = 0, long robotsCoins = 0) =>
    [pulled, collected, coins, blasted, mandragoras, emotes, walked, robotsPulled, robotsCollected, robotsCoins];
byte[] Bytes(Action<BinaryWriter> body) { var ms = new MemoryStream(); body(new BinaryWriter(ms)); return ms.ToArray(); }
BinaryReader Reader(byte[] data) => new(new MemoryStream(data));
string Clean(string name) => name.Replace("\n", " "); // the mod's own (Net.CleanName) needs more of it
string Plain(string name) => name.Replace("<", "<\u200B"); // as Menu.Plain

// ---------------------------------------------------------------- the book

{
    var (book, ids) = (new TallyBook(), new List<string>());
    TallyRow Row(string id, params string[] here) { var table = book.Table(here, ids); return table.Rows[ids.IndexOf(id)]; }
    book.Report("", "Host", 1, Did(pulled: 5));
    book.Report("id-a", "Ann", 77, Did(pulled: 10, walked: 100));
    book.Report("id-a", "Ann", 77, Did(pulled: 30, walked: 150));
    book.Report("id-a", "Ann", 77, Did(pulled: 30, walked: 150));
    Check(Row("id-a", "", "id-a").Counts.SequenceEqual(Did(pulled: 30, walked: 150)[..TallyBook.Columns]), "each report is the sum so far: one that comes twice changes nothing");
    book.Report("id-a", "Ann", 78, Did(pulled: 2));
    Check(Row("id-a").Counts[0] == 32, "who comes back begins at zero, and goes on from what they had");
    book.Report("id-a", "", 78, Did(pulled: 4));
    book.Report("id-a", "Ann B.", 79, Did(pulled: 1));
    Check(Row("id-a") is { Name: "Ann B." } ann && ann.Counts[0] == 35 && ann.Counts[6] == 150, "also the second time, and with another name");
    Check(!Row("id-a", "").Here && Row("id-a", "id-a").Here && ids.Count == 2, "who is gone stays in the book");
    book.Report("id-a", "Ann B.", 79, Did(pulled: 1), number: 3);
    Check(Row("id-a").Player == 3 && Row("").Player == 0, "with the number they had");
    book.Report("id-a", "Ann B.", 79, Did(pulled: 1), number: 5);
    Check(Row("id-a", "id-a").Player == 5, "and the one they have now, when they are back");
    book.Report("id-b", "Ann B.", 5, Did(pulled: 1));
    Check(book.Table([], ids).Rows.Count(r => r.Name == "Ann B.") == 2, "two players with the same name are two");
    for (ulong run = 100; run < 120; run++) book.Report("id-b", "Ann B.", run, Did(coins: TallyBook.Most));
    Check(Row("id-b").Counts[2] == TallyBook.Most, "no number grows over the biggest there is");
    book.Report("id-a", "Ann", 79, Did(robotsPulled: 3, robotsCoins: 5));
    book.Report("", "Host", 1, Did(pulled: 5, robotsPulled: 100, robotsCollected: 90, robotsCoins: 80));
    Check(book.Table([], ids).Robots.SequenceEqual([103L, 90, 85]), "what each game saw the robots do is one line");
}

// ---------------------------------------------------------------- titles

{
    Dictionary<string, Counted?> Titles(params long[][] all)
    {
        var (book, ids) = (new TallyBook(), new List<string>());
        for (int i = 0; i < all.Length; i++) book.Report($"{i}", $"P{i}", 1, all[i]);
        var table = book.Table([], ids);
        return ids.Zip(table.Rows, (id, row) => (id, row.Title)).ToDictionary(x => x.id, x => x.Title);
    }
    Check(Titles(Did(pulled: 5))["0"] == null, "nobody leads alone");
    var t = Titles(Did(pulled: 5, coins: 10), Did(pulled: 4, coins: 30), Did());
    Check(t["0"] == Counted.Pulled && t["1"] == Counted.Coins && t["2"] == null, "a title for each who leads in something, none for who doesn't");
    t = Titles(Did(pulled: 10, coins: 100), Did(pulled: 9, coins: 1));
    Check(t["0"] == Counted.Coins && t["1"] == null, "only one each: for what they did the biggest part of; the second doesn't get the other one");
    t = Titles(Did(pulled: 7), Did(pulled: 7));
    Check(t.Values.All(x => x == null), "nobody leads with as much as another one");
    var rnd = new Random(3);
    bool fair = true;
    for (int round = 0; round < 2000; round++)
    {
        var all = Enumerable.Range(0, rnd.Next(2, 20)).Select(_ => Enumerable.Range(0, TallyBook.All).Select(_ => (long)rnd.Next(rnd.Next(2) * 6)).ToArray()).ToArray();
        var got = Titles(all);
        foreach (var (id, title) in got)
            if (title is { } what && (all[int.Parse(id)][(int)what] is 0 || all.Where((_, i) => $"{i}" != id).Any(a => a[(int)what] >= all[int.Parse(id)][(int)what]))) fair = false;
        fair &= got.Values.Where(x => x != null).Distinct().Count() == got.Values.Count(x => x != null);
    }
    Check(fair, "2000 evenings: every title goes to one player, who did more of it than any other");
}

// ---------------------------------------------------------------- the order, and too many

{
    var (book, ids) = (new TallyBook(), new List<string>());
    for (int i = 0; i < 30; i++) book.Report($"id-{i}", $"P{i}", 1, Did(pulled: i, collected: 100 - i));
    var here = Enumerable.Range(0, 16).Select(i => $"id-{i}").ToList();
    var table = book.Table(here, ids);
    Check(table.Rows.Count == TallyBook.MaxRows && table.More == 13 && here.All(ids.Contains) && ids.Contains("id-29"), "of 30 players all 16 who are here, and the best of the others");
    Check(table.Rows.Select(r => r.Counts[0]).SequenceEqual(table.Rows.Select(r => r.Counts[0]).OrderDescending()), "most carrots first");
    Check(table.Rows.Zip(ids, (r, id) => r.Name == "P" + id[3..] && r.Here == here.Contains(id)).All(x => x), "each row is that of its id");
    for (int i = 0; i < 500; i++) { book.Report("id-3", "P3", 1, Did(pulled: 3)); book.Report($"id-new-{i}", "New", 1, Did()); }
    Check(book.Count == TallyBook.MaxPlayers && book.Table(["id-3"], ids).Rows.Any(r => r is { Name: "P3", Here: true }), "500 more come and go: the book doesn't grow, and who is here stays in it");
}

// ---------------------------------------------------------------- messages

TallyTable Full(int rows, Func<int, string> name, long n = 123_456_789)
{
    var (book, ids) = (new TallyBook(), new List<string>());
    for (int i = 0; i < rows; i++) book.Report($"secret-{i}", name(i), 1, Did(n + i, n, n * 2 + i % 3, n, i == 4 ? 7 : 1, n, n, n, n, n), (byte)i);
    return book.Table([.. Enumerable.Range(0, rows).Where(i => i % 3 != 0).Select(i => $"secret-{i}")], ids);
}
{
    var report = Bytes(w => TallyBook.WriteReport(w, 0xFEDCBA9876543210, Did(1, 2, TallyBook.Most, 300, 0, 70_000)));
    Check(TallyBook.ReadReport(Reader(report)) is { Run: 0xFEDCBA9876543210 } told && told.Counts.SequenceEqual(Did(1, 2, TallyBook.Most, 300, 0, 70_000)), $"a report comes out as it went in ({report.Length} bytes)");
    Check(Enumerable.Range(0, report.Length).All(n => TallyBook.ReadReport(Reader(report[..n])) == null) && TallyBook.ReadReport(Reader([.. report, 0])) == null, "one that is cut short or too long is none");
    Check(TallyBook.ReadReport(Reader(Bytes(w => TallyBook.WriteReport(w, 1, Did(pulled: -1))))) == null && TallyBook.ReadReport(Reader(Bytes(w => TallyBook.WriteReport(w, 1, Did(coins: TallyBook.Most + 1))))) == null,
        "nor is one with less than nothing, or with more than there is");

    var table = Full(17, i => $"Player {i}");
    var sent = Bytes(w => table.Write(w, 5));
    var read = TallyTable.Read(Reader(sent), Clean);
    Check(read is { Me: 5, More: 0 } && read.Robots.SequenceEqual(table.Robots) && read.Rows.Zip(table.Rows, (a, b) => a.Name == b.Name && a.Player == b.Player && a.Here == b.Here && a.Title == b.Title && a.Counts.SequenceEqual(b.Counts)).All(x => x) && read.Rows.Count == 17 && read.Rows.Select(r => r.Player).Distinct().Count() == 17,
        $"the table comes out as it went in: {sent.Length} bytes for 17 players");
    Check(!Encoding.UTF8.GetString(sent).Contains("secret"), "without anybody's id");
    Check(TallyTable.Read(Reader(Bytes(w => table.Write(w, -1))), Clean) is { Me: -1 }, "also for a player who isn't in it yet");
    Check(Enumerable.Range(0, sent.Length).All(n => TallyTable.Read(Reader(sent[..n]), Clean) == null) && TallyTable.Read(Reader([.. sent, 1]), Clean) == null, "one that is cut short or too long is none");
    TallyTable With(TallyRow row) => table with { Rows = [row, .. table.Rows.Skip(1)] };
    var first = table.Rows[0];
    Check(new[] { table with { Rows = [.. table.Rows, first] }, With(first with { Title = (Counted)TallyBook.Columns }), With(first with { Counts = [-1, 0, 0, 0, 0, 0, 0] }), table with { Robots = [0, 0, long.MaxValue] } }
        .All(t => TallyTable.Read(Reader(Bytes(w => t.Write(w, 0))), Clean) == null) && TallyTable.Read(Reader(Bytes(w => table.Write(w, 17))), Clean) == null, "nor is one with 18 rows, a title or a row there isn't, or impossible numbers");
    Check(TallyTable.Read(Reader(Bytes(w => With(first with { Name = "a\nb" }).Write(w, 0))), Clean)!.Rows[0].Name == "a b", "every name is cleaned");
    var rnd = new Random(8);
    for (int i = 0; i < 200_000; i++)
    {
        var broken = (byte[])sent.Clone();
        for (int n = rnd.Next(1, 4); n > 0; n--) broken[rnd.Next(broken.Length)] = (byte)rnd.Next(256);
        if (TallyTable.Read(Reader(broken), Clean) is { } t) TallyPage.Text(t, false, Plain);
        var noise = new byte[rnd.Next(60)];
        rnd.NextBytes(noise);
        TallyTable.Read(Reader(noise), Clean);
        TallyBook.ReadReport(Reader(noise));
    }
    Check(true, "200000 broken tables and random messages: no exception");
}

// ---------------------------------------------------------------- the page

{
    Check(new (long, string)[] { (0, "0"), (999, "999"), (12_345, "12 345"), (999_999, "999 999"), (1_000_000, "1M"), (1_239_999, "1.23M"), (45_678_000, "45.6M"), (999_999_999, "999M"), (1_000_000_000, "1B"),
        (7_770_000_000_000, "7.77T"), (2_500_000_000_000_000, "2.5Q"), (TallyBook.Most, "1000Q") }.All(x => TallyPage.Short(x.Item1) == x.Item2), "big numbers are short");
    Check(TallyPage.Distance(999) == "999 m" && TallyPage.Distance(1000) == "1.0 km" && TallyPage.Distance(12_399) == "12.3 km" && TallyPage.Distance(123_456) == "123 km", "and distances");

    var text = TallyPage.Text(Full(3, i => i == 1 ? "<size=900%><b>big" : $"P{i}"), false, Plain);
    Check(text.Contains("<\u200Bsize=900%><\u200Bb>big") && !text.Contains("<size=900%>"), "a name is shown as it is, not as formatting");
    Check(Regex.Count(text, "<color=") == Regex.Count(text, "</color>") && Regex.Count(text, "<b>") == Regex.Count(text, "</b>"), "all formatting ends");

    string[] names = ["", "Al", "A name with just 32 letters in it", "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWWWW", "名前がとても長いプレイヤーの名前はここに書いてあります", "\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955\U0001F955"];
    string[] codes = ["en", .. Assembly.GetExecutingAssembly().GetManifestResourceNames().Select(n => n.Split('.')[1])];
    Check(codes.Length == 13, $"{codes.Length} languages");
    foreach (var code in codes)
    {
        Lang.Use(code);
        var wrong = new List<string>();
        for (var what = (Counted)0; (int)what < TallyBook.Columns; what++)
        {
            if (TallyPage.Width(TallyPage.Head(what)) > TallyPage.HeadWidth) wrong.Add($"{TallyPage.Head(what)} is too long ({TallyPage.Width(TallyPage.Head(what)):0.#})");
            if (TallyPage.Width(TallyPage.Title(what)) > TallyPage.TitleWidth) wrong.Add($"{TallyPage.Title(what)} is too long ({TallyPage.Width(TallyPage.Title(what)):0.#})");
        }
        var table = Full(17, i => names[i % names.Length], 987_654) with { More = 40 };
        table.Me = 3;
        foreach (bool over in new[] { false, true })
        {
            var lines = TallyPage.Text(table, over, Plain).Split('\n');
            if (lines.Length != 17 + 4) wrong.Add($"{lines.Length} lines");
            foreach (var line in lines[2..19])
            {
                // What stands before the first number has to end before it.
                var name = Regex.Match(line, @"^(?:<[^>\u200B]*>)*([^<]*)(?:<size=60%><color=#\w+>([^<]*))?");
                double wide = TallyPage.Width(name.Groups[1].Value) + 0.7 * TallyPage.Width(name.Groups[2].Value);
                if (wide > 33.5) wrong.Add($"'{name.Groups[1].Value}{name.Groups[2].Value}' is {wide:0.#} wide");
                if (Regex.Count(line, "<pos=") != TallyBook.Columns) wrong.Add("a column is missing");
                if (line.Any(char.IsSurrogate) && Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(line)) != line) wrong.Add("half a letter");
            }
        }
        Check(wrong.Count == 0, $"{code}: the page with 17 players{string.Concat(wrong.Distinct().Select(w => "\n     " + w))}");
    }
    Lang.Use("en");
}

Console.WriteLine(bad == 0 ? "all ok" : $"{bad} FAILED");
return bad == 0 ? 0 : 1;
