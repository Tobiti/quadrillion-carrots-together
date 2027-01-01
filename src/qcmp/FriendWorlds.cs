using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The worlds of friends that this player went on with (CarryOn.cs), as folders and files:
/// QCMP\friends-worlds\2027-01-31_20-15-00 is a save folder like any other, with Game\World.bin and beside it the file with what the
/// others have there (Players.cs). That one also says whose world it is ("world_of"): without that nobody allowed to go on with it.
///   - Each time one goes on with a world it gets a folder of its own. So nothing is ever replaced in here, and joining somebody else,
///     which replaces client-save, doesn't touch any of it.
///   - Nothing in here is deleted by the mod. README.md says that the player may.
/// No game calls here: harness/emotecheck (WorldChecks.cs) runs it without the game.
/// </summary>
internal static class FriendWorlds
{
    /// <summary>A saved world. Of: whose it is, "" = this player's own. At: how long it was played, -1 if nothing says so. Own: the
    /// player's own save of the same world, if they have one: they once hosted it.</summary>
    public sealed record Found(string Folder, string Run, string Of, double At, DateTime Saved, Found? Own = null);

    /// <summary>A name that no folder in there has yet.</summary>
    public static string NewFolder(string friendsWorlds, DateTime now) => WorldCopies.NewFolder(friendsWorlds, ref now);

    /// <summary>What can be gone on with from the main menu, the newest first: those in friends-worlds, and the world of the last host
    /// (client-save), if that one allowed it. before: what was found the last time. Each world has a few MB, and they get more and more:
    /// one that wasn't saved since then isn't read again.</summary>
    public static List<Found> All(string friendsWorlds, string clientSave, string own, List<Found>? before = null)
    {
        var all = new List<Found>();
        var mine = new Dictionary<string, Found?>();
        string[] folders = Directory.Exists(friendsWorlds) ? Directory.GetDirectories(friendsWorlds) : [];
        foreach (var folder in folders.Append(clientSave))
            foreach (var run in Runs(folder))
            {
                var world = before?.Find(w => w.Folder == folder && w.Run == run);
                if (world == null || world.Saved != File.GetLastWriteTime(WorldCopies.WorldIn(folder))) world = Look(folder, run);
                // Without a play time the two files are of different moments, or of different worlds.
                if (world is not { Of.Length: > 0, At: >= 0 }) continue;
                if (!mine.TryGetValue(run, out var same)) mine[run] = same = Look(own, run);
                all.Add(world with { Own = same });
            }
        return all.OrderByDescending(w => w.Saved).ToList();
    }

    private static List<string> Runs(string folder)
    {
        try
        {
            return Directory.GetFiles(Path.Combine(folder, "Game"), WorldCopies.PlayersFile("*")).Select(f => WorldCopies.RunOf(Path.GetFileName(f))).OfType<string>().ToList();
        }
        catch (Exception e) when (WorldCopies.IsDisk(e)) { return []; }
    }

    /// <summary>The save of this world in a save folder. Null if there is none, if it's of another world, or can't be read.</summary>
    public static Found? Look(string folder, string run)
    {
        try
        {
            var file = WorldCopies.WorldIn(folder);
            var saved = File.GetLastWriteTime(file);
            var world = WorldCopies.ReadAll(file);
            if (!WorldCopies.Has(world, Guid.ParseExact(run, "N"))) return null;
            var players = WorldCopies.PlayersBeside(file, run);
            if (!File.Exists(players)) return new(folder, run, "", -1, saved);
            using var doc = JsonDocument.Parse(WorldCopies.ReadAll(players));
            double at = -1;
            if (doc.RootElement.TryGetProperty("saves", out var saves))
                foreach (var s in saves.EnumerateArray()) // the newest first: the one before counts if the world of the newest was never written
                    if (s.GetProperty("play_seconds").GetDouble() is var played && WorldCopies.Has(world, played)) { at = played; break; }
            return new(folder, run, doc.RootElement.TryGetProperty("world_of", out var of) ? of.GetString() ?? "" : "", at, saved);
        }
        catch (Exception e) when (WorldCopies.IsDisk(e) || e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>This very save is on the disk.</summary>
    public static bool Holds(string worldFile, Guid run, double at)
    {
        try { return WorldCopies.ReadAll(worldFile) is var world && WorldCopies.Has(world, run) && WorldCopies.Has(world, at); }
        catch (Exception e) when (WorldCopies.IsDisk(e)) { return false; }
    }
}
