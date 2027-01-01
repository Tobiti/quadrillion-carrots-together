using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Qcmp;

/// <summary>The files an older version leaves behind (OldFiles.cs), in the forms its code wrote them in: after the update
/// everyone still has everything, and the old file is still there.</summary>
internal static class FileChecks
{
    private const string Ann = "a0000000000000000000000000000001", Ben = "b0000000000000000000000000000002";

    private static string Inv(int rev, string name, int carrots, int keys, string more = "") =>
        $$"""{ "rev": {{rev}}, "name": "{{name}}", "carrots": {{carrots}}, "keys": {{keys}}, "mandragoras": 1, "ultimate_points": 7, "carrots_by_field": [ {{carrots - 2}}, 2 ]{{more}} }""";

    private const string Gifts = """, "gifts": [ { "id": 9, "state": 0, "fields": [ 0, 1 ] } ]""";
    private const string Deals = """, "host_gifts": [ { "id": 8, "state": 1, "fields": [ 4 ] } ], "deals": [ { "id": 9, "from": "a0000000000000000000000000000001", "to": "", "taken": -1, "from_done": false, "to_done": false, "fields": [ 0, 1 ] } ]""";

    public static void Run(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("qcmp-filecheck-").FullName;
        try { Run(check, dir); }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static void Run(Action<bool, string> check, string dir)
    {
        string Put(string name, string text)
        {
            Directory.CreateDirectory(Path.Combine(dir, name));
            var path = Path.Combine(dir, name, "qcmp-players-0123456789abcdef0123456789abcdef.json");
            File.WriteAllText(path, text);
            return path;
        }
        string[] Kept(string path) => Directory.GetFiles(Path.GetDirectoryName(path)!, "*.old");
        static bool Same(byte[] json, string expected)
        {
            using var a = JsonDocument.Parse(json);
            using var b = JsonDocument.Parse(expected);
            return JsonElement.DeepEquals(a.RootElement, b.RootElement);
        }
        static string Today(params string[] saves) => $$"""{ "run_id": "0123", "saves": [ {{string.Join(", ", saves)}} ] }""";

        // 1.0.2 (and 1.0.0, 1.0.1): one state, and not of which save.
        var two = $$"""{ "{{Ann}}": {{Inv(41, "Änn 🥕", 12, 3, Gifts)}}, "{{Ben}}": {{Inv(7, "Ben", 5, 0)}} }{{Deals}}""";
        var text = $$"""{ "run_id": "0123", "players": {{two}} }""";
        var today = Today($$"""{ "play_seconds": 1234.5678901234567, "players": {{two}} }""");
        var file = Put("1.0.2", text);
        check(Same(OldFiles.Players(file, 1234.5678901234567), today) && Same(File.ReadAllBytes(file), today),
            "files of 1.0.2: everyone's inventory and the gifts on their way, with the save that is loaded");
        check(Kept(file) is [var old] && File.ReadAllText(old) == text, "files of 1.0.2: the old file is kept as it was");
        var now = File.ReadAllBytes(file);
        check(OldFiles.Players(file, 99).SequenceEqual(now) && File.ReadAllBytes(file).SequenceEqual(now) && Kept(file).Length == 1
              && Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp").Length == 0, "files of 1.0.2: converted once");

        // 1.0.2.1 and 1.0.2.2: the newest at the top, the two before it in a list.
        var (newest, second) = ($$""" "play_seconds": 300.25, "players": { "{{Ann}}": {{Inv(43, "Ann", 30, 1)}} } """, $$"""{ "play_seconds": 200.125, "players": {{two}} }""");
        const string Empty = """{ "play_seconds": 100, "players": {} }""";
        text = $$"""{ "run_id": "0123", {{newest}}, "before": [ {{second}}, {{Empty}} ] }""";
        today = Today($"{{ {newest} }}", second, Empty);
        file = Put("1.0.2.1", text);
        check(Same(OldFiles.Players(file, 200.125), today) && Same(File.ReadAllBytes(file), today), "files of 1.0.2.1 and 1.0.2.2: all three states, each still with its save");
        check(Kept(file) is [var old2] && File.ReadAllText(old2) == text, "files of 1.0.2.1 and 1.0.2.2: the old file is kept as it was");

        // It can't be written: nobody notices, and nothing is lost.
        file = Put("locked", text);
        int errors = Log.Errors;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            check(Same(OldFiles.Players(file, 200.125), today) && File.ReadAllText(file) == text && Log.Errors == errors + 1,
                "an old file that can't be replaced: read all the same, left as it was, said in the log");
        check(Same(OldFiles.Players(file, 200.125), today) && Same(File.ReadAllBytes(file), today), "and converted the next time");

        foreach (var broken in new[] { text[..^40], "", "{}", "[]" })
        {
            file = Put("broken", broken);
            bool threw = false;
            try { OldFiles.Players(file, 1); }
            catch (Exception) { threw = true; } // Sync.LoadPlayers says so and keeps a copy
            check(threw && File.ReadAllText(file) == broken && Kept(file).Length == 0, $"a broken file of {broken.Length} characters: left as it is");
        }

        Settings(check, dir, Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..")));

        // That today's form is the one the mod reads and writes: every name in it is in the code that does.
        var src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/qcmp"));
        var code = string.Concat(new[] { "Players.cs", "EmoteNode.cs" }.Select(f => File.ReadAllText(Path.Combine(src, f))));
        var names = Regex.Matches(Regex.Replace(today, "\"(a|b)0+[12]\"", ""), "\"([a-z_]+)\":").Select(m => m.Groups[1].Value).ToHashSet();
        var unknown = names.Where(n => !code.Contains($"\"{n}\"")).ToList();
        check(names.Count > 15 && unknown.Count == 0 && !code.Contains("\"before\""), $"all {names.Count} names in the file are known to the code{string.Concat(unknown.Select(n => " " + n))}");
    }

    /// <summary>qcmp.ini: new settings get into the player's own, and nothing else in it changes.</summary>
    private static void Settings(Action<bool, string> check, string dir, string repo)
    {
        var ini = Path.Combine(dir, "qcmp.ini");
        var template = File.ReadAllText(Path.Combine(repo, "dist/qcmp.ini"));
        string[] Kept() => Directory.GetFiles(dir, "*.old");
        static Dictionary<string, string> Read(byte[] file) => Regex.Matches(Encoding.UTF8.GetString(file), @"^\uFEFF?(\w+) *= *(.*?)\r?$", RegexOptions.Multiline).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        var all = Read(Encoding.UTF8.GetBytes(template));

        // The settings that are offered are those that the mod reads, but for the ones for tests.
        var code = File.ReadAllText(Path.Combine(repo, "src/qcmp/Config.cs"));
        var reads = Regex.Matches(Regex.Match(code, @"foreach \(var key in new\[\] \{(.*?)\}").Groups[1].Value + string.Concat(Regex.Matches(code, @"^        new\(""\w+"",", RegexOptions.Multiline)), @"""(\w+)""")
            .Select(m => m.Groups[1].Value).Except(["send_rate", "tag", "window", "save_all"]).Order().ToList();
        File.WriteAllText(ini, "");
        check(OldFiles.Settings(ini, template), "an empty qcmp.ini gets everything");
        var offered = Regex.Matches(File.ReadAllText(ini), @"^(?:# )?([a-z_]+) =", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Order().ToList();
        check(reads.Count > 25 && offered.SequenceEqual(reads), $"all {reads.Count} settings that the mod reads, and no other{string.Concat(offered.Except(reads).Concat(reads.Except(offered)).Select(s => " " + s))}");

        File.WriteAllText(ini, template);
        check(!OldFiles.Settings(ini, template) && File.ReadAllText(ini) == template && Kept().Length == 0, "a file of this version stays as it is");

        // One of an older version, in several encodings, with what the player made of it.
        var mine = Regex.Replace(template, @"(?:# .*\r\n)+(?:emote_button|update_check|friends_may_host) = .*\r\n", "").Replace("name =", "name = Möhre # meine").Replace("chat = 1", "#chat = 1").Replace("tweaks = 0", "  tweaks=1");
        foreach (var (what, encoding, text) in new (string, Encoding, string)[]
                 {
                     ("UTF-8", new UTF8Encoding(false), mine), ("UTF-8 with its mark", new UTF8Encoding(true), mine), ("Windows' own", Encoding.Latin1, mine),
                     ("UTF-16", Encoding.Unicode, mine), ("Unix lines", new UTF8Encoding(false), mine.Replace("\r\n", "\n")), ("no line break at the end", new UTF8Encoding(false), mine.TrimEnd()),
                 })
        {
            File.WriteAllText(ini, text, encoding);
            var before = File.ReadAllBytes(ini);
            check(OldFiles.Settings(ini, template) && File.ReadAllBytes(ini).AsSpan().StartsWith(before) && Kept().Length == 0, $"{what}: everything that was there is there, byte for byte");
            var added = File.ReadAllText(ini, encoding)[(text.Length)..];
            check(Regex.Matches(added, @"^(\w+) = (.*?)\r?$", RegexOptions.Multiline) is [var one, var two, var three] && one.Value.Trim() == "update_check = 1" && two.Value.Trim() == "friends_may_host = 0" && three.Value.Trim() == "emote_button = dpad_up"
                  && added.Contains("# GitHub, where the mod comes from") && added.Contains("\r\n") != (what == "Unix lines") && !added.Replace("\r\n", "").Contains('\r'), "  then the three it didn't have, with what they are for");
            before = File.ReadAllBytes(ini);
            check(!OldFiles.Settings(ini, template) && File.ReadAllBytes(ini).SequenceEqual(before), "  once");
        }

        // From before Steam multiplayer.
        const string First = "# Quadrillion Carrots multiplayer mod settings.\n# role: off | host | client\nrole = off\n# Address of the host\nhost = 10.1.2.3\nport = 1234\n# Name shown to other players\nname = Player\ncontrol_port = 0\n";
        File.WriteAllText(ini, First);
        check(OldFiles.Settings(ini, template), "a file from before Steam multiplayer");
        var now = Read(File.ReadAllBytes(ini));
        check(now.Keys.SequenceEqual(all.Keys) && now.All(e => e.Value == (e.Key == "host" ? "10.1.2.3" : all[e.Key])), "  is a new one, with the address, and without role = off and name = Player, which nobody chose");
        check(Kept() is [var old] && File.ReadAllText(old) == First, "  and the old one is kept");
        File.WriteAllText(ini, First.Replace("role = off", "role = host").Replace("name = Player", "name = Ann").Replace("control_port = 0", "save_dir = D:\\x # y"));
        OldFiles.Settings(ini, template);
        now = Read(File.ReadAllBytes(ini));
        check(now["role"] == "host" && now["name"] == "Ann" && now["save_dir"] == "D:\\x # y", "  what somebody did choose stays");

        File.WriteAllText(ini, mine);
        int errors = Log.Errors;
        using (File.Open(ini, FileMode.Open, FileAccess.Read, FileShare.Read))
            check(!OldFiles.Settings(ini, template) && File.ReadAllText(ini) == mine && Log.Errors == errors + 1 && Directory.GetFiles(dir, "*.tmp").Length == 0, "one that can't be written stays as it is, and the log says so");
        File.Delete(ini);
        check(!OldFiles.Settings(ini, template) && !File.Exists(ini), "none: none is made");
    }
}
