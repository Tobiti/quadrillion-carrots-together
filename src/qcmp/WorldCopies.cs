using System.Globalization;

namespace Qcmp;

/// <summary>
/// A copy of the world from before friends come in: what they do goes into the host's own save, and the three older states that
/// the game keeps are a few minutes old. QCMP\world-copies\2027-01-31_20-15-00 has World.bin and, if others were ever in this
/// world, the file with what they have there, both named as in the game's save folder. Restore.cs takes one back, and README.md says how
/// to do it by hand.
///   - The save is only read, and in a way that lets the game replace it meanwhile (it writes beside it, then swaps the two).
///   - Both files are of one moment: what the others have comes from Players.cs together with the play time of the save it goes
///     with, and the world is taken once it has that play time in it. So a save that is being written is waited for.
///   - A copy has its name once all of it is on the disk. Until then, and while it is deleted, the folder ends in ".part". World.bin is
///     written last: if that is whole, all of it is.
///   - The player's own save that a friend's world (CarryOn.cs) or one of these copies (Restore.cs) replaces is copied to "replaced" in
///     there, and that copy is never deleted, also not an unfinished one: after a power cut it can be all that is left (Complete).
///   - Only folders with such a name and nothing else in them than these files are ever deleted, file by file.
/// All of that on another thread: a slow or full disk, or a file in use, costs the copy and not the game.
/// No game calls here: harness/emotecheck (CopyChecks.cs) runs it without the game.
/// </summary>
internal static class WorldCopies
{
    private const int KeepLast = 10, KeepDays = 7; // the last ten, and the first of each day for so many days
    /// <summary>How long a save that is being written or a file in use is waited for.</summary>
    internal static int PatienceMs = 30_000;
    internal const string World = "World.bin", Replaced = "replaced";
    private const string Unfinished = ".part", NameFormat = "yyyy-MM-dd_HH-mm-ss";

    public static string PlayersFile(string runId) => $"qcmp-players-{runId}.json";

    /// <summary>The run in such a name; null if it isn't one.</summary>
    internal static string? RunOf(string name) =>
        name.Split('-') is [_, _, { Length: 37 } id] && Guid.TryParseExact(id[..32], "N", out var run) && name == PlayersFile(run.ToString("N")) ? id[..32] : null;

    /// <summary>The world in a save folder, and the file with what the others have that lies beside it.</summary>
    internal static string WorldIn(string saves) => Path.Combine(saves, "Game", World);
    internal static string PlayersBeside(string worldFile, string runId) => Path.Combine(Path.GetDirectoryName(worldFile)!, PlayersFile(runId));

    // Both are in the file as they are in memory: 16 bytes that no other run has, and 8 that no other save of it has.
    internal static bool Has(byte[] world, Guid run) => world.AsSpan().IndexOf(run.ToByteArray()) >= 0;
    internal static bool Has(byte[] world, double at) => world.AsSpan().IndexOf(BitConverter.GetBytes(at)) >= 0;

    /// <summary>The newest save of the world that runs here, written or about to be. At: how long it was played by then (-1: an old
    /// save that doesn't say). Players: what PlayersFile has in it, null if nobody else was ever there.</summary>
    public sealed record Save(Guid Run, double At, byte[]? Players);

    /// <summary>Null: this world was never saved yet, so there's nothing to copy.</summary>
    public static volatile Save? Newest;

    // ---------------------------------------------------------------- when (main thread)

    private static bool _wanted;
    private static Save? _notOnDisk;
    private static Task<Exception?>? _job;
    /// <summary>What became of the last one, for the log and the tests.</summary>
    public static volatile string Last = "";

    /// <summary>No copy is wanted, and none is being made.</summary>
    public static bool Idle => !_wanted && _job == null;

    private static CancellationTokenSource _stop = new();

    /// <summary>World.bin is about to be another one (Restore.cs). A copy that still waits for a save would take that for it, with what the
    /// others have by now.</summary>
    public static void GiveUp()
    {
        _stop.Cancel();
        _stop = new();
    }

    /// <summary>Friends can come into another world than before: hosting starts, or a world is loaded.</summary>
    public static void Want() => (_wanted, _notOnDisk) = (true, null);

    /// <summary>Every frame while the player hosts a world of their own and is in it. Gives what went wrong, once.</summary>
    public static Exception? Tick(string worldFile, string folder)
    {
        if (_job is { IsCompleted: true } done)
        {
            _job = null;
            if (done.Result is NotSaved { Save: var save }) (_wanted, _notOnDisk) = (true, save); // again once there is another save
            else if (!_wanted && done.Result != null) return done.Result;
        }
        if (_wanted && _job == null && Newest is { } newest && !ReferenceEquals(newest, _notOnDisk))
        {
            _wanted = false;
            var stop = _stop.Token;
            _job = Task.Run(() => Try(worldFile, folder, stop));
        }
        return null;
    }

    private static Exception? Try(string worldFile, string folder, CancellationToken stop)
    {
        try
        {
            Last = Make(worldFile, folder, DateTime.Now, stop);
            Log.Info("world copy: " + Last);
            return null;
        }
        catch (NotSaved e)
        {
            Last = "not saved yet";
            Log.Info("world copy: this world isn't saved yet");
            return e;
        }
        catch (Exception e)
        {
            Last = "failed: " + e.Message;
            Log.Error("world copy", e);
            return e;
        }
    }

    // ---------------------------------------------------------------- the copy (any thread)

    /// <summary>The world that runs here isn't the one in the file: a new game replaces the old one with its first save.</summary>
    public sealed class NotSaved(Save? save) : Exception
    {
        public Save? Save => save;
    }

    /// <summary>Gives "made NAME", or "same as NAME" if nothing was saved since that one.</summary>
    internal static string Make(string worldFile, string folder, DateTime now, CancellationToken stop = default)
    {
        var (world, save) = Read(worldFile, stop);
        return Make(world, save, folder, now, keepAll: false);
    }

    /// <summary>The same of a world that doesn't run here, before another one takes its place (CarryOn.cs). Nobody writes to it meanwhile.
    /// It is nowhere else then, so it stays: they have a folder of their own. Throws if it can't be copied, or isn't there any more.</summary>
    internal static string MakeOf(string worldFile, Guid run, string folder, DateTime now)
    {
        var world = ReadAll(worldFile);
        if (!Has(world, run)) throw new IOException($"'{worldFile}' is another world by now");
        var players = PlayersBeside(worldFile, run.ToString("N"));
        return Make(world, new Save(run, -1, File.Exists(players) ? ReadAll(players) : null), folder, now, keepAll: true);
    }

    private static string Make(byte[] world, Save save, string folder, DateTime now, bool keepAll)
    {
        var files = new List<(string Name, byte[] Data)> { (World, world) };
        if (save.Players != null) files.Add((PlayersFile(save.Run.ToString("N")), save.Players));
        var (copy, made) = Make(files, folder, now, keepAll, save);
        return (made ? "made " : "same as ") + copy;
    }

    private static readonly Lock OneAtATime = new(); // or Complete would take a copy that is being made for one that was left

    /// <summary>A copy of just these files, or the name of the newest one if that has the same in it. keepAll: no older one goes for it, and no
    /// unfinished one. save: what the world is, if that is known.</summary>
    internal static (string Name, bool Made) Make(List<(string Name, byte[] Data)> files, string folder, DateTime now, bool keepAll, Save? save = null)
    {
        using var only = OneAtATime.EnterScope();
        Directory.CreateDirectory(folder);
        if (keepAll) Complete(folder);
        if (Copies(folder).Where(n => MadeAt(n) <= now).Max(StringComparer.Ordinal) is { } before && Same(Path.Combine(folder, before), files, save)) return (before, false);
        var copy = NewFolder(folder, ref now);
        var part = copy + Unfinished;
        try
        {
            Directory.CreateDirectory(part);
            foreach (var (name, data) in files.OrderBy(f => f.Name == World)) Write(Path.Combine(part, name), data);
            Patiently(() => Rename(part, copy)); // a virus scanner may still be at it
        }
        catch (Exception)
        {
            try { Delete(part); } catch (Exception e) when (IsDisk(e)) { } // the next copy tries again
            throw;
        }
        Flush(copy);
        if (keepAll) return (Path.GetFileName(copy), true);
        // The old ones go only now that there is a new one.
        foreach (var old in Outdated(Copies(folder), now).Concat(Copies(folder, Unfinished)))
            try
            {
                var gone = Path.Combine(folder, old);
                if (!old.EndsWith(Unfinished)) Directory.Move(gone, gone += Unfinished);
                Delete(gone);
                Log.Info($"world copy: {old} deleted");
            }
            catch (Exception e) when (IsDisk(e)) { Log.Warn($"world copy: {old} can't be deleted now: {e.Message}"); }
        return (Path.GetFileName(copy), true);
    }

    /// <summary>In "replaced", where nothing is ever deleted: what a crash or a power cut left unfinished gets its name if it is whole. The
    /// save can be on another drive than these copies, and that one can be further on when the power goes: World.bin is the new world
    /// already, and the one before is only here.</summary>
    internal static void Complete(string folder)
    {
        using var only = OneAtATime.EnterScope();
        if (!Directory.Exists(folder)) return;
        foreach (var name in Copies(folder, Unfinished))
            try
            {
                var part = Path.Combine(folder, name);
                if (!File.Exists(Path.Combine(part, World)) || WorldCheck.Look(ReadAll(Path.Combine(part, World))) == null) continue;
                var (copy, made) = (part[..^Unfinished.Length], MadeAt(name[..^Unfinished.Length])!.Value);
                if (Path.Exists(copy)) copy = NewFolder(folder, ref made);
                Rename(part, copy);
                Flush(copy);
                Log.Warn($"world copy: {name} was left unfinished, but is whole: it is {Path.GetFileName(copy)} now");
            }
            catch (Exception e) when (IsDisk(e)) { Log.Warn($"world copy: {name} can't be finished now: {e.Message}"); }
    }

    /// <summary>(Tests see here how far it got.)</summary>
    internal static Action<string, string> Rename = Directory.Move;

    /// <summary>So that a new name is on the disk, too, before anything else happens: with a file, NTFS writes down all it did before. Nothing
    /// relies on it.</summary>
    private static void Flush(string copy)
    {
        try
        {
            using var f = new FileStream(Path.Combine(copy, World), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            f.Flush(flushToDisk: true);
        }
        catch (Exception e) when (IsDisk(e)) { }
    }

    /// <summary>A folder in there named after this moment, or after the next one that no folder has yet.</summary>
    internal static string NewFolder(string folder, ref DateTime now)
    {
        string made;
        while (Path.Exists(made = Path.Combine(folder, now.ToString(NameFormat, CultureInfo.InvariantCulture))) || Path.Exists(made + Unfinished)) now = now.AddSeconds(1);
        return made;
    }

    /// <summary>The world as it was last saved, and what the others had then. It is there whole at any time, so what can take a while
    /// is the newest save. If that doesn't come (the game couldn't write it), the one before is what there is.</summary>
    private static (byte[] World, Save Save) Read(string worldFile, CancellationToken stop)
    {
        (byte[], Save)? before = null;
        var run = Newest?.Run;
        for (long start = Environment.TickCount64; ; Thread.Sleep(100))
        {
            bool last = Environment.TickCount64 - start >= PatienceMs;
            if (Newest is not { } save || save.Run != run || stop.IsCancellationRequested) throw new NotSaved(null); // another world is there by now
            if (last && before?.Item2.Run == save.Run)
            {
                Log.Warn("world copy: the newest save isn't on the disk, taking the one before");
                return before.Value;
            }
            try
            {
                var world = ReadAll(worldFile);
                if (Has(world, save.Run))
                {
                    // There is such a file, but it couldn't be read when this world was loaded.
                    var players = PlayersBeside(worldFile, save.Run.ToString("N"));
                    if (save.Players == null && File.Exists(players)) save = save with { Players = ReadAll(players) };
                    if (stop.IsCancellationRequested) continue; // maybe it was read after that
                    if (save.At < 0 || Has(world, save.At)) return (world, save);
                    before = (world, save); // what the others have has the last saves in it, not only the newest
                }
                else if (last) throw new NotSaved(save);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { if (last) throw new NotSaved(save); }
            catch (Exception e) when (!last && IsDisk(e)) { }
        }
    }

    /// <summary>Without keeping the game from replacing the file meanwhile, which File.ReadAllBytes would.</summary>
    internal static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    internal static byte[] ReadAll(string path)
    {
        using var f = Open(path);
        var data = new byte[f.Length];
        f.ReadExactly(data);
        return data;
    }

    /// <summary>Only returns once it is on the disk, and as it should be. (Tests put a full disk here.)</summary>
    internal static Action<string, byte[]> Write = static (path, data) =>
    {
        using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        {
            f.Write(data);
            f.Flush(flushToDisk: true);
        }
        if (!ReadAll(path).AsSpan().SequenceEqual(data)) throw new IOException($"'{path}' isn't what was written");
    };

    private static bool Same(string copy, List<(string Name, byte[] Data)> files, Save? save)
    {
        try
        {
            return Directory.GetFiles(copy).Length == files.Count && files.All(f => ReadAll(Path.Combine(copy, f.Name)) is var there && (there.AsSpan().SequenceEqual(f.Data)
                // The game saves a world as soon as it has loaded it, and a few bytes that mean nothing are others then.
                || f.Name == World && save is { At: >= 0 } && Has(there, save.Run) && Has(there, save.At)));
        }
        catch (Exception e) when (IsDisk(e)) { return false; }
    }

    internal static void Patiently(Action act)
    {
        for (long start = Environment.TickCount64; ; Thread.Sleep(100))
            try { act(); return; }
            catch (Exception e) when (IsDisk(e) && Environment.TickCount64 - start < PatienceMs) { }
    }

    internal static bool IsDisk(Exception e) => e is IOException or UnauthorizedAccessException;

    // ---------------------------------------------------------------- which ones stay

    /// <summary>When a copy was made, from the name of its folder; null if that isn't a copy's name.</summary>
    internal static DateTime? MadeAt(string name) =>
        DateTime.TryParseExact(name, NameFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;

    /// <summary>The copies among these that aren't needed any more. Never one from the future: then the clock is wrong or was, and
    /// there's no telling how old it is. So the one just made is always the newest here, and stays.</summary>
    internal static List<string> Outdated(IEnumerable<string> names, DateTime now)
    {
        var copies = names.Where(n => MadeAt(n) <= now).OrderDescending(StringComparer.Ordinal).ToList(); // the newest first
        var firstOfDay = copies.GroupBy(n => MadeAt(n)!.Value.Date).Where(day => (now.Date - day.Key).Days <= KeepDays).Select(day => day.Last());
        return copies.Skip(KeepLast).Except(firstOfDay).ToList();
    }

    /// <summary>The folders in here that this mod made: named as a copy is, and nothing in them but its files. Whatever the player
    /// put here, renamed or added something to isn't among them.</summary>
    internal static List<string> Copies(string folder, string ending = "")
    {
        bool IsCopy(DirectoryInfo d)
        {
            if (!d.Name.EndsWith(ending) || MadeAt(d.Name[..^ending.Length]) == null || d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            try { return d.GetFileSystemInfos() is var all && all.All(IsOurs) && (ending.Length > 0 || all.Any(f => f.Name == World)); }
            catch (Exception e) when (IsDisk(e)) { return false; }
        }
        return new DirectoryInfo(folder).GetDirectories().Where(IsCopy).Select(d => d.Name).ToList();
    }

    private static bool IsOurs(FileSystemInfo f) => f is FileInfo && !f.Attributes.HasFlag(FileAttributes.ReadOnly)
        && (f.Name == World || RunOf(f.Name) != null);

    private static void Delete(string folder)
    {
        foreach (var f in new DirectoryInfo(folder).GetFiles().Where(IsOurs)) f.Delete();
        Directory.Delete(folder); // refuses if there is anything else
    }
}
