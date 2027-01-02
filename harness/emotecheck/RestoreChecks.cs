using System.Globalization;
using System.Text;
using System.Text.Json;
using Qcmp;

/// <summary>A copy of the world taken back (Restore.cs), in a folder of its own. In each of several situations every single thing that is
/// done to the disk fails once, or the disk is full from then on, or the game is gone from then on. Each time the save has to be whole: the world
/// from before or the copy, with what the others have in that one. Then it is tried again, and has to work. The same after a power cut, when
/// the copies and the save are on two drives and one of them is further on than the other.</summary>
internal static class RestoreChecks
{
    private static readonly Guid Run1 = Guid.Parse("99151e15bc0f4a1aa52d4748a1960a5a"), Run2 = Guid.Parse("61383f1f0fbd45babd33a3fbeee9a9ce"), Run3 = Guid.Parse("0b1d7c3e5a2f4c6d8e9fa0b1c2d3e4f5");
    private static readonly Action<string, byte[]> RealWrite = WorldCopies.Write;
    private static readonly Action<string, string> RealMove = Restore.Move;
    private static readonly Action<string> RealDelete = Restore.Delete;
    private static readonly Action<string, string> RealRename = WorldCopies.Rename;
    private static readonly DateTime Now = new(2027, 2, 1, 20, 0, 0);
    private const int Newest = 2; // how this game saves worlds

    public static void Run(Action<bool, string> check)
    {
        var dir = Directory.CreateTempSubdirectory("qcmp-restorecheck-").FullName;
        int patience = WorldCopies.PatienceMs;
        try
        {
            List(check, dir);
            Good(check, dir);
            Fails(check, dir);
            PowerCut(check, dir);
            Unfinished(check, dir);
            InUse(check, dir);
            Meanwhile(check, dir);
            Waiting(check, dir);
            Real(check, dir);
        }
        finally
        {
            WorldCopies.PatienceMs = patience;
            Disk();
            foreach (var f in new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories)) f.Attributes = FileAttributes.Normal;
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------------------------------------------------------------- worlds and what the others have in them

    /// <summary>A world as the game's file has it, with what matters here: how it was saved, the run, the play time, and something that is long.</summary>
    private static byte[] World(Guid run, double at, int version = Newest, int size = 3000)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms, Encoding.UTF8);
        void Class(byte record, int id, string name, params (string Name, byte Kind, byte Plain, string Of)[] members)
        {
            w.Write(record); w.Write(id); w.Write(name); w.Write(members.Length);
            foreach (var m in members) w.Write(m.Name);
            foreach (var m in members) w.Write(m.Kind);
            foreach (var m in members) if (m.Kind is 0 or 7) w.Write(m.Plain); else if (m.Kind is 3 or 4) { w.Write(m.Of); if (m.Kind == 4) w.Write(100); }
            if (record == 5) w.Write(100);
        }
        void Ref(int id) { w.Write((byte)9); w.Write(id); }
        w.Write((byte)0); w.Write(1); w.Write(-1); w.Write(1); w.Write(0);
        w.Write((byte)12); w.Write(100); w.Write("Assembly-CSharp, Version=0.0.0.0");
        Class(5, 1, "TryMyGames.Platform.GenericFile`1+Serialized[[QuadrillionCarrots.WorldSave, Assembly-CSharp, Version=0.0.0.0]]", ("Version", 0, 8, ""), ("Value", 4, 0, "QuadrillionCarrots.WorldSave"));
        w.Write(version); Ref(2);
        Class(5, 2, "QuadrillionCarrots.WorldSave", ("RunId", 3, 0, "System.Guid"), ("Money", 0, 6, ""), ("Statistics", 4, 0, "QuadrillionCarrots.StatisticsSave"), ("Ground", 7, 2, ""));
        Class(4, -3, "System.Guid", [("_a", 0, 8, ""), ("_b", 0, 7, ""), ("_c", 0, 7, ""), .. "defghijk".Select(c => ("_" + c, (byte)0, (byte)2, ""))]);
        w.Write(run.ToByteArray()); w.Write(at * 3); Ref(4); Ref(5);
        Class(5, 4, "QuadrillionCarrots.StatisticsSave", ("Jumps", 0, 8, ""), ("TotalPlaySeconds", 0, 6, ""));
        w.Write(7); w.Write(at);
        var ground = new byte[size];
        new Random((int)at).NextBytes(ground);
        w.Write((byte)15); w.Write(5); w.Write(size); w.Write((byte)2); w.Write(ground);
        w.Write((byte)11);
        return ms.ToArray();
    }

    /// <summary>As Players.cs writes it. Ann has as many carrots as it says.</summary>
    private static byte[] Players(Guid run, params (double At, int Carrots)[] saves) => Encoding.UTF8.GetBytes($$"""
        { "run_id": "{{run:N}}", "saves": [ {{string.Join(", ", saves.Select(s => FormattableString.Invariant($$"""{ "play_seconds": {{s.At:R}}, "players": { "ann": { "carrots": {{s.Carrots}} } } }""")))}} ] }
        """);

    private static string PlayersName(Guid run) => WorldCopies.PlayersFile(run.ToString("N"));
    private static Dictionary<string, byte[]> Files(params (string Name, byte[] Data)[] files) => files.ToDictionary(f => f.Name, f => f.Data);
    private static (string, byte[]) Bin(byte[] world) => ("World.bin", world);
    private static (string, byte[]) Beside(Guid run, params (double At, int Carrots)[] saves) => (PlayersName(run), Players(run, saves));

    private static Dictionary<string, byte[]> In(string folder) => Directory.GetFiles(folder).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
    private static bool Same(Dictionary<string, byte[]> a, Dictionary<string, byte[]> b) => a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out var d) && d.SequenceEqual(f.Value));
    private static string Put(string folder, Dictionary<string, byte[]> files)
    {
        Directory.CreateDirectory(folder);
        foreach (var (name, data) in files) File.WriteAllBytes(Path.Combine(folder, name), data);
        return folder;
    }

    /// <summary>What a player gets who starts the game now and presses Continue: this world, and what the others have in it as LoadPlayers
    /// in Players.cs finds it.</summary>
    private static string Loads(string folder)
    {
        var files = In(folder);
        if (!files.TryGetValue("World.bin", out var world)) return "nothing";
        var what = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(world))[..8];
        if (WorldCheck.Look(world) is not { } about) return "broken " + what;
        if (!files.TryGetValue(PlayersName(about.Run), out var players)) return $"{what}, alone";
        using var doc = JsonDocument.Parse(OldFiles.Players(players, about.Seconds));
        var saves = doc.RootElement.GetProperty("saves").EnumerateArray().ToList();
        var use = saves.FindIndex(s => s.GetProperty("play_seconds").GetDouble() == about.Seconds) is >= 0 and var i ? saves[i] : saves[0];
        var has = string.Join(" ", use.GetProperty("players").EnumerateObject().Select(p => $"{p.Name} {p.Value.GetProperty("carrots").GetInt32()}"));
        return has.Length == 0 ? $"{what}, alone" : $"{what}, {has}";
    }

    // ---------------------------------------------------------------- the situations

    private static readonly (string What, Dictionary<string, byte[]> There, Dictionary<string, byte[]> Copy)[] Cases =
    [
        ("an older state of the same world", Files(Bin(World(Run1, 7200.5)), Beside(Run1, (7200.5, 9), (7100.25, 8))), Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4), (3500, 3)))),
        ("one from before anybody joined", Files(Bin(World(Run1, 7200.5)), Beside(Run1, (7200.5, 9))), Files(Bin(World(Run1, 3600.25)))),
        ("a later one, when nobody has joined yet", Files(Bin(World(Run1, 3600.25))), Files(Bin(World(Run1, 7200.5)), Beside(Run1, (7200.5, 9)))),
        ("one that nobody ever joined", Files(Bin(World(Run1, 7200.5))), Files(Bin(World(Run1, 3600.25)))),
        ("another world, with leftovers of it and of a third", Files(Bin(World(Run2, 50)), Beside(Run2, (50, 1)), Beside(Run1, (9000, 7)), Beside(Run3, (5, 5))), Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4)))),
        ("one that was replaced, with what lay beside it", Files(Bin(World(Run2, 50)), Beside(Run2, (50, 1))), Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4)), Beside(Run2, (40, 6)), Beside(Run3, (5, 5)))),
        ("no world at all", [], Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4)))),
        ("a world that is broken", Files(Bin(World(Run1, 7200.5)[..1000]), Beside(Run1, (7200.5, 9))), Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4)))),
        ("others' files that don't say their save", Files(Bin(World(Run1, 7200.5)), (PlayersName(Run1), """{ "run_id": "x", "players": { "ann": { "carrots": 9 } } }"""u8.ToArray())), Files(Bin(World(Run1, 3600.25)), (PlayersName(Run1), """{ "run_id": "x", "players": { "ann": { "carrots": 4 } } }"""u8.ToArray()))),
        ("others' files of another moment", Files(Bin(World(Run1, 7200.5)), Beside(Run1, (7000, 9), (6900, 8))), Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3500, 4), (3400, 3)))),
        ("the world as it is", Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4))), Files(Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4)))),
    ];

    /// <summary>A save folder, and a copy among others. The game puts other files beside the world: they are nobody's business here.</summary>
    private sealed class Place
    {
        private static int _no;
        private readonly string _dir;
        public readonly string Game, Copies, Copy;
        public readonly Dictionary<string, byte[]> Was, Wanted;
        public readonly string Before, After;
        public string World => Path.Combine(Game, "World.bin");
        public string Replaced => Path.Combine(Copies, "replaced");

        /// <summary>As the drives are after a power cut.</summary>
        public Place(Place of, Dictionary<string, byte[]> game, Dictionary<string, byte[]> copies)
        {
            _dir = Path.Combine(Path.GetDirectoryName(of._dir)!, "place " + ++_no);
            (Game, Copies) = (Path.Combine(_dir, "Game"), Path.Combine(_dir, "world-copies"));
            Copy = Path.Combine(Copies, Path.GetFileName(of.Copy));
            Put(Game, game);
            foreach (var (name, data) in copies)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Copies, name))!);
                File.WriteAllBytes(Path.Combine(Copies, name), data);
            }
            (Was, Wanted, Before, After) = (of.Was, of.Wanted, of.Before, of.After);
        }

        public Place(string dir, Dictionary<string, byte[]> there, Dictionary<string, byte[]> copy)
        {
            _dir = Path.Combine(dir, "place " + ++_no);
            (Game, Copies) = (Path.Combine(_dir, "Game"), Path.Combine(_dir, "world-copies"));
            Put(Game, there);
            File.WriteAllText(Path.Combine(Game, "Global.ns.json"), "settings");
            Copy = Put(Path.Combine(Copies, "2027-01-31_20-15-00"), copy);
            (Was, Wanted) = (there, copy);
            (Before, After) = (Loads(Game), Loads(Copy));
        }

        public Restore.Way Swap() => Restore.Swap(World, Copy, Replaced, Newest, Now);
        /// <summary>Just these files, but for the game's own.</summary>
        public bool Is(Dictionary<string, byte[]> files) => In(Game) is var has && has.Remove("Global.ns.json") && Same(has, files);
        public bool CopyIsWhole => Same(In(Copy), Wanted);
        public List<string> Kept => Directory.Exists(Replaced) ? [.. Directory.GetDirectories(Replaced).Where(d => !d.EndsWith(".part"))] : [];
        /// <summary>What was there is in one of them, whole.</summary>
        public bool WasKept => Was.Count == 0 || Kept.Any(k => Same(In(k), Was));
        /// <summary>The world from before, with all that the others had: it is the save, or can be had again. One that is broken isn't on the
        /// list, but there, if only as an unfinished one. The players' file of the copy's run may have what goes with either world.</summary>
        public bool WasIsThere => Was.Count == 0 || Has(Game) || (WorldCheck.Look(Was["World.bin"]) == null && Directory.Exists(Replaced) ? Directory.GetDirectories(Replaced) : Restore.All(Copies, Newest, []).Select(c => c.Folder)).Any(Has);
        private bool Has(string folder) => In(folder) is var has && Loads(folder) == Before && Was.All(f => has.TryGetValue(f.Key, out var d) && (d.SequenceEqual(f.Value) || f.Key == PlayersName(WorldCheck.Look(Wanted["World.bin"])!.Value.Run)));
        public void Gone() => Directory.Delete(_dir, recursive: true);
    }

    private static void Good(Action<bool, string> check, string dir)
    {
        WorldCopies.PatienceMs = 300;
        foreach (var (what, there, copy) in Cases)
        {
            var p = new Place(dir, there, copy);
            var way = p.Swap();
            bool swapped = Loads(p.Game) == p.After && p.WasKept && p.Kept.Count == (there.Count > 0 ? 1 : 0) && (there.Count == 0 ? way.Kept == "" : p.Kept.Contains(way.Kept));
            check(swapped && p.CopyIsWhole, $"{what}: taken back, and what was there is in 'replaced'");
            check(File.GetLastWriteTime(p.World) > DateTime.Now.AddMinutes(-5), "  it is a new file for Steam, not one from back then");
            way.Undo();
            check(Loads(p.Game) == p.Before && p.Is(there), "  the game can't read it: everything is as it was");
            way = p.Swap();
            check(p.Kept.Count == (there.Count > 0 ? 1 : 0), "  again: what was there has its copy already");
            way.Finish();
            check(Loads(p.Game) == p.After && p.Is(copy) && p.CopyIsWhole, "  the game has read it: the files are those of the copy, and no others");
            if (there.ContainsKey("World.bin") && WorldCheck.Look(there["World.bin"]) != null)
            {
                Restore.Swap(p.World, way.Kept, p.Replaced, Newest, Now.AddHours(1)).Finish();
                check(Loads(p.Game) == p.Before && p.Is(there) && p.Kept.Any(k => Same(In(k), copy)) && p.WasKept, "  and back again: what was replaced can be taken back the same way");
            }
        }
    }

    // ---------------------------------------------------------------- what can go wrong

    private sealed class Broken() : IOException("the disk fails (test)");

    private enum Fail { Once, FullDisk, GameGone, GameGoneInTheMiddle }

    private static int _done;
    private static readonly HashSet<int> Writes = []; // which steps write a file

    /// <summary>The disk as it is, or one on which from the given step on something goes wrong.</summary>
    private static void Disk(Fail how = Fail.Once, int step = int.MaxValue, bool flush = true)
    {
        _done = 0;
        bool Fails(bool write)
        {
            int now = ++_done;
            if (write && step == int.MaxValue) Writes.Add(now);
            return now == step || now > step && (how >= Fail.GameGone || how == Fail.FullDisk && write);
        }
        WorldCopies.Write = flush ? RealWrite : (path, data) =>
        {
            bool fails = Fails(write: true);
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                if (!fails) f.Write(data);
                else if (_done == step && how is Fail.GameGoneInTheMiddle or Fail.FullDisk) f.Write(data.AsSpan(0, data.Length / 2));
            if (fails) throw new Broken();
        };
        WorldCopies.Rename = RealRename;
        Restore.Move = flush ? RealMove : (from, to) => { if (Fails(write: false)) throw new Broken(); RealMove(from, to); };
        Restore.Delete = flush ? RealDelete : path => { if (Fails(write: false)) throw new Broken(); RealDelete(path); };
    }

    private static void Fails(Action<bool, string> check, string dir)
    {
        WorldCopies.PatienceMs = 0; // nothing is tried a second time
        foreach (var (what, there, copy) in Cases)
            foreach (bool gameReadsIt in new[] { true, false })
            {
                void Rest(Restore.Way way) { if (gameReadsIt) way.Finish(); else way.Undo(); }
                var p = new Place(dir, there, copy);
                Writes.Clear();
                Disk(flush: false);
                var good = p.Swap();
                int first = gameReadsIt ? 1 : _done + 1; // up to there it is the same
                Rest(good);
                int steps = _done;
                p.Gone();
                var wrong = new List<string>();
                var (before, after, notBack) = (0, 0, 0);
                foreach (var how in Enum.GetValues<Fail>())
                    for (int step = first; step <= steps; step++)
                    {
                        if (how is Fail.FullDisk or Fail.GameGoneInTheMiddle && !Writes.Contains(step)) continue; // as the others
                        p = new Place(dir, there, copy);
                        void Wrong(string why) => wrong.Add($"{how} at step {step} of {steps}: {why}; loads '{Loads(p.Game)}', before '{p.Before}', the copy '{p.After}'; {string.Join(" ", In(p.Game).Keys)}");
                        Disk(how, step, flush: false);
                        Exception? said = null;
                        bool swapped = false;
                        try { var way = p.Swap(); swapped = true; Rest(way); }
                        catch (Exception e) { said = e; }
                        Disk();
                        var loads = Loads(p.Game);
                        if (loads == p.Before) before++; else if (loads == p.After) after++; else Wrong("neither the one nor the other");
                        if (said is not (null or Broken or Restore.NotBack)) Wrong($"{said.GetType().Name} {said.Message}");
                        if (loads != p.Before && !p.WasKept) Wrong("what was there is lost");
                        if (!p.CopyIsWhole) Wrong("the copy isn't what it was");
                        if (Directory.GetFiles(p.Game, "*.qcmp-*").Length > 0 && how == Fail.Once && !(step == steps || swapped)) Wrong("something is left over");
                        if (said is Restore.NotBack gone)
                        {
                            notBack++;
                            if (how == Fail.Once) Wrong("one failure, and there is no way back");
                            if (there.Count > 0 && !Same(In(gone.Kept), there)) Wrong("what was there isn't where it says");
                        }
                        else if (said != null && !swapped && loads != p.Before) Wrong("it says that nothing happened");
                        if (how == Fail.Once && !swapped && !p.Is(there) && said != null) Wrong("not everything is as it was");
                        if (how == Fail.Once && swapped && loads != (gameReadsIt || said != null ? p.After : p.Before)) Wrong("not what it should be after that");
                        // The next time the disk is all right.
                        try
                        {
                            p.Swap().Finish();
                            if (Loads(p.Game) != p.After || !p.Is(copy) || !p.WasKept) Wrong("tried again, it doesn't work");
                        }
                        catch (Exception e) { Wrong("tried again: " + e.Message); }
                        p.Gone();
                    }
                foreach (var w in wrong.Take(5)) Console.WriteLine("     " + w);
                check(wrong.Count == 0 && (before > 0 || !gameReadsIt) && (after > 0 || Same(there, copy)), $"{what}, {(gameReadsIt ? "" : "which the game can't read, ")}each step from {first} to {steps} goes wrong in every way: " +
                    $"{before} times the world from before, {after} times the copy, always whole{(notBack > 0 ? $"; {notBack} times it says that there was no way back" : "")}");
            }
        Disk();
    }

    private static void InUse(Action<bool, string> check, string dir)
    {
        var (_, there, copy) = Cases[0];
        string Says(Func<Restore.Way> act) { try { act(); return ""; } catch (Exception e) { return e.GetType().Name; } }
        void Refused(string what, Action<Place> first, Func<Place, IDisposable?>? hold = null, string? because = null, bool kept = false)
        {
            var p = new Place(dir, there, copy);
            first(p);
            string said;
            using (hold?.Invoke(p)) said = Says(p.Swap);
            check(said.Length > 0 && (because == null || said == because) && p.Is(there) && Loads(p.Game) == p.Before && p.Kept.Count == (kept ? 1 : 0), $"{what}: refused, and everything is as it was ({said})");
        }
        static FileStream Held(string file, FileShare others) => new(file, FileMode.Open, FileAccess.Read, others);

        WorldCopies.PatienceMs = 250;
        Refused("World.bin can't even be read", _ => { }, p => Held(p.World, FileShare.None));
        Refused("another program has World.bin open", _ => { }, p => Held(p.World, FileShare.ReadWrite), kept: true);
        Refused("another program has the players' file open", _ => { }, p => Held(Path.Combine(p.Game, PlayersName(Run1)), FileShare.ReadWrite), kept: true);
        Refused("World.bin is read-only", p => File.SetAttributes(p.World, FileAttributes.ReadOnly), kept: true);
        Refused("somebody reads the copy and lets nobody else", _ => { }, p => Held(Path.Combine(p.Copy, "World.bin"), FileShare.None));
        Refused("the folder for what was there can't be made", p => File.WriteAllText(p.Replaced, "a file"));
        Refused("the copy is gone", p => Directory.Delete(p.Copy, recursive: true), because: nameof(FileNotFoundException));
        Refused("all copies are gone", p => Directory.Delete(p.Copies, recursive: true), because: nameof(FileNotFoundException));
        Refused("the copy has no World.bin", p => File.Delete(Path.Combine(p.Copy, "World.bin")), because: nameof(FileNotFoundException));
        void Instead(string what, byte[] world) => Refused(what, p => File.WriteAllBytes(Path.Combine(p.Copy, "World.bin"), world), because: nameof(InvalidDataException));
        Instead("the copy is cut short", copy["World.bin"][..^1]);
        Instead("the copy is empty", []);
        Instead("the copy is something else", "not a world"u8.ToArray());
        Instead("a newer game made the copy", World(Run1, 3600.25, Newest + 1));
        Instead("the copy is of no run", World(default, 3600.25));
        Refused("what the others had in it can't be read", p => File.WriteAllBytes(Path.Combine(p.Copy, PlayersName(Run1)), Players(Run1, (1, 1))[..40]), because: nameof(InvalidDataException));

        WorldCopies.PatienceMs = 20_000;
        var q = new Place(dir, there, copy);
        var open = Held(q.World, FileShare.ReadWrite);
        var later = Task.Run(() => { Thread.Sleep(500); open.Dispose(); });
        q.Swap().Finish();
        later.Wait();
        check(q.Is(copy), "World.bin is in use for a moment: waited for");

        WorldCopies.PatienceMs = 300;
        q = new Place(dir, there, copy);
        var way = q.Swap();
        foreach (var f in Directory.GetFiles(q.Game, "*.qcmp-old")) File.Delete(f);
        way.Undo();
        check(q.Is(there), "what was put aside for the way back is gone: it goes back all the same");
        q = new Place(dir, there, copy);
        way = q.Swap();
        File.WriteAllBytes(q.World, World(Run1, 3601));
        way.Finish();
        check(Loads(q.Game).EndsWith("ann 4") && WorldCheck.Look(File.ReadAllBytes(q.World))!.Value.Seconds == 3601, "the world was saved before all was finished: that save stays, with the others' things");
        q = new Place(dir, there, copy);
        Directory.Delete(q.Game, recursive: true);
        q.Swap().Finish();
        check(Same(In(q.Game), copy), "the game's folder isn't there, as on a new PC: it is made");
    }

    /// <summary>The power goes at any moment. What was written was on its drive, as it was flushed, but a folder's or a file's new name needn't
    /// be yet, and the save's drive doesn't wait for the other one. So that can be as it was any number of steps ago, and the save's as well.</summary>
    private static void PowerCut(Action<bool, string> check, string dir)
    {
        WorldCopies.PatienceMs = 0;
        foreach (var (what, there, copy) in Cases)
            foreach (bool gameReadsIt in new[] { true, false })
            {
                var p = new Place(dir, there, copy);
                // What each drive had on it, and from which step on.
                List<(int Step, Dictionary<string, byte[]> Files)> game = [], copies = [];
                var written = new List<int>(); // steps after which what a copy has in it is on its drive
                int step = 0;
                bool OfSave(string path) => path.StartsWith(p.Game);
                void Seen(bool save)
                {
                    step++;
                    var (root, list) = save ? (p.Game, game) : (p.Copies, copies);
                    list.Add((step, Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(root, f), File.ReadAllBytes)));
                }
                Seen(save: true);
                Seen(save: false);
                written.Add(step);
                WorldCopies.Write = (path, data) =>
                {
                    File.WriteAllBytes(path, data[..(data.Length / 2)]);
                    Seen(OfSave(path));
                    File.WriteAllBytes(path, data);
                    Seen(OfSave(path));
                    if (!OfSave(path)) written.Add(step);
                };
                WorldCopies.Rename = (from, to) => { RealRename(from, to); Seen(save: false); };
                Restore.Move = (from, to) => { RealMove(from, to); Seen(save: true); };
                Restore.Delete = path => { RealDelete(path); Seen(save: true); };
                var way = p.Swap();
                int swapped = step;
                if (gameReadsIt) way.Finish(); else way.Undo();
                Disk();
                WorldCopies.Write = (path, data) => File.WriteAllBytes(path, data); // without waiting for the drive each time

                var (cuts, worst, wrong) = (0, 0, new List<string>());
                foreach (var g in game)
                    foreach (var c in copies)
                    {
                        // The copies are behind by more than can be: until the game has read the new world even that does no harm.
                        int cut = Math.Max(g.Step, c.Step);
                        bool behind = c.Step < written.Last(w => w <= cut);
                        if (behind && cut > swapped || !gameReadsIt && cut <= swapped) continue; // up to there it is the same
                        cuts++;
                        if (behind) worst++;
                        var q = new Place(p, g.Files, c.Files);
                        void Wrong(string why) => wrong.Add($"the save after step {g.Step}, the copies after {c.Step}, of {step}: {why}; loads '{Loads(q.Game)}', before '{p.Before}', the copy '{p.After}'; {string.Join(" ", In(q.Game).Keys)}; " +
                            string.Join(" ", Directory.GetFiles(q.Copies, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(q.Copies, f))));
                        try
                        {
                            if (Loads(q.Game) is var loads && loads != p.Before && loads != p.After) Wrong("neither the one nor the other");
                            var had = In(q.Game);
                            Restore.Settle(q.World, q.Replaced, Now.AddDays(1)); // the game starts again
                            if (!q.WasIsThere) Wrong("the world from before is gone");
                            if (Directory.GetFiles(q.Game, "*.qcmp-*").Length > 0) Wrong("something is left over");
                            if (!q.Is(had.Where(f => f.Key != "Global.ns.json" && !f.Key.Contains(".qcmp-")).ToDictionary())) Wrong("the save isn't as it was");
                            q.Swap().Finish();
                            if (!q.Is(copy)) Wrong("taken back again, it isn't the copy");
                            WorldCopies.Make([Bin(World(Run3, 1))], q.Replaced, Now.AddDays(2), keepAll: true);
                            if (!q.WasIsThere) Wrong("the world from before is gone later");
                        }
                        catch (Exception e) { Wrong($"{e.GetType().Name} {e.Message}"); }
                        q.Gone();
                    }
                Disk();
                foreach (var w in wrong.Take(3)) Console.WriteLine("     " + w);
                check(wrong.Count == 0 && cuts > 0 && (worst > 0 || !gameReadsIt || there.Count == 0), $"{what}{(gameReadsIt ? "" : ", which the game can't read")}: {cuts} power cuts{(worst > 0 ? $", in {worst} of them even written files aren't there" : "")}: the world from before can be had after each");
                p.Gone();
            }
    }

    /// <summary>What is unfinished in "replaced".</summary>
    private static void Unfinished(Action<bool, string> check, string dir)
    {
        WorldCopies.PatienceMs = 0;
        var replaced = Path.Combine(dir, "unfinished", "replaced");
        string[] There() => [.. Directory.GetDirectories(replaced).Select(d => Path.GetFileName(d)).Order()];
        var (whole, other, broken) = (Files(Bin(World(Run1, 70)), Beside(Run1, (70, 2))), Files(Bin(World(Run1, 80))), Files(Bin(World(Run1, 90)[..700]), Beside(Run1, (90, 2))));
        Put(Path.Combine(replaced, "2027-01-01_10-00-00.part"), whole);
        Put(Path.Combine(replaced, "2027-01-02_10-00-00.part"), broken);
        Put(Path.Combine(replaced, "2027-01-03_10-00-00.part"), Files(Beside(Run1, (90, 2))));
        Put(Path.Combine(replaced, "2027-01-04_10-00-00"), other);
        Put(Path.Combine(replaced, "2027-01-04_10-00-00.part"), whole);
        Put(Path.Combine(replaced, "2027-01-05_10-00-00.part"), Files([.. whole.Select(f => (f.Key, f.Value)), ("notes.txt", [])]));
        for (int i = 0; i < 12; i++) WorldCopies.Make([Bin(World(Run2, i))], replaced, Now.AddDays(i), keepAll: true); // as CarryOn.cs does, and nothing else before it
        check(There().Take(6).SequenceEqual(["2027-01-01_10-00-00", "2027-01-02_10-00-00.part", "2027-01-03_10-00-00.part", "2027-01-04_10-00-00", "2027-01-04_10-00-01", "2027-01-05_10-00-00.part"]) && There().Length == 18,
            "unfinished ones among those that were replaced: the whole ones get their name, and none is ever deleted");
        check(Same(In(Path.Combine(replaced, "2027-01-01_10-00-00")), whole) && Same(In(Path.Combine(replaced, "2027-01-04_10-00-00")), other) && Same(In(Path.Combine(replaced, "2027-01-04_10-00-01")), whole)
            && Same(In(Path.Combine(replaced, "2027-01-02_10-00-00.part")), broken), "  with what was in them");
        check(Restore.All(Path.GetDirectoryName(replaced)!, Newest, []).Select(c => c.World.Seconds).TakeLast(3).SequenceEqual([70, 80, 70]), "  and they are on the list");

        // What lies beside the save and isn't ours, or is nowhere else.
        var (_, there, copy) = Cases[0];
        var p = new Place(dir, there, copy);
        File.WriteAllText(Path.Combine(p.Game, "notes.txt.qcmp-old"), "mine");
        File.WriteAllBytes(p.World + ".qcmp-old", World(Run2, 33));
        File.WriteAllBytes(p.World + ".qcmp-new", World(Run3, 44));
        Restore.Settle(p.World, p.Replaced, Now);
        check(p.Kept.Select(k => WorldCheck.Look(File.ReadAllBytes(Path.Combine(k, "World.bin")))!.Value.Seconds).Order().SequenceEqual([33, 44]) && Loads(p.Game) == p.Before
            && Directory.GetFiles(p.Game, "*.qcmp-*") is [var only] && only.EndsWith("notes.txt.qcmp-old"), "worlds that nobody has anywhere else lie beside the save: each gets a copy of its own");
        p = new Place(dir, there, copy);
        File.WriteAllBytes(p.World + ".qcmp-old", World(Run2, 33));
        WorldCopies.Write = (_, _) => throw new Broken();
        Exception? said = null;
        try { p.Swap(); } catch (Exception e) { said = e; }
        Disk();
        check(said is Broken && File.Exists(p.World + ".qcmp-old") && Loads(p.Game) == p.Before, "no room for that: it stays where it is, and nothing is taken back");
    }

    /// <summary>The game saves while a copy is taken back, or something fails that has nothing to do with the disk.</summary>
    private static void Meanwhile(Action<bool, string> check, string dir)
    {
        WorldCopies.PatienceMs = 2000;
        var (_, there, copy) = Cases[0];
        var (saved, theirs) = (World(Run1, 7300), Players(Run1, (7300, 11), (7200.5, 9)));
        void Stays(string what, bool others, Action<Place, Action> when)
        {
            var p = new Place(dir, there, copy);
            when(p, () => { File.WriteAllBytes(p.World, saved); if (others) File.WriteAllBytes(Path.Combine(p.Game, PlayersName(Run1)), theirs); });
            Exception? said = null;
            try { p.Swap(); } catch (Exception e) { said = e; }
            Disk();
            check(said is InvalidOperationException && File.ReadAllBytes(p.World).SequenceEqual(saved) && Directory.GetFiles(p.Game, "*.qcmp-*").Length == 0 && p.WasKept
                && In(p.Game)[PlayersName(Run1)].SequenceEqual(others ? theirs : there[PlayersName(Run1)]), $"{what}: that save stays ({said?.Message})");
        }
        Stays("the game saves while the new files are written", false, (p, save) => WorldCopies.Write = (path, data) => { RealWrite(path, data); if (path == p.World + ".qcmp-new") save(); });
        foreach (bool others in new[] { false, true })
            Stays($"the game saves right before World.bin is replaced{(others ? ", and what the others have" : "")}", others, (p, save) => Restore.Move = (from, to) => { RealMove(from, to); if (to != p.World && from.EndsWith("new")) save(); });
        Stays("World.bin is in use, as the game saves", false, (p, save) =>
        {
            bool held = false;
            Restore.Move = (from, to) =>
            {
                if (to != p.World || held) { RealMove(from, to); return; }
                held = true;
                save();
                throw new Broken();
            };
        });

        // The way back fails, and not because of the disk.
        var q = new Place(dir, there, copy);
        Restore.Move = (from, to) =>
        {
            if (from.EndsWith("old")) throw new InvalidOperationException("no way back (test)");
            RealMove(from, to);
            if (to == q.World) File.WriteAllText(to, "not what was written");
        };
        Exception? worse = null;
        try { q.Swap(); } catch (Exception e) { worse = e; }
        check(worse is Restore.NotBack { Kept: var kept } && Same(In(kept), there), $"the way back fails for any reason: it says so, and where the world is ({worse?.GetType().Name} {worse?.Message})");
        Disk();
        Restore.Settle(q.World, q.Replaced, Now.AddDays(1));
        check(q.WasIsThere && q.Kept.Count == 1 && Directory.GetFiles(q.Game, "*.qcmp-*").Length == 0, "  the next time the game starts nothing more is kept of it, as it is there already");
    }

    /// <summary>A copy of before friends come in still waits for the newest save when the host has stopped, and takes back an older state.</summary>
    private static void Waiting(Action<bool, string> check, string dir)
    {
        var (_, there, copy) = Cases[0];
        string Job(Place p, Action meanwhile)
        {
            WorldCopies.PatienceMs = 1200;
            WorldCopies.Newest = new(Run1, 7300, Players(Run1, (7300, 11))); // never written
            WorldCopies.Want();
            WorldCopies.Tick(p.World, p.Copies);
            Thread.Sleep(300);
            meanwhile();
            for (int i = 0; i < 400 && WorldCopies.Last.Length == 0; i++) Thread.Sleep(10); // nobody hosts any more, so nobody asks for it
            WorldCopies.Newest = null;
            return WorldCopies.Last;
        }
        void Older(Place p) => File.WriteAllBytes(p.World, copy["World.bin"]);

        WorldCopies.Last = "";
        var p = new Place(dir, there, copy);
        var said = Job(p, () => { WorldCopies.GiveUp(); Older(p); });
        check(said == "not saved yet" && Directory.GetDirectories(p.Copies).Length == 1, $"a copy waits for a save, and another state is taken back: it gives up ({said})");
        WorldCopies.Last = "";
        p = new Place(dir, there, copy);
        said = Job(p, () => { File.WriteAllBytes(p.World, World(Run2, 50)); WorldCopies.Newest = new(Run2, 50, null); });
        check(said == "not saved yet" && Directory.GetDirectories(p.Copies).Length == 1, $"or another world is there: the same ({said})");
    }

    // ---------------------------------------------------------------- the list

    private static void List(Action<bool, string> check, string dir)
    {
        var copies = Path.Combine(dir, "list");
        var known = new Restore.Known();
        List<string> All() => [.. Restore.All(copies, Newest, known).Select(c => (c.Replaced ? "replaced " : "") + Path.GetFileName(c.Folder))];
        check(!Restore.Any(copies) && All().Count == 0, "no folder: no copies");
        Directory.CreateDirectory(copies);
        check(!Restore.Any(copies) && All().Count == 0, "an empty one: none either");
        string Make(string name, params (string Name, byte[] Data)[] files) => Put(Path.Combine(copies, name), Files(files));
        Make("replaced\\2027-01-31_21-00-00", Bin(World(Run2, 5)));
        check(Restore.Any(copies) && All() is ["replaced 2027-01-31_21-00-00"], "only one that was replaced: that one");
        var first = Make("2027-01-30_10-00-00", Bin(World(Run1, 3600.25)), Beside(Run1, (3600.25, 4)));
        Make("2027-02-01_10-00-00", Bin(World(Run1, 7200.5)));
        string[] expected = ["2027-02-01_10-00-00", "replaced 2027-01-31_21-00-00", "2027-01-30_10-00-00"];
        check(All().SequenceEqual(expected), "the newest first, with those that were replaced");
        check(Restore.All(copies, Newest, known)[^1] is { World: { Seconds: 3600.25, Version: Newest } about, Made: var made } && about.Run == Run1 && made == new DateTime(2027, 1, 30, 10, 0, 0), "each says when it was made, how long it was played, and which world it is");
        Make("2027-02-02_10-00-00", Bin(World(Run1, 1)[..500]));
        Make("2027-02-02_11-00-00", Bin(World(Run1, 1, Newest + 1)));
        Make("2027-02-02_12-00-00", Bin(World(Run1, 1)), (PlayersName(Run1), "{ \"saves\": [ 1"u8.ToArray()));
        Make("2027-02-02_13-00-00.part", Bin(World(Run1, 1)));
        Make("2027-02-02_14-00-00", Beside(Run1, (1, 1)));
        Make("2027-02-02_15-00-00", Bin(World(Run1, 1)), ("notes.txt", []));
        Make("before the boss", Bin(World(Run1, 1)));
        check(All().SequenceEqual(expected), "not those that are broken, of a newer game, unfinished, without a world, or not the mod's");
        check(Restore.All(copies, Newest + 1, known).Count == 4, "a newer game offers the newer one too");
        var file = Path.Combine(first, "World.bin");
        var written = File.GetLastWriteTimeUtc(file);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) check(All().SequenceEqual(expected), "what was read once isn't read again");
        File.WriteAllBytes(file, World(Run1, 3700));
        File.SetLastWriteTimeUtc(file, written.AddSeconds(5));
        check(Restore.All(copies, Newest, known)[^1].World.Seconds == 3700, "unless it was written since");

        var game = Put(Path.Combine(dir, "own"), Files(Bin(World(Run1, 9000)), (PlayersName(Run1), "broken"u8.ToArray())));
        check(Restore.Own(Path.Combine(game, "World.bin"), known) is { World.Seconds: 9000 }, "the player's own world, whatever lies beside it");
        check(Restore.Own(Path.Combine(dir, "none", "World.bin"), known) == null, "or none");
    }

    /// <summary>With the worlds of real games, if QC_WORLDS names a folder with some.</summary>
    private static void Real(Action<bool, string> check, string dir)
    {
        if (Environment.GetEnvironmentVariable("QC_WORLDS") is not { Length: > 0 } folder) return;
        WorldCopies.PatienceMs = 300;
        var all = Directory.GetFiles(folder, "World.bin", SearchOption.AllDirectories).Select(f => In(Path.GetDirectoryName(f)!).Where(x => x.Key == "World.bin" || WorldCopies.RunOf(x.Key) != null).ToDictionary()).ToList();
        int good = 0;
        for (int i = 0; i < all.Count; i++)
        {
            var (there, copy) = (all[i], all[(i + 1) % all.Count]);
            var p = new Place(dir, there, copy);
            var about = WorldCheck.Look(copy["World.bin"]);
            bool ok = about is { Version: Newest, Seconds: >= 0 } a && WorldCopies.Has(copy["World.bin"], a.Run) && WorldCopies.Has(copy["World.bin"], a.Seconds);
            var way = p.Swap();
            ok &= WorldCheck.Look(File.ReadAllBytes(p.World)) == about;
            way.Undo();
            ok &= p.Is(there);
            way = p.Swap();
            way.Finish();
            ok &= p.Is(copy) && p.WasKept;
            Restore.Swap(p.World, way.Kept, p.Replaced, Newest, Now.AddHours(1)).Finish();
            ok &= p.Is(there);
            if (ok) good++; else Console.WriteLine($"     {i}: {about}");
            p.Gone();
        }
        check(good == all.Count, $"{good} of {all.Count} real worlds from '{folder}': taken back, and back again");
    }
}
