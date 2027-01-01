using System.Text;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Files as older versions of the mod wrote them, turned into today's form the first time they are read. This is the only
/// place that knows the old forms. The old file stays beside the new one, under a name that nothing reads.
/// The others haven't changed since 1.0.2: qcmp-inventory/*.json, qcmp-player-id.txt, and the host's world itself.
/// </summary>
internal static class OldFiles
{
    /// <summary>The others' inventories beside a world (Sync.Saved), as today's file has them, even if they can't be written.</summary>
    public static byte[] Players(string path, double loadedAt)
    {
        var text = File.ReadAllBytes(path);
        var now = Players(text, loadedAt);
        if (now != text) Replace(path, now);
        return now;
    }

    /// <summary>The same with what is in such a file; no file is written. 1.0.2.1 and 1.0.2.2 had the newest state at the top of it and
    /// those before in "before". 1.0.2 had one state, and nothing said which save of the world it goes with: it counts as that of the
    /// one being loaded.</summary>
    public static byte[] Players(byte[] text, double loadedAt)
    {
        using var doc = JsonDocument.Parse(text);
        var old = doc.RootElement;
        if (old.TryGetProperty("saves", out _)) return text;
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("run_id", old.GetProperty("run_id").GetString());
            w.WriteStartArray("saves");
            State(old);
            if (old.TryGetProperty("before", out var before)) foreach (var e in before.EnumerateArray()) State(e);
            w.WriteEndArray();
            w.WriteEndObject();

            void State(JsonElement e)
            {
                w.WriteStartObject();
                if (!e.TryGetProperty("play_seconds", out _)) w.WriteNumber("play_seconds", loadedAt);
                foreach (var p in e.EnumerateObject()) if (p.Name is not ("run_id" or "before")) p.WriteTo(w);
                w.WriteEndObject();
            }
        }
        return ms.ToArray();
    }

    /// <summary>qcmp.ini: an update doesn't touch the player's own, so settings that came since would only be known to who reads the
    /// notes. They go at the end as a new file has them (template), and nothing that is there changes. True if the file is another now.</summary>
    public static bool Settings(string ini, string template)
    {
        if (!File.Exists(ini)) return false;
        var (text, encoding, newline) = ReadText(ini);
        var wanted = template.ReplaceLineEndings("\n").TrimEnd().Split('\n');

        // From before Steam multiplayer: role = off and name = Player were the defaults, and would hide the Multiplayer screen and
        // the name on Steam. A new file, with what the player chose.
        if (text.Contains("# role: off | host | client"))
        {
            var chosen = new Dictionary<string, string>();
            foreach (var line in text.Split('\n'))
                if (Setting(line, false) is { Length: > 0 } key) chosen[key] = line[(line.IndexOf('=') + 1)..].Trim();
            if (chosen.GetValueOrDefault("role", "").Equals("off", StringComparison.OrdinalIgnoreCase)) chosen.Remove("role");
            if (chosen.GetValueOrDefault("name") == "Player") chosen.Remove("name");
            var file = wanted.Select(line => Setting(line, true) is var key && chosen.TryGetValue(key, out var value) ? $"{key} = {value}" : line);
            return Replace(ini, Bytes(string.Join(newline, file) + newline));
        }

        var there = text.Split('\n').Select(line => Setting(line, true)).ToHashSet();
        List<string> added = [], names = [], about = []; // about: the comment above a setting
        foreach (var line in wanted)
        {
            about.Add(line);
            var key = Setting(line, true);
            if (key.Length == 0 && line.Length > 0) continue;
            if (key.Length > 0 && !there.Contains(key)) { added.AddRange(about); names.Add(key); }
            about.Clear();
        }
        if (names.Count == 0) return false;
        if (text.Length > 0 && !text.EndsWith('\n')) text += newline;
        text += string.Join(newline, ["", "# New since this file was written:", .. added]) + newline;
        return Replace(ini, Bytes(text), $"new settings at its end: {string.Join(", ", names)}");

        byte[] Bytes(string s) => [.. encoding.GetPreamble(), .. encoding.GetBytes(s)];
    }

    /// <summary>The setting in this line of qcmp.ini, or "". off: also one behind a #, which is how a file says what there is.</summary>
    private static string Setting(string line, bool off)
    {
        if (off) line = line.TrimStart('#', ';', ' ', '\t');
        int eq = line.IndexOf('=');
        var key = eq < 0 ? "" : line[..eq].Trim();
        return key.All(c => char.IsAsciiLetter(c) || c == '_') ? key.ToLowerInvariant() : "";
    }

    /// <summary>Without a byte order mark, one byte is one character: whatever the encoding, all of it can go back as it was. newline:
    /// how its lines end.</summary>
    public static (string text, Encoding encoding, string newline) ReadText(string path)
    {
        using var r = new StreamReader(path, Encoding.Latin1, detectEncodingFromByteOrderMarks: true);
        var text = r.ReadToEnd();
        return (text, r.CurrentEncoding, text.Contains('\n') && !text.Contains("\r\n") ? "\n" : "\r\n");
    }

    /// <summary>added: what is new in it, if all the old is still there; else the old file is kept.</summary>
    private static bool Replace(string path, byte[] now, string added = "")
    {
        var tmp = $"{path}.{Environment.ProcessId}.tmp"; // several games of a test have one qcmp.ini
        try
        {
            // With its time: whoever goes back to an older version and then updates again has two.
            var kept = $"{path}.{File.GetLastWriteTime(path):yyyyMMdd-HHmmss}.old";
            if (added.Length == 0) File.Copy(path, kept, overwrite: true);
            File.WriteAllBytes(tmp, now);
            File.Move(tmp, path, overwrite: true);
            Log.Info($"old files: {path}: " + (added.Length > 0 ? added : $"it has today's form now; as it was: {kept}"));
            return true;
        }
        catch (Exception e)
        {
            Log.Error($"old files: {path} couldn't be written in today's form and stays as it is", e);
            try { File.Delete(tmp); } catch (Exception) { }
            return false;
        }
    }
}
