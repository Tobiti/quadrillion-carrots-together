using System.Text;
using Qcmp;

/// <summary>Friends' worlds that a player goes on with (FriendWorlds.cs), with made-up saves in a folder of its own: which ones are offered,
/// what is said about them, and that the player's own save is copied before one takes its place.</summary>
internal static class WorldChecks
{
    private static readonly Random Rng = new(6);

    /// <summary>As the game's file has them: somewhere between everything else.</summary>
    private static byte[] World(Guid run, double at)
    {
        byte[] Rest() { var b = new byte[Rng.Next(500, 3000)]; Rng.NextBytes(b); return b; }
        return [.. Rest(), .. run.ToByteArray(), .. Rest(), .. BitConverter.GetBytes(at), .. Rest()];
    }

    /// <summary>As Players.cs writes it.</summary>
    private static byte[] Players(Guid run, string of, params double[] ats) => Encoding.UTF8.GetBytes($$"""
        { "run_id": "{{run:N}}",{{(of.Length > 0 ? $" \"world_of\": \"{of}\"," : "")}} "saves": [ {{string.Join(", ", ats.Select(at => FormattableString.Invariant($$"""{ "play_seconds": {{at:R}}, "players": {} }""")))}} ] }
        """);

    private static void Save(string folder, byte[]? world, Guid run, byte[]? players, DateTime saved)
    {
        var game = Path.Combine(folder, "Game");
        Directory.CreateDirectory(game);
        if (players != null) File.WriteAllBytes(Path.Combine(game, WorldCopies.PlayersFile(run.ToString("N"))), players);
        if (world == null) return;
        File.WriteAllBytes(Path.Combine(game, "World.bin"), world);
        File.SetLastWriteTime(Path.Combine(game, "World.bin"), saved);
    }

    public static void Run(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("qcmp-worldcheck-").FullName;
        var (write, patience) = (WorldCopies.Write, WorldCopies.PatienceMs);
        try { Folder(check, dir); }
        finally
        {
            (WorldCopies.Write, WorldCopies.PatienceMs) = (write, patience);
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void Folder(Action<bool, string> check, string dir)
    {
        string theirs = Path.Combine(dir, "friends-worlds"), joined = Path.Combine(dir, "client-save"), own = Path.Combine(dir, "own"), copies = Path.Combine(dir, "world-copies");
        var evening = new DateTime(2027, 1, 31, 20, 15, 0);
        List<FriendWorlds.Found> All() => FriendWorlds.All(theirs, joined, own);
        check(All().Count == 0, "no folders at all: no worlds to go on with");

        // Which ones are offered.
        Guid ann = Guid.NewGuid(), bob = Guid.NewGuid();
        string first = FriendWorlds.NewFolder(theirs, evening);
        Directory.CreateDirectory(first);
        string second = FriendWorlds.NewFolder(theirs, evening);
        check(Path.GetFileName(first) == "2027-01-31_20-15-00" && second != first && !Path.Exists(second), "a folder is named after the time, and never one that is there");
        Save(first, World(ann, 3600.25), ann, Players(ann, "Ann", 3600.25, 3000), evening);
        Save(second, World(ann, 7200.125), ann, Players(ann, "Ann", 7200.125), evening.AddHours(2));
        Save(joined, World(bob, 100.5), bob, Players(bob, "Böb \\\" 1", 100.5), evening.AddHours(1));
        Save(own, World(ann, 1800.75), ann, Players(ann, "", 1800.75), evening.AddDays(-1));
        var all = All();
        check(all.Select(w => (w.Folder, w.Run, w.Of, w.At)).SequenceEqual([(second, ann.ToString("N"), "Ann", 7200.125), (joined, bob.ToString("N"), "Böb \" 1", 100.5), (first, ann.ToString("N"), "Ann", 3600.25)]),
            "two states of one world and the last host's, the newest first");
        check(all.Select(w => w.Own?.At).SequenceEqual([1800.75, null, 1800.75]) && all[0].Own!.Saved == evening.AddDays(-1), "those of a world the player has a save of say so");

        void Not(string why, byte[]? world, byte[]? players)
        {
            var folder = Path.Combine(theirs, "x");
            Save(folder, world, bob, players, evening);
            check(All().Count == 3, $"not offered: {why}");
            Directory.Delete(folder, recursive: true);
        }
        Not("a host's who didn't allow it", World(bob, 5), Players(bob, "", 5));
        Not("one without what the others have", World(bob, 5), null);
        Not("one without the world", null, Players(bob, "Bob", 5));
        Not("another world than the file beside it says", World(ann, 5), Players(bob, "Bob", 5));
        Not("one from another moment", World(bob, 5), Players(bob, "Bob", 6, 7));
        Not("one whose file was cut off", World(bob, 5), Players(bob, "Bob", 5)[..40]);
        Not("one whose file is something else", World(bob, 5), "[1, 2]"u8.ToArray());
        Not("an empty one", [], Players(bob, "Bob", 5));
        Directory.CreateDirectory(Path.Combine(theirs, "the player's"));
        File.WriteAllText(Path.Combine(theirs, "notes.txt"), "x");
        Save(Path.Combine(theirs, "y"), World(bob, 5), bob, null, evening);
        File.WriteAllText(Path.Combine(theirs, "y", "Game", "qcmp-players-mine.json"), "{}");
        check(All().Count == 3, "whatever else is in there doesn't matter");

        // The game went down between the two files, or is at it right now.
        Save(Path.Combine(theirs, "z"), World(bob, 50), bob, Players(bob, "Bob", 60, 50, 40), evening.AddDays(1));
        check(All() is [{ At: 50 }, ..], "the newest save never got there: the one before, with its own play time");
        using (new FileStream(Path.Combine(theirs, "z", "Game", "World.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) check(All().Count == 3, "a file that nobody else may read just now: without that one");
        using (WorldCopies.Open(Path.Combine(theirs, "z", "Game", "World.bin")))
        {
            File.WriteAllBytes(Path.Combine(theirs, "new"), World(bob, 60));
            File.Replace(Path.Combine(theirs, "new"), Path.Combine(theirs, "z", "Game", "World.bin"), null); // as the game does
        }
        check(All().Exists(w => w.At == 60), "looking doesn't keep the game from replacing it");

        // The player's own save.
        var ownWorld = Path.Combine(own, "Game", "World.bin");
        check(FriendWorlds.Look(own, bob.ToString("N")) == null && FriendWorlds.Look(Path.Combine(dir, "none"), ann.ToString("N")) == null, "a save of another world isn't the player's own of this one, nor is none");
        check(FriendWorlds.Holds(ownWorld, ann, 1800.75) && !FriendWorlds.Holds(ownWorld, ann, 1800.5) && !FriendWorlds.Holds(ownWorld, bob, 1800.75) && !FriendWorlds.Holds(ownWorld + "x", ann, 1800.75), "whether a save got to where it should");

        // The circle: a copy first, then the world that friends went on with in its place.
        var (was, wasPlayers) = (File.ReadAllBytes(ownWorld), File.ReadAllBytes(Path.Combine(own, "Game", WorldCopies.PlayersFile(ann.ToString("N")))));
        bool Untouched() => File.ReadAllBytes(ownWorld).AsSpan().SequenceEqual(was);
        string[] Made() => Directory.Exists(copies) ? Directory.GetFileSystemEntries(copies) : [];
        bool Fails(Guid run)
        {
            try { WorldCopies.MakeOf(ownWorld, run, copies, evening); return false; }
            catch (IOException) { return true; }
        }
        WorldCopies.PatienceMs = 300;
        check(Fails(bob) && Made().Length == 0 && Untouched(), "another world is there by now: no copy, and it says so");
        var real = WorldCopies.Write;
        WorldCopies.Write = (path, data) => { real(path, data[..(data.Length / 2)]); throw new IOException("There is not enough space on the disk."); };
        check(Fails(ann) && Made().Length == 0 && Untouched(), "a full disk: no half copy, and it says so");
        WorldCopies.Write = real;
        check(WorldCopies.MakeOf(ownWorld, ann, copies, evening) == "made 2027-01-31_20-15-00", "the player's own save is copied");
        var copy = Path.Combine(copies, "2027-01-31_20-15-00");
        check(Directory.GetFiles(copy).Length == 2 && File.ReadAllBytes(Path.Combine(copy, "World.bin")).AsSpan().SequenceEqual(was)
              && File.ReadAllBytes(Path.Combine(copy, WorldCopies.PlayersFile(ann.ToString("N")))).AsSpan().SequenceEqual(wasPlayers), "  with what the others had in it");
        check(WorldCopies.MakeOf(ownWorld, ann, copies, evening.AddMinutes(1)) == "same as 2027-01-31_20-15-00" && Made().Length == 1, "  once");
        {
            var (many, now) = (Path.Combine(dir, "replaced"), evening);
            for (int i = 0; i < 15; i++) { File.AppendAllText(ownWorld, "x"); WorldCopies.MakeOf(ownWorld, ann, many, now = now.AddMinutes(1)); }
            check(Directory.GetDirectories(many).Length == 15, "  and all of these copies stay");
        }

        Save(own, null, ann, Players(ann, "", 7300, 1800.75), evening); // what the mod writes, a moment before the game writes the world
        check(FriendWorlds.Look(own, ann.ToString("N")) is { At: 1800.75, Of: "" }, "the game goes down before it writes the other world there: the old one, with what belongs to it");
        Save(own, World(ann, 7300), ann, null, evening.AddHours(3));
        check(FriendWorlds.Look(own, ann.ToString("N")) is { At: 7300, Of: "" }, "once it has: that one");
        var before = All();
        Save(own, World(ann, 7300), ann, null, evening.AddHours(4));
        check(FriendWorlds.All(theirs, joined, own, before).SequenceEqual(All()), "what was found the last time: the same as read anew");
        check(All().Where(w => w.Run == ann.ToString("N")).Select(w => w.At).SequenceEqual([7200.125, 3600.25]), "the friends' folders are as they were");
    }
}
