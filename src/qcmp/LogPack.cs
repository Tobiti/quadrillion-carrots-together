using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Qcmp;

/// <summary>
/// The logs in a zip, for a player to send to somebody else: without names, addresses, Steam numbers, the folder of the user and the
/// chat. Names and typed addresses look like any other word, so the log itself has a line for each (Log.Private); the rest is known by
/// its form. The same person or address is called the same throughout, or the logs would be of no use. Knows nothing of the game:
/// emotecheck and linkcheck test it.
/// </summary>
internal sealed partial class LogPack
{
    private const string Hidden = "\u200B"; // the mod puts it into names with a <, for the game's texts
    private const int MostLogs = 10, MostLines = 500; // of each that isn't a log of one start

    // What the mod calls players itself. Without these a log says nothing any more.
    private static readonly string[] NotNames = ["player", "host", "client"];

    private readonly Dictionary<char, List<string>> _words = []; // by first letter, the longest first
    private readonly Dictionary<string, string> _called = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _versions = [];
    private readonly string _game;

    /// <summary>game: the game's folder. privately: names that the logs needn't say themselves.</summary>
    public LogPack(IEnumerable<string> lines, IEnumerable<string> privately, string game)
    {
        _game = game;
        var words = new HashSet<string>(privately, StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var (_, text) = Parts(line);
            if (text.StartsWith(Log.PrivateLine)) words.Add(text[Log.PrivateLine.Length..].Replace(Hidden, ""));
            foreach (Match m in Version().Matches(text)) _versions.Add(m.Groups[1].Value);
        }
        foreach (var w in words.Where(w => !NotNames.Contains(w.ToLowerInvariant()) && !IsAddress(w) && (w.Length > 3 || w.Any(char.IsLetter)))
                     .OrderByDescending(w => w.Length).ThenBy(w => w, StringComparer.Ordinal))
            (_words.TryGetValue(char.ToUpperInvariant(w[0]), out var list) ? list : _words[char.ToUpperInvariant(w[0])] = []).Add(w);
    }

    /// <summary>Typed by the player, with or without a port. Those are found by their form.</summary>
    private static bool IsAddress(string s) => (s.Count(c => c == '.') == 3 || s.Count(c => c == ':') > 1) && IPEndPoint.TryParse(s, out _);

    /// <summary>Writes the zip: the newest logs of the game's starts, and those of version.dll and the setup.</summary>
    public static void Write(string zip, string modDir, string logDir, IEnumerable<string> privately)
    {
        // Read only once: the log of this start goes on meanwhile, and a name that came in between would be in a line but not among the names.
        static (string File, List<string> Lines, int Most) Read(string file, int most) => (file, Lines(file).ToList(), most);
        var logs = new DirectoryInfo(logDir).GetFiles("qcmp-*.log").OrderByDescending(f => f.LastWriteTimeUtc).Take(MostLogs).Select(f => Read(f.FullName, int.MaxValue))
            .Where(f => f.Lines.Take(50).Any(l => Parts(l).text.StartsWith(Log.PrivateLine))) // one of an older version doesn't say which names are in it
            .Concat(new[] { Path.Combine(modDir, "boot.log"), Path.Combine(logDir, "update.log") }.Where(File.Exists).Select(f => Read(f, MostLines))).ToList();
        var pack = new LogPack(logs.SelectMany(f => f.Lines), privately, Path.GetDirectoryName(modDir) ?? modDir);
        var tmp = zip + ".tmp";
        try
        {
            using (var z = new ZipArchive(File.Create(tmp), ZipArchiveMode.Create))
                foreach (var (file, lines, most) in logs)
                {
                    using var w = new StreamWriter(z.CreateEntry(pack.Clean(Path.GetFileName(file))).Open(), new UTF8Encoding(false));
                    foreach (var line in lines.TakeLast(most))
                        if (pack.Line(line) is { } clean) w.WriteLine(clean);
                }
            File.Move(tmp, zip, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception) { } // it's on the player's desktop
            throw;
        }
    }

    private static IEnumerable<string> Lines(string path)
    {
        // The log of this start is still being written.
        using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (r.ReadLine() is { } line) yield return line;
    }

    /// <summary>A line of a log as others may read it, or null if there is nothing left of it.</summary>
    public string? Line(string line)
    {
        var (start, text) = Parts(line);
        if (text.StartsWith(Log.PrivateLine)) return null;
        // What players wrote is nobody else's business. What the mod itself writes into the chat starts with a *, like some names.
        if (text.StartsWith("chat: ") && (!text.StartsWith("chat: * ") && !text.StartsWith("chat: game input ") && !text.StartsWith("chat: listening to the game window ")
                || _words.TryGetValue(char.ToUpperInvariant(text[6]), out var names) && names.Any(n => text.AsSpan(6).StartsWith(n, StringComparison.OrdinalIgnoreCase))))
            text = "chat: (a message)";
        return start + Clean(text);
    }

    private static (string start, string text) Parts(string line) => Start().Match(line) is { Success: true } m ? (m.Value, line[m.Length..]) : ("", line);

    public string Clean(string text)
    {
        text = text.Replace(Hidden, "");
        if (_game.Length > 3)
            text = text.Replace(_game, "(game)", StringComparison.OrdinalIgnoreCase).Replace(_game.Replace('\\', '/'), "(game)", StringComparison.OrdinalIgnoreCase);
        text = UserFolder().Replace(text, "(user folder)");
        text = WithoutWords(text);
        text = Mail().Replace(text, m => Called("mail", m.Value));
        text = Number().Replace(text, m => m.Groups[1].Success ? Called("id", m.Value) : m.Value);
        text = Address6().Replace(text, m =>
        {
            var address = IPAddress.TryParse(m.Value, out _) ? m.Value : m.Value.TrimEnd(':', '.');
            return IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.IPv6Any)
                ? Called("address", address) + m.Value[address.Length..] : m.Value;
        });
        // 127.x is every PC itself, and 0.0.0.0 none.
        return Address4().Replace(text, m => m.Value.StartsWith("127.") || m.Value == "0.0.0.0" || _versions.Contains(m.Value) ? m.Value : Called("address", m.Value));
    }

    /// <summary>In one go: a name can be part of what stands for another one.</summary>
    private string WithoutWords(string text)
    {
        StringBuilder? res = null;
        int done = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (!_words.TryGetValue(char.ToUpperInvariant(text[i]), out var list)) continue;
            foreach (var w in list)
            {
                int end = i + w.Length;
                if (end > text.Length || !text.AsSpan(i, w.Length).Equals(w, StringComparison.OrdinalIgnoreCase)) continue;
                // A short one is part of too many words. Some languages put an ending right behind a name, but not in Latin letters.
                if (w.Length < 4 && (i > 0 && Joined(text[i - 1], text[i]) || end < text.Length && Joined(text[end - 1], text[end]))) continue;
                (res ??= new()).Append(text, done, i - done).Append(Called("name", w));
                done = end;
                i = end - 1;
                break;
            }
        }
        return res == null ? text : res.Append(text, done, text.Length - done).ToString();

        static bool Joined(char a, char b) => char.IsAsciiLetterOrDigit(a) && char.IsAsciiLetterOrDigit(b);
    }

    private string Called(string what, string value) =>
        _called.TryGetValue(value, out var c) ? c : _called[value] = $"({what} {_called.Count + 1})";

    [GeneratedRegex(@"^\d\d:\d\d:\d\d\.\d{3} \[.{4}\] \[t\d+\] ")] private static partial Regex Start();
    /// <summary>Four numbers with points between them are an address, unless they are called a version somewhere.</summary>
    [GeneratedRegex(@"(?:QCMP|version|on GitHub:|installed) (\d+\.\d+\.\d+\.\d+)(?![\d.]*:\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Version();
    /// <summary>Of Windows, of Linux (Proton shows it as Z:), and the PC in a path to another one.</summary>
    [GeneratedRegex(@"(?:[A-Z]:)?[\\/]+(?:Users|home)[\\/]+[^\\/:*?""<>|]+|(?<![\\\w:])\\\\[^\\/\s?.][^\\/\s]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex UserFolder();
    /// <summary>Parts of it may be names, and are gone by then.</summary>
    [GeneratedRegex(@"(?:\(name \d+\)|[\w.+-])+@(?:\(name \d+\)|[\w.-])*\w\)?")] private static partial Regex Mail();
    /// <summary>A longer one is a checksum. 32: a player's id of the mod, or a world's. From 15 digits: Steam's, of a player or a lobby.</summary>
    [GeneratedRegex(@"[0-9A-F]{33,}|([0-9A-F]{32}|[0-9A-F]{8}(?:-[0-9A-F]{4}){3}-[0-9A-F]{12}|\d{15,}|\[[A-Z]:\d:\d+(?::\d+)?\]|STEAM_\d:\d:\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Number();
    [GeneratedRegex(@"(?<![\w:.])(?:[0-9A-F]{1,4})?:[0-9A-F]{0,4}:[0-9A-F:.]*(?:%\w+)?(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Address6();
    [GeneratedRegex(@"(?<![\d.])\d{1,3}(?:\.\d{1,3}){3}(?!\d|\.\d)")] private static partial Regex Address4();
}
