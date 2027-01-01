using System.Globalization;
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
    public static string NewFolder(string friendsWorlds, DateTime now)
    {
        string folder;
        while (Path.Exists(folder = Path.Combine(friendsWorlds, now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)))) now = now.AddSeconds(1);
        return folder;
    }

    /// <summary>What can be gone on with from the main menu, the newest first: those in friends-worlds, and the world of the last host
    /// (client-save), if that one allowed it.</summary>
    public static List<Found> All(string friendsWorlds, string clientSave, string own)
    {
        var all = new List<Found>();
        string[] folders = Directory.Exists(friendsWorlds) ? Directory.GetDirectories(friendsWorlds) : [];
        foreach (var folder in folders.Append(clientSave))
            foreach (var run in Runs(folder))
                // Without a play time the two files are of different moments, or of different worlds.
                if (Look(folder, run) is { Of.Length: > 0, At: >= 0 } world) all.Add(world with { Own = Look(own, run) });
        return all.OrderByDescending(w => w.Saved).ToList();
    }

    private static List<string> Runs(string folder)
    {
        try
        {
            return Directory.GetFiles(Path.Combine(folder, "Game"), WorldCopies.PlayersFile("*")).Select(Path.GetFileName)
                .Select(name => name!.Split('-')[^1][..^5]).Where(run => Guid.TryParseExact(run, "N", out _)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The save of this world in a save folder. Null if there is none, if it's of another world, or can't be read.</summary>
    public static Found? Look(string folder, string run)
    {
        try
        {
            var file = Path.Combine(folder, "Game", "World.bin");
            var saved = File.GetLastWriteTime(file);
            var world = WorldCopies.ReadAll(file);
            // As in WorldCopies.Read: the run, and the play time, are in the file as they are in memory.
            if (!Has(world, Guid.ParseExact(run, "N").ToByteArray())) return null;
            var players = Path.Combine(folder, "Game", WorldCopies.PlayersFile(run));
            if (!File.Exists(players)) return new(folder, run, "", -1, saved);
            using var doc = JsonDocument.Parse(WorldCopies.ReadAll(players));
            double at = -1;
            if (doc.RootElement.TryGetProperty("saves", out var saves))
                foreach (var s in saves.EnumerateArray()) // the newest first: the one before counts if the world of the newest was never written
                    if (s.GetProperty("play_seconds").GetDouble() is var played && Has(world, BitConverter.GetBytes(played))) { at = played; break; }
            return new(folder, run, doc.RootElement.TryGetProperty("world_of", out var of) ? of.GetString() ?? "" : "", at, saved);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>This very save is on the disk.</summary>
    public static bool Holds(string worldFile, Guid run, double at)
    {
        try { return WorldCopies.ReadAll(worldFile) is var world && Has(world, run.ToByteArray()) && Has(world, BitConverter.GetBytes(at)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Has(byte[] world, byte[] what) => world.AsSpan().IndexOf(what) >= 0;
}
