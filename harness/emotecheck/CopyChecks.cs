using System.Diagnostics;
using System.Globalization;
using System.Text;
using Qcmp;

/// <summary>The copies of the world (WorldCopies.cs): which ones stay, with made-up names and clocks, and the copying itself in a
/// folder of its own: saves that come meanwhile, files in use, a full disk, a crash, and things of the player's in between.</summary>
internal static class CopyChecks
{
    private const string Format = "yyyy-MM-dd_HH-mm-ss";
    private static string Name(DateTime t) => t.ToString(Format, CultureInfo.InvariantCulture);

    public static void Run(Action<bool, string> check)
    {
        Rules(check);
        var dir = Directory.CreateTempSubdirectory("qcmp-copycheck-").FullName;
        try { Folder(check, dir); }
        finally
        {
            (WorldCopies.Newest, WorldCopies.Write) = (null, RealWrite);
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------------------------------------------------------------- which ones stay

    private static void Rules(Action<bool, string> check)
    {
        var day = new DateTime(2027, 3, 10);
        List<string> Left(IEnumerable<DateTime> made, DateTime now)
        {
            var names = made.Select(Name).ToList();
            return names.Except(WorldCopies.Outdated(names, now)).ToList();
        }
        static IEnumerable<DateTime> Every(DateTime from, TimeSpan step, int n) => Enumerable.Range(0, n).Select(i => from + i * step);
        static bool Are(List<string> left, IEnumerable<DateTime> expected) => left.SequenceEqual(expected.Select(Name));

        var evening = Every(day.AddHours(18), TimeSpan.FromMinutes(10), 15).ToList();
        check(Are(Left(evening, evening[^1]), evening.Where((_, i) => i == 0 || i >= 5)), "15 copies in one evening: the last ten stay, and the first of the day");
        var daily = Every(day.AddHours(20), TimeSpan.FromDays(1), 30).ToList();
        check(Are(Left(daily, daily[^1]), daily.TakeLast(10)), "one a day for a month: the last ten");
        var three = Every(day, TimeSpan.FromHours(8), 30).ToList(); // at 0, 8 and 16 o'clock on ten days
        check(Are(Left(three, three[^1]), three.Where((t, i) => i >= 20 || t.Hour == 0 && t >= day.AddDays(2))), "three a day for ten days: the last ten, and the first of today and of the seven days before");
        check(Are(Left(three, three[^1].AddDays(30)), three.TakeLast(10)), "a month later: still the last ten");
        check(Are(Left([day], day.AddYears(5)), [day]), "the only one, five years old: it stays");

        // The clock goes wrong. What is from the "future" can't be judged, and what was just made is always the newest.
        check(Are(Left([.. three, new(2001, 1, 1)], new(2001, 1, 1)), [.. three, new(2001, 1, 1)]), "the clock falls back to 2001: nothing goes, least of all the one just made");
        check(Are(Left([new(2099, 1, 1), .. three], three[^1]), [new(2099, 1, 1), .. Left(three, three[^1]).Select(n => DateTime.ParseExact(n, Format, null))]), "one from 2099 takes nobody's place");

        string[] others = ["my world", "2027-03-10_18-00-00 before the boss", "2027-03-10_18-00-00 - Copy", "2027-03-10_18-00-00.part", "2027-13-10_18-00-00", "2027-3-10_18-00-00",
            "2027-03-10", "2027-03-10 18-00-00", " 2027-03-10_18-00-00", "2026-02-30_10-00-00", "0000-00-00_00-00-00", "", ".", ".."];
        check(WorldCopies.Outdated([.. others, .. daily.Select(Name)], daily[^1].AddYears(1)).SequenceEqual(daily.SkipLast(10).Reverse().Select(Name)), "names that aren't a copy's are never on the list");

        // A player's year: many evenings at random, after each copy the rules as the plan says them, counted another way.
        var rng = new Random(4);
        var (there, now, wrong) = (new List<DateTime>(), new DateTime(2027, 1, 1, 12, 0, 0), 0);
        for (int i = 0; i < 2000; i++)
        {
            now = now.AddSeconds(rng.Next(6) == 0 ? rng.Next(400_000) : 1 + rng.Next(4000));
            there.Add(now);
            var gone = WorldCopies.Outdated(there.OrderBy(_ => rng.Next()).Select(Name), now).ToHashSet();
            bool Needed(DateTime t) => there.Count(o => o > t) < 10 || now.Date - t.Date <= TimeSpan.FromDays(7) && !there.Any(o => o.Date == t.Date && o < t);
            if (there.Any(t => gone.Contains(Name(t)) == Needed(t))) wrong++;
            there.RemoveAll(t => gone.Contains(Name(t)));
            if (there.Count is > 18 or 0) wrong++;
        }
        check(wrong == 0, "2000 copies over two years: after each one exactly the last ten and the first of each day of the week are there, 18 at most");
    }

    // ---------------------------------------------------------------- the copying

    private static readonly Action<string, byte[]> RealWrite = WorldCopies.Write;
    private static readonly Guid Run1 = Guid.Parse("99151e15bc0f4a1aa52d4748a1960a5a"), Run2 = Guid.Parse("61383f1f0fbd45babd33a3fbeee9a9ce");

    /// <summary>What matters of a saved world: the run and the play time are in it as they are in memory.</summary>
    private static byte[] World(Guid run, double at, string what = "carrots") => [.. Encoding.ASCII.GetBytes("a world of " + what), .. run.ToByteArray(), 1, 2, 3, .. BitConverter.GetBytes(at), 11];

    private static byte[] Players(double at) => Encoding.UTF8.GetBytes($$"""{ "saves": [ { "play_seconds": {{at.ToString(CultureInfo.InvariantCulture)}} } ] }""");

    private static void Folder(Action<bool, string> check, string dir)
    {
        var save = Directory.CreateDirectory(Path.Combine(dir, "save")).FullName;
        string world = Path.Combine(save, "World.bin"), players = Path.Combine(save, $"qcmp-players-{Run1:N}.json");
        int no = 0;
        var copies = "";
        void Fresh() => copies = Path.Combine(dir, "copies " + ++no); // not there yet
        string[] There() => Directory.Exists(copies) ? [.. Directory.GetFileSystemEntries(copies).Select(p => Path.GetFileName(p)!).Order()] : [];
        // Read as the mod does: a copy that has its name is still written through to the disk for a moment.
        bool Holds(string name, byte[] w, byte[]? p) => WorldCopies.ReadAll(Path.Combine(copies, name, "World.bin")).SequenceEqual(w)
            && Directory.GetFileSystemEntries(Path.Combine(copies, name)).Length == (p == null ? 1 : 2)
            && (p == null || WorldCopies.ReadAll(Path.Combine(copies, name, Path.GetFileName(players))).SequenceEqual(p));
        void Saved(Guid run, double at, bool others)
        {
            File.WriteAllBytes(world, World(run, at));
            WorldCopies.Newest = new(run, at, others ? Players(at) : null);
        }
        string Make(DateTime at, int patienceMs = 2000) { WorldCopies.PatienceMs = patienceMs; return WorldCopies.Make(world, copies, at); }
        Exception? Fails(DateTime at, int patienceMs = 300) { try { Make(at, patienceMs); return null; } catch (Exception e) { return e; } }
        var t = new DateTime(2027, 1, 31, 20, 15, 0);

        // As it should be.
        Fresh();
        Saved(Run1, 100.25, others: false);
        check(Make(t) == "made 2027-01-31_20-15-00" && There() is ["2027-01-31_20-15-00"] && Holds(There()[0], World(Run1, 100.25), null), "a world nobody else was in: World.bin alone");
        check(Make(t.AddHours(1)) == "same as 2027-01-31_20-15-00" && There().Length == 1, "nothing saved since then: no second copy");
        File.WriteAllBytes(world, World(Run1, 100.25, "carots"));
        check(Make(t.AddHours(1)) == "same as 2027-01-31_20-15-00" && There().Length == 1, "nor if the game wrote the same save anew, as it does when it loads one");
        File.WriteAllBytes(world, World(Run1, 100.25));
        var wrong = Directory.CreateDirectory(Path.Combine(copies, "2099-01-01_00-00-00")).FullName;
        File.WriteAllText(Path.Combine(wrong, "World.bin"), "made while the clock was wrong");
        check(Make(t.AddHours(2)) == "same as 2027-01-31_20-15-00" && There().Length == 2, "nor with one from 2099 beside it");
        Directory.Delete(wrong, recursive: true);
        Saved(Run1, 200.5, others: true);
        check(Make(t) == "made 2027-01-31_20-15-01" && Holds(There()[1], World(Run1, 200.5), Players(200.5)), "saved since then, with what the others have: both files, and no name is used twice");
        WorldCopies.Newest = new(Run1, 200.5, Players(7));
        check(Make(t.AddHours(1)) == "made 2027-01-31_21-15-00" && Holds(There()[2], World(Run1, 200.5), Players(7)), "another friend's things with the same world: a copy too");
        check(File.ReadAllBytes(world).SequenceEqual(World(Run1, 200.5)) && Directory.GetFileSystemEntries(save).Length == 1, "the save is as it was, with nothing new beside it");
        WorldCopies.Newest = new(Run1, 200.5, null);
        File.WriteAllBytes(players, Players(5));
        check(Make(t.AddHours(2)) == "made 2027-01-31_22-15-00" && Holds(There()[3], World(Run1, 200.5), Players(5)), "the others' file couldn't be read as the world was loaded: it is copied as it is there");
        using (new FileStream(players, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            check(Fails(t.AddHours(3)) is IOException && There().Length == 4, "nor now: an error, rather than a world without what belongs to it");
        File.Delete(players);

        // A save comes while it copies: the game writes beside the file and swaps the two.
        Fresh();
        Saved(Run1, 300, others: true);
        void Replace(byte[] with)
        {
            File.WriteAllBytes(world + ".new", with);
            File.Replace(world + ".new", world, null);
        }
        WorldCopies.Newest = new(Run1, 360, Players(360));
        var writer = Task.Run(() => { Thread.Sleep(400); Replace(World(Run1, 360)); });
        check(Make(t) == "made " + Name(t) && Holds(Name(t), World(Run1, 360), Players(360)), "a save is being written: it is waited for, and both files are of that one");
        writer.Wait();
        WorldCopies.Newest = new(Run1, 420, Players(420));
        check(Make(t.AddHours(1), 400) == "made " + Name(t.AddHours(1)) && Holds(There()[1], World(Run1, 360), Players(420)), "it never comes: the world as it is there, as the game would load it");
        bool written = true;
        using (WorldCopies.Open(world))
            try { Replace(World(Run1, 420)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { written = false; }
        check(written && File.ReadAllBytes(world).SequenceEqual(World(Run1, 420)), "the game can write its save while that is being read");
        int whole = 0;
        var stop = false;
        var saving = Task.Run(() =>
        {
            for (double at = 1000; !Volatile.Read(ref stop); at++, Thread.Sleep((int)at % 7 * 10))
            {
                WorldCopies.Newest = new(Run1, at, Players(at));
                Replace(World(Run1, at, new string('x', 200_000)));
            }
        });
        for (int i = 2; i < 40; i++)
        {
            var name = Make(t.AddHours(i), 20_000).Split(' ')[^1]; // the last one if there was no save in between
            var (w, p) = (File.ReadAllBytes(Path.Combine(copies, name, "World.bin")), File.ReadAllBytes(Path.Combine(copies, name, Path.GetFileName(players))));
            double at = BitConverter.ToDouble(w, w.Length - 9);
            if (w.SequenceEqual(World(Run1, at, at == 420 ? "carrots" : new string('x', 200_000))) && Players(at).SequenceEqual(p)) whole++; // 420: before the first of these saves
        }
        Volatile.Write(ref stop, true);
        saving.Wait();
        check(whole == 38, $"saved again and again meanwhile: {whole} of 38 copies are whole, with the others' things of that very save");

        // It isn't this world's file (yet), or there is none.
        Fresh();
        Saved(Run2, 5, others: false);
        WorldCopies.Newest = new(Run1, 5, null);
        check(Fails(t) is WorldCopies.NotSaved && There().Length == 0, "a new game that isn't saved yet: the old world in the file isn't taken for it");
        WorldCopies.Newest = null;
        check(Fails(t, 60_000) is WorldCopies.NotSaved, "not even begun: given up at once");
        File.Delete(world);
        WorldCopies.Newest = new(Run1, 5, null);
        check(Fails(t) is WorldCopies.NotSaved && There().Length == 0, "no file at all: the same");
        Saved(Run1, -1, others: false);
        check(Make(t) == "made " + Name(t), "a save from before the game counted the time: copied as well");

        // A file in use.
        Fresh();
        Saved(Run1, 50, others: false);
        var inUse = new FileStream(world, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var letGo = Task.Run(() => { Thread.Sleep(400); inUse.Dispose(); });
        check(Make(t) == "made " + Name(t), "the save is in use for a moment: waited for");
        letGo.Wait();
        Saved(Run1, 51, others: false);
        using (new FileStream(world, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            check(Fails(t.AddHours(1)) is IOException && There() is [var only] && only == Name(t), "in use for good: an error, and nothing new in the folder");

        // A full disk, in the middle of the second file. Then a crash at the same place: nobody tidies up.
        for (int i = 1; i < 12; i++) { Saved(Run1, 60 + i, others: true); Make(t.AddDays(20).AddMinutes(i)); }
        var before = There();
        Saved(Run1, 99, others: true);
        void Half(string path, byte[] data)
        {
            bool second = path.EndsWith(".json");
            RealWrite(path, second ? data[..(data.Length / 2)] : data);
            if (second) throw new IOException("There is not enough space on the disk.");
        }
        WorldCopies.Write = Half;
        check(Fails(t.AddDays(21)) is IOException && There().SequenceEqual(before) && before.Length == 11, "a full disk: an error, no half copy, and not one of the old ones is gone for it");
        var part = Path.Combine(copies, Name(t.AddDays(21)) + ".part");
        Directory.CreateDirectory(part);
        try { RealWrite(Path.Combine(part, "World.bin"), World(Run1, 99)); Half(Path.Combine(part, Path.GetFileName(players)), Players(99)); } catch (IOException) { }
        WorldCopies.Write = RealWrite;
        check(There()[^1].EndsWith(".part") && Make(t.AddDays(21)) == "made " + Name(t.AddDays(21).AddSeconds(1)) && !There().Any(n => n.EndsWith(".part")), "what a crash left isn't taken for a copy, and goes with the next one");
        File.WriteAllText(copies + " file", "");
        var real = copies;
        copies += " file";
        bool blocked = Fails(t) is IOException;
        copies = real;
        check(blocked, "the folder can't be made: an error");

        // What isn't the mod's. Eleven newer ones push all of these out of the last ten.
        Fresh();
        string Put(string name, params string[] files)
        {
            Directory.CreateDirectory(Path.Combine(copies, name));
            foreach (var f in files) File.WriteAllText(Path.Combine(copies, name, f), name + f);
            return name;
        }
        var old = t.AddDays(-100);
        var mine = new List<string>
        {
            Put("before the boss", "World.bin"), Put(Name(old) + " before the boss", "World.bin"), Put(Name(old), "World.bin", "notes.txt"),
            Put(Name(old.AddDays(1)), "World.bin", "World.bin.bak"), Put(Name(old.AddDays(2)), "qcmp-players-x.json", "World.bin"), Put(Name(old.AddDays(3))),
            Put(Name(old.AddDays(4)), Path.GetFileName(players)), Put(Name(old.AddDays(5)) + ".part", "World.bin", "mine.txt"), Put(Name(old.AddDays(6)), "World.bin"),
            Put(Name(old.AddDays(7)), "World.bin"), Put("QCMP", "World.bin"),
        };
        Put(Path.Combine(Name(old.AddDays(6)), "deeper"), "World.bin");
        File.SetAttributes(Path.Combine(copies, Name(old.AddDays(7)), "World.bin"), FileAttributes.ReadOnly);
        var elsewhere = Directory.CreateDirectory(Path.Combine(dir, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(elsewhere, "World.bin"), "elsewhere");
        mine.Add(Name(old.AddDays(8)));
        using (var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(copies, mine[^1])}\" \"{elsewhere}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) link.WaitForExit();
        File.WriteAllText(Path.Combine(copies, Name(old.AddDays(9))), "a file with a copy's name");
        mine.Add(Name(old.AddDays(9)));
        string All() => string.Join("\n", Directory.EnumerateFiles(copies, "*", SearchOption.AllDirectories).Where(f => mine.Contains(Path.GetRelativePath(copies, f).Split('\\')[0]))
            .Order().Select(f => f + " " + File.ReadAllText(f)));
        var (asItWas, theMods) = (All(), new[] { Put(Name(old.AddHours(1)), "World.bin"), Put(Name(old.AddHours(2)), "World.bin", Path.GetFileName(players)), Put(Name(old.AddHours(3)) + ".part", "World.bin") });
        for (int i = 1; i < 12; i++) { Saved(Run1, 1000 + i, others: i % 2 == 0); Make(t.AddMinutes(i)); }
        check(mine.All(There().Contains) && All() == asItWas && File.ReadAllText(Path.Combine(elsewhere, "World.bin")) == "elsewhere", $"{mine.Count} things of the player's among the copies, many with a copy's name: none is touched");
        check(!theMods.Any(There().Contains) && There().Length == mine.Count + 11, "the mod's own old ones between them are gone");
        File.SetAttributes(Path.Combine(copies, Name(old.AddDays(7)), "World.bin"), FileAttributes.Normal);
        Directory.Delete(Path.Combine(copies, Name(old.AddDays(8)))); // the link, not what it leads to

        // An old copy that is open somewhere can't go now: the new one is there all the same, and the old one goes another time.
        Fresh();
        for (int i = 0; i < 11; i++) { Saved(Run1, 2000 + i, others: false); Make(t.AddDays(-20).AddMinutes(i)); }
        var oldest = Name(t.AddDays(-20).AddMinutes(1));
        Saved(Run1, 3000, others: false);
        using (File.Open(Path.Combine(copies, oldest, "World.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
            check(Make(t) == "made " + Name(t) && There().Contains(Name(t)) && There().Any(n => n.StartsWith(oldest)), "an old copy is open in another program: it waits, the new one doesn't");
        Saved(Run1, 3001, others: false);
        Make(t.AddHours(1));
        check(!There().Any(n => n.StartsWith(oldest)) && There().Length == 10, "and it goes with the next one: the last ten are left");

        // As the game calls it, once per frame.
        Fresh();
        WorldCopies.PatienceMs = 300;
        Exception? Frames(Func<bool>? until = null)
        {
            for (int i = 0; i < 200 && until?.Invoke() != true; i++, Thread.Sleep(5))
                if (WorldCopies.Tick(world, copies) is { } e) return e;
            return null;
        }
        bool Made(int copies) => There() is var there && there.Length == copies && !there.Any(n => n.EndsWith(".part"));
        Frames();
        check(There().Length == 0, "nobody hosts: no copy");
        WorldCopies.Want();
        check(Frames(() => Made(1)) == null && Made(1), "hosting starts: one copy");
        Saved(Run1, 3002, others: false);
        check(Frames() == null && There().Length == 1, "and none for every save after that");
        WorldCopies.Newest = null;
        WorldCopies.Want();
        check(Frames() == null && There().Length == 1, "a new game: none yet");
        WorldCopies.Newest = new(Run2, 1, null);
        check(Frames() == null && There().Length == 1 && WorldCopies.Last == "not saved yet", "nor when its first save doesn't come: that is no error");
        Saved(Run2, 2, others: false);
        check(Frames(() => Made(2)) == null && There() is [_, var second] && Holds(second, World(Run2, 2), null), "but once it is saved");
        Saved(Run1, 2, others: false);
        WorldCopies.PatienceMs = 2000;
        WorldCopies.Want();
        var (said, slowest) = ((Exception?)null, TimeSpan.Zero);
        using (new FileStream(world, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            for (int i = 0; i < 2000 && said == null; i++, Thread.Sleep(5))
            {
                long began = Stopwatch.GetTimestamp();
                said = WorldCopies.Tick(world, copies);
                if (Stopwatch.GetElapsedTime(began) is var took && took > slowest) slowest = took;
            }
        check(said is IOException && slowest.TotalMilliseconds < 1000, "the save can't be read for two seconds: it is said, and no frame waits for it");
        check(Frames() == null && There().Length == 2, "said once");
    }
}
