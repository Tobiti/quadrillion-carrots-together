using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Files as older versions of the mod wrote them, turned into today's form the first time they are read. This is the only
/// place that knows the old forms. The old file stays beside the new one, under a name that nothing reads.
/// The others haven't changed since 1.0.2: qcmp-inventory/*.json, qcmp-player-id.txt, qcmp.ini, and the host's world itself.
/// </summary>
internal static class OldFiles
{
    /// <summary>The others' inventories beside a world (Sync.Saved), as today's file has them, even if they can't be written.
    /// 1.0.2.1 and 1.0.2.2 had the newest state at the top of the file and those before it in "before". 1.0.2 had one state,
    /// and nothing said which save of the world it goes with: it counts as that of the one being loaded.</summary>
    public static byte[] Players(string path, double loadedAt)
    {
        var text = File.ReadAllBytes(path);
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
        var now = ms.ToArray();
        Replace(path, now);
        return now;
    }

    private static void Replace(string path, byte[] now)
    {
        try
        {
            // With its time: whoever goes back to an older version and then updates again has two.
            var kept = $"{path}.{File.GetLastWriteTime(path):yyyyMMdd-HHmmss}.old";
            File.Copy(path, kept, overwrite: true);
            File.WriteAllBytes(path + ".tmp", now);
            File.Move(path + ".tmp", path, overwrite: true);
            Log.Info($"old files: {path} has today's form now; as it was: {kept}");
        }
        catch (Exception e) { Log.Error($"old files: {path} couldn't be written in today's form and stays as it is", e); }
    }
}
