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
              && !File.Exists(file + ".tmp"), "files of 1.0.2: converted once");

        // 1.0.2.1, 1.0.2.2 and 1.0.2.3: the newest at the top, the two before it in a list.
        var (newest, second) = ($$""" "play_seconds": 300.25, "players": { "{{Ann}}": {{Inv(43, "Ann", 30, 1)}} } """, $$"""{ "play_seconds": 200.125, "players": {{two}} }""");
        const string Empty = """{ "play_seconds": 100, "players": {} }""";
        text = $$"""{ "run_id": "0123", {{newest}}, "before": [ {{second}}, {{Empty}} ] }""";
        today = Today($"{{ {newest} }}", second, Empty);
        file = Put("1.0.2.1", text);
        check(Same(OldFiles.Players(file, 200.125), today) && Same(File.ReadAllBytes(file), today), "files of 1.0.2.1 to 1.0.2.3: all three states, each still with its save");
        check(Kept(file) is [var old2] && File.ReadAllText(old2) == text, "files of 1.0.2.1 to 1.0.2.3: the old file is kept as it was");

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

        // That today's form is the one the mod reads and writes: every name in it is in the code that does.
        var src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/qcmp"));
        var code = string.Concat(new[] { "Players.cs", "EmoteNode.cs" }.Select(f => File.ReadAllText(Path.Combine(src, f))));
        var names = Regex.Matches(Regex.Replace(today, "\"(a|b)0+[12]\"", ""), "\"([a-z_]+)\":").Select(m => m.Groups[1].Value).ToHashSet();
        var unknown = names.Where(n => !code.Contains($"\"{n}\"")).ToList();
        check(names.Count > 15 && unknown.Count == 0 && !code.Contains("\"before\""), $"all {names.Count} names in the file are known to the code{string.Concat(unknown.Select(n => " " + n))}");
    }
}
