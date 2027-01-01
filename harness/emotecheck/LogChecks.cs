using System.IO.Compression;
using System.Text.RegularExpressions;
using Qcmp;

/// <summary>The logs that players send around (LogPack.cs), with made-up ones in which everything personal is that gets into a log, in
/// the words of the code: nothing of it may be in the zip, and what a log is good for has to be.</summary>
internal static class LogChecks
{
    private const string Ann = "Änn Müller 🥕", Max = "max_mustermann", Hanako = "花子", Short = "Jo", Number = "4711", Tag = "<b>Zoë", AnnId = "76561198012345678", MaxId = "76561197960287930", Lobby = "109775241234567890";

    /// <summary>What may not be in there, in any case of its letters.</summary>
    private static readonly string[] Personal =
    [
        "Änn", "Müller", "🥕", "mustermann", "花子", "4711", "Zoë", AnnId, MaxId, Lobby, "7656119", "24690", "0123abcd", "3f2504e0", // names and numbers
        "84.132", "203.0.113", "192.168", "10.0.0.7", "26.1.2.3", "fe80", "2001:", "db8", "dyndns", "example.org", // addresses
        "Walter", "Familie", "DESKTOP-7GH2", "D:\\Spiele", "Geheim", "NAS-", "deck", // this PC
        "treffen", "Hauptstraße", "0171", "passwort", // the chat
    ];

    private static readonly string Newest = $"""
        20:00:00.001 [INFO] [t1] log started: D:\Spiele der Familie\Quadrillion Carrots\QCMP\logs\qcmp-game-4242.log
        20:00:00.002 [INFO] [t1] private: Walter
        20:00:00.002 [INFO] [t1] private: {Max}
        20:00:00.002 [INFO] [t1] private: karotten.dyndns.example.org
        20:00:00.002 [INFO] [t1] private: E:\Geheim\saves
        20:00:00.003 [INFO] [t1] QCMP 1.0.2.4 starting (protocol 102), role=steam host=karotten.dyndns.example.org port=1234 control_port=0 name={Max} send_rate=20 save_dir=E:\Geheim\saves join=True timeout=15s
        20:00:00.100 [INFO] [t2] hooked il2cpp_runtime_invoke @ 0x7FF8ACD6CF00
        20:00:01.000 [INFO] [t3] private: Walter Mustermann
        20:00:01.000 [INFO] [t3] steam: ready, user {MaxId} (Walter Mustermann)
        20:00:02.000 [INFO] [t3] save guard: no writes to C:\Users\Walter\AppData\LocalLow\OWN IT SOLUTIONS\Quadrillion Carrots
        20:00:02.000 [ERR ] [t3] players: reading c:/users/WALTER~1/Desktop/x.json: System.IO.IOException: access to \\NAS-Keller\saves denied
           at Qcmp.Sync.LoadPlayers() + 0x12c (C:\Users\Walter Mustermann\x)
        20:00:02.500 [INFO] [t3] save file Z:\home\deck\.steam\World.bin -> E:\Geheim\saves\World.bin
        20:00:03.000 [INFO] [t3] udp: bound 0.0.0.0:1234
        20:00:03.000 [INFO] [t3] session: hosting by IP on UDP port 1234 (192.168.178.23, 26.1.2.3, 10.0.0.7)
        20:00:04.000 [INFO] [t3] private: {Ann}
        20:00:04.000 [INFO] [t3] net: player 1 ({Ann}, QCMP 1.0.2.4) joined from Steam {Ann} ({AnnId})
        20:00:04.500 [WARN] [t3] net: {Ann} at 84.132.7.9:50123 has QCMP 1.0.2.3 (protocol 101), we have 1.0.2.4 (protocol 102): turned away
        20:00:05.000 [INFO] [t3] private: {Hanako}
        20:00:05.000 [INFO] [t3] chat: * {Hanako}がゲームに参加しました。
        20:00:05.500 [INFO] [t3] private: {Short}
        20:00:05.500 [INFO] [t3] net: player 3 ({Short}) timed out; Join, job and major are other words, {Short}'s aren't
        20:00:05.500 [INFO] [t3] private: {Number}
        20:00:05.500 [INFO] [t3] net: player 4 ({Number}) left
        20:00:05.600 [INFO] [t3] private: {Tag}
        20:00:05.600 [INFO] [t3] menu: '{Tag.Replace("<", "<\u200B")}'
        20:00:05.700 [INFO] [t3] private: host
        20:00:05.700 [INFO] [t3] net: connected to host as player 2 (reconnected)
        20:00:06.000 [INFO] [t3] chat: {Ann}: Wir treffen uns in der Hauptstraße 5, 0171 2345678: das passwort ist Karotte
        20:00:06.100 [INFO] [t3] chat: {Hanako}: * treffen
        20:00:06.150 [INFO] [t3] private: * Stern
        20:00:06.150 [INFO] [t3] chat: * Stern: treffen
        20:00:06.200 [INFO] [t3] chat: game input off
        20:00:07.000 [INFO] [t3] session: joining karotten.dyndns.example.org:1234 by IP; saves -> D:\Spiele der Familie\Quadrillion Carrots\QCMP\client-save
        20:00:07.000 [INFO] [t3] net: client, host at [2001:db8::8a2e:370:7334]:1234, then fe80::1c2b%12: no answer, and ::1
        20:00:08.000 [INFO] [t3] steam: join requested for lobby {Lobby} (friend {AnnId})
        20:00:08.000 [INFO] [t3] steam: rich presence join '+connect_lobby {Lobby}', from [U:1:24690] or STEAM_0:0:24690
        20:00:09.000 [INFO] [t3] players: took over what {Ann} (0123abcd0123abcd0123abcd0123abcd) had: Carrots: 12
        20:00:09.100 [INFO] [t3] a guid: 3f2504e0-4f89-11d3-9a0c-0305e82c3301, walter@mustermann.example.org
        20:00:09.150 [INFO] [t3] content: reading D:/Spiele der Familie/Quadrillion Carrots/QCMP/mods/hat.zip
        20:00:09.200 [INFO] [t3] mods: Hat 1.2 loaded (hat.zip, e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855)
        20:00:10.000 [INFO] [t3] menu: 'Connect to 203.0.113.5:1234'
        20:00:11.000 [WARN] [t3] send to 203.0.113.5:1234 failed: on DESKTOP-7GH2 (17 failed sends so far)
        20:00:30.000 [INFO] [t3] net: the connection to player 1 ({Ann}) was away for 23 s (more than 15 s: 1 so far in this session)
        """;

    private static readonly string Older = $"""
        18:00:00.001 [INFO] [t1] log started: D:\Spiele der Familie\Quadrillion Carrots\QCMP\logs\qcmp-Walter-77.log
        18:00:00.002 [INFO] [t1] private: Walter
        18:00:04.000 [INFO] [t3] net: player 1 ({Ann}) joined from 84.132.7.9:50999
        18:00:05.000 [INFO] [t3] newest version on GitHub: 1.0.2.5
        """; // Ann's name isn't said in this one, but in the other

    public static void Run(Action<bool, string> check)
    {
        var root = Directory.CreateTempSubdirectory("qcmp-logcheck-").FullName;
        try
        {
            string game = Path.Combine(root, "Spiele der Familie", "Quadrillion Carrots"), mod = Path.Combine(game, "QCMP"), logs = Path.Combine(mod, "logs"), zip = Path.Combine(root, "logs.zip");
            Directory.CreateDirectory(logs);
            // The made-up game folder is the one in the logs.
            string Here(string log) => log.Replace(@"D:\Spiele der Familie\Quadrillion Carrots", game).Replace("D:/Spiele der Familie/Quadrillion Carrots", game.Replace('\\', '/')).ReplaceLineEndings("\r\n");
            void Put(string file, string text, int minutesAgo) { File.WriteAllText(file, text); File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-minutesAgo)); }
            Put(Path.Combine(logs, "qcmp-game-4242.log"), Here(Newest), 0);
            Put(Path.Combine(logs, "qcmp-Walter-77.log"), Here(Older), 10);
            Put(Path.Combine(logs, "qcmp-game-1.log"), $"17:00:00.001 [INFO] [t1] QCMP 1.0.2 starting\r\n17:00:00.002 [INFO] [t1] net: player 1 ({Ann}) joined", 20); // of a version that doesn't say the names
            for (int i = 0; i < 20; i++) Put(Path.Combine(logs, $"qcmp-old-{i}.log"), "16:00:00.001 [INFO] [t1] private: x\r\n16:00:00.002 [INFO] [t1] old", 100 + i);
            Put(Path.Combine(logs, "update.log"), @"installed to C:\Users\Walter\Games", 0);
            Put(Path.Combine(mod, "boot.log"), string.Concat(Enumerable.Range(0, 3000).Select(i => $"[20:00:00 pid {i}] calling qcmp_init\r\n")), 0);
            string[] own = ["Walter", "DESKTOP-7GH2"];

            using (File.Open(Path.Combine(logs, "qcmp-game-4242.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) // as the mod has its own open
                LogPack.Write(zip, mod, logs, own);
            var files = new Dictionary<string, string>();
            using (var z = ZipFile.OpenRead(zip))
                foreach (var e in z.Entries)
                {
                    using var r = new StreamReader(e.Open());
                    files[e.FullName] = r.ReadToEnd();
                }
            var all = string.Join("\n", files.Select(f => f.Key + "\n" + f.Value));
            check(!Directory.EnumerateFiles(root, "*.tmp").Any() && files.Count == 11 && files.ContainsKey("qcmp-game-4242.log") && files.ContainsKey("boot.log") && files.ContainsKey("update.log") && !files.ContainsKey("qcmp-game-1.log"),
                $"logs for others: {files.Count} files, none of a version that doesn't say which names are in it");
            var left = Personal.Where(p => all.Contains(p, StringComparison.OrdinalIgnoreCase)).ToList();
            var never = Personal.Where(p => !(Newest + Older).Contains(p, StringComparison.OrdinalIgnoreCase)).ToList();
            check(never.Count == 0, "all of it is in the made-up logs" + string.Concat(never.Select(p => " not: " + p)));
            check(left.Count == 0, $"no names, numbers, addresses, folders or chat in them{string.Concat(left.Select(p => " " + p))}");
            check(!Regex.IsMatch(all, @"\bJo\b") && all.Contains("Join, job and major are other words"), "a short name goes, and words that have it in them stay");

            var newest = files["qcmp-game-4242.log"];
            var lines = newest.ReplaceLineEndings("\n").TrimEnd().Split('\n');
            check(lines.Length == Newest.Split('\n').Length - Regex.Matches(Newest, "private: ").Count && lines.Count(l => Regex.IsMatch(l, @"^20:00:\d\d\.\d{3} \[(INFO|WARN|ERR )\] \[t\d\] ")) == lines.Length - 1, "every other line is there, with its time");
            string[] kept =
            [
                @"log started: (game)\QCMP\logs\qcmp-game-4242.log", "QCMP 1.0.2.4 starting (protocol 102), role=steam host=(", "port=1234 control_port=0", "join=True timeout=15s", "0x7FF8ACD6CF00",
                @"no writes to (user folder)\AppData\LocalLow", "udp: bound 0.0.0.0:1234", "QCMP 1.0.2.4) joined from Steam (", "has QCMP 1.0.2.3 (protocol 101), we have 1.0.2.4 (protocol 102): turned away",
                "connected to host as player 2 (reconnected)", "chat: (a message)", "chat: game input off", @"saves -> (game)\QCMP\client-save", "Carrots: 12", "no answer, and ::1", "Hat 1.2 loaded (hat.zip, e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855)",
                "was away for 23 s", "at Qcmp.Sync.LoadPlayers() + 0x12c",
            ];
            var gone = kept.Where(k => !newest.Contains(k)).ToList();
            check(gone.Count == 0 && files.Values.Any(f => f.Contains("newest version on GitHub: 1.0.2.5")), "what a log is good for is there" + string.Concat(gone.Select(k => $"\n       not: {k}")));
            string Called(string log, string pattern) => Regex.Match(log, pattern) is { Success: true } m ? m.Groups[1].Value : "nobody";
            var older = files.Single(f => f.Value.Contains("18:00:04")).Value;
            var (ann, annsId, annsPc) = (Called(newest, @"player 1 \((\(name \d+\)), QCMP"), Called(newest, @"joined from Steam .*? \((\(id \d+\))\)"), Called(newest, @"at (\(address \d+\)):50123"));
            check(ann != "nobody" && older.Contains($"player 1 ({ann})") && newest.Contains($"(friend {annsId})") && annsPc != "nobody" && older.Contains($"from {annsPc}:50999"),
                $"the same person and address is called the same everywhere: {ann} {annsId} {annsPc}");
            check(files["boot.log"].Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 500 && files["boot.log"].Contains("pid 2999]"), "of boot.log only the end");

            // What nobody thinks of: all kinds of names, in all kinds of places.
            var rng = new Random(1);
            const string Letters = "abcXYZ019 _-.:|()[]<>'\"\\/*+?$^{}äßÇİıжЖ花ﬁ🥕";
            int seen = 0;
            for (int i = 0; i < 20000; i++)
            {
                var name = string.Concat(Enumerable.Range(0, rng.Next(1, 16)).Select(_ => Letters[rng.Next(Letters.Length)])).Trim();
                if (name.Length < 4) continue;
                string[] log = [$"00:00:00.000 [INFO] [t1] {Log.PrivateLine}{name}", $"00:00:00.001 [INFO] [t1] net: player 1 ({name}) joined, {name}"];
                var clean = new LogPack(log, [], "").Line(log[1])!;
                if (clean.Contains(name, StringComparison.OrdinalIgnoreCase) && seen++ < 5) Console.WriteLine($"     '{name}' -> {clean}");
            }
            check(seen == 0, "20000 made-up names, none left");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
