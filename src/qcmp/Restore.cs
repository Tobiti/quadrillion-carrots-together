using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Takes back a copy of the world (WorldCopies.cs) while the game is at its main menu; the button for it is in RestorePage.cs. World.bin
/// is the most valuable file the player has. So whatever fails, and whenever the game or the PC goes down: it is whole, it is either the
/// world from before or the copy, and the others' things beside it go with that one. In this order:
///   1. The copy is looked through (WorldCheck.cs). The game can't read a broken one or one that a newer game saved, and would put one
///      of its own older states in its place: such a copy is refused.
///   2. The world that is there is copied to "replaced" with all players' files beside it, and the two are compared.
///   3. The new files are written beside the old ones, and the old ones a second time: from here on nothing needs room on the disk,
///      also not the way back.
///   4. The players' file gets what goes with either world: Players.cs tells them apart by how long they were played. Then the copy
///      replaces World.bin in one step: there is always one or the other.
///   5. The game reads it (RestorePage.cs). If it does, the players' files become those of the copy, and of other worlds none stays: they
///      are in "replaced". If not, what was there is put back.
/// What a crash leaves (.qcmp-new, .qcmp-old) is read by nobody, and goes the next time.
/// No game calls here: harness/emotecheck (RestoreChecks.cs) lets every step fail, and the game go down at each.
/// </summary>
internal static class Restore
{
    private const string World = WorldCopies.World, New = ".qcmp-new", Old = ".qcmp-old";

    /// <summary>A saved world. Made: when it was copied, or saved if it is the player's own. Replaced: another one took its place then.</summary>
    public sealed record Copy(string Folder, DateTime Made, bool Replaced, WorldCheck.About World);

    /// <summary>What was found in a World.bin, and when that was written: each has a few MB, and a copy never changes.</summary>
    public sealed class Known : Dictionary<string, (DateTime Written, WorldCheck.About? World)>;

    /// <summary>Both end in one step, or nothing happened. (Tests put files in use here, and a game that isn't there any more.)</summary>
    internal static Action<string, string> Move = static (from, to) => File.Move(from, to, overwrite: true);
    internal static Action<string> Delete = File.Delete;

    // ---------------------------------------------------------------- which copies there are

    /// <summary>Is there a copy at all? Only looks at names.</summary>
    public static bool Any(string worldCopies) => Folders(worldCopies).Any();

    /// <summary>Those that the game can load, the newest first. newest: how it saves worlds itself (WorldCheck.About.Version).</summary>
    public static List<Copy> All(string worldCopies, int newest, Known known) => Folders(worldCopies)
        .Select(f => Look(f.Folder, known, withPlayers: true) is { } world && Fits(world, newest) ? new Copy(f.Folder, f.Made, f.Replaced, world) : null)
        .OfType<Copy>().OrderByDescending(c => c.Made).ToList();

    /// <summary>The player's own world; null if there is none, or none that can be read.</summary>
    public static Copy? Own(string worldFile, Known known) => Path.GetDirectoryName(worldFile)! is var folder && Look(folder, known) is { } world
        ? new(folder, File.GetLastWriteTime(worldFile), false, world) : null;

    private static IEnumerable<(string Folder, DateTime Made, bool Replaced)> Folders(string worldCopies)
    {
        foreach (var (folder, replaced) in new[] { (worldCopies, false), (Path.Combine(worldCopies, "replaced"), true) })
            if (Directory.Exists(folder))
                foreach (var name in WorldCopies.Copies(folder)) yield return (Path.Combine(folder, name), WorldCopies.MadeAt(name)!.Value, replaced);
    }

    /// <summary>withPlayers: if the others' file can't be read, the world doesn't count either.</summary>
    private static WorldCheck.About? Look(string folder, Known known, bool withPlayers = false)
    {
        try
        {
            var file = Path.Combine(folder, World);
            var written = File.GetLastWriteTimeUtc(file);
            if (known.TryGetValue(file, out var before) && before.Written == written) return before.World;
            var world = WorldCheck.Look(WorldCopies.ReadAll(file));
            if (withPlayers && world is { } w && Path.Combine(folder, WorldCopies.PlayersFile(w.Run.ToString("N"))) is var players && File.Exists(players)) Saves(WorldCopies.ReadAll(players), w.Seconds);
            known[file] = (written, world);
            return world;
        }
        catch (Exception e) when (WorldCopies.IsDisk(e) || IsJson(e)) { return null; }
    }

    private static bool Fits(WorldCheck.About world, int newest) => world.Run != default && world.Version >= 0 && world.Version <= newest;
    private static bool IsJson(Exception e) => e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException;

    // ---------------------------------------------------------------- taking one back (any thread)

    /// <summary>It went wrong, and the world that was there couldn't be put back either. The copy is in its place.</summary>
    public sealed class NotBack(string kept, Exception why) : IOException(why.Message, why)
    {
        /// <summary>The folder with the world that was there.</summary>
        public string Kept => kept;
    }

    /// <summary>Steps 1 to 4. If it throws, what was there is there as before; only after NotBack it isn't.</summary>
    public static Way Swap(string worldFile, string copy, string replaced, int newest, DateTime now)
    {
        if (!File.Exists(Path.Combine(copy, World))) throw new FileNotFoundException(Tr("That copy isn't there any more."));
        var wanted = Files(copy);
        if (WorldCheck.Look(wanted[World]) is not { } world || !Fits(world, newest)) throw Damaged();

        var folder = Path.GetDirectoryName(worldFile)!;
        Directory.CreateDirectory(folder);
        foreach (var left in Left(folder)) Delete(left);
        var there = Files(folder);
        var was = there.TryGetValue(World, out var old) ? WorldCheck.Look(old) : null;
        var players = WorldCopies.PlayersFile(world.Run.ToString("N"));
        byte[]? both;
        try { both = Both(wanted.GetValueOrDefault(players), world, there.GetValueOrDefault(players), was?.Run == world.Run ? was.Value.Seconds : null); }
        catch (Exception e) when (IsJson(e)) { throw Damaged(); }

        var kept = "";
        if (there.Count > 0)
        {
            kept = Path.Combine(replaced, WorldCopies.Make([.. there.Select(f => (f.Key, f.Value))], replaced, now, keepAll: true).Split(' ')[^1]);
            if (!Same(Files(kept), there)) throw new IOException($"'{kept}' isn't what was copied");
        }

        var way = new Way(folder, kept, world, players, there, wanted);
        try { way.Go(both); }
        catch (Exception e)
        {
            try { way.Undo(); }
            catch (Exception worse) when (WorldCopies.IsDisk(worse)) { throw new NotBack(kept, worse); }
            Log.Warn($"restore: {e.Message}: what was there is there as before");
            throw;
        }
        return way;
    }

    private static InvalidDataException Damaged() => new(Tr("That copy is damaged, or a newer version of the game made it."));

    /// <summary>The copy is in the place of the world that was there, and the game hasn't read it yet.</summary>
    public sealed class Way(string folder, string kept, WorldCheck.About world, string players, Dictionary<string, byte[]> there, Dictionary<string, byte[]> wanted)
    {
        /// <summary>The folder in "replaced" with what was there, "" if there was nothing.</summary>
        public string Kept => kept;
        public WorldCheck.About World => world;

        private readonly HashSet<string> _replaced = []; // only these are put back: another one is as it was, or was saved meanwhile

        private string At(string name) => Path.Combine(folder, name);

        internal void Go(byte[]? both)
        {
            if (both != null) Prepare(players, both);
            Prepare(Restore.World, wanted[Restore.World]);
            if (!Same(Files(folder), there)) throw new IOException("the world was saved meanwhile");
            if (both != null) Replace(players);
            Replace(Restore.World);
            if (!Holds(At(Restore.World), wanted[Restore.World])) throw new IOException("World.bin isn't what was written");
        }

        private void Prepare(string name, byte[] data)
        {
            WorldCopies.Write(At(name) + New, data);
            if (there.TryGetValue(name, out var was)) WorldCopies.Write(At(name) + Old, was);
        }

        private void Replace(string name, string with = New)
        {
            _replaced.Add(name);
            WorldCopies.Patiently(() => Move(At(name) + with, At(name)));
        }

        /// <summary>What was there is put back, the world first. Throws if that can't be done.</summary>
        public void Undo()
        {
            Back(Restore.World);
            try { Back(players); }
            catch (Exception e) when (WorldCopies.IsDisk(e)) { Log.Warn($"restore: {players} has what goes with either world, and stays so: {e.Message}"); }
            Tidy(folder);
        }

        private void Back(string name)
        {
            if (!_replaced.Contains(name)) return;
            if (!there.TryGetValue(name, out var was))
            {
                if (File.Exists(At(name))) WorldCopies.Patiently(() => Delete(At(name)));
                return;
            }
            if (Holds(At(name), was)) return;
            if (!Holds(At(name) + Old, was)) { Delete(At(name) + Old); WorldCopies.Write(At(name) + Old, was); } // somebody took it away
            Replace(name, Old);
        }

        /// <summary>Step 5: the game has the copy. Nothing that fails here does any harm: a world only asks for its own players' file, and
        /// what goes with the copy is in that already.</summary>
        public void Finish()
        {
            if (!Holds(At(Restore.World), wanted[Restore.World])) { Log.Warn("restore: World.bin has changed since, the files beside it stay as they are"); return; }
            foreach (var name in wanted.Keys.Union(there.Keys).Where(n => n != Restore.World))
                try
                {
                    if (!wanted.TryGetValue(name, out var data)) { Delete(At(name)); continue; }
                    if (Holds(At(name), data)) continue;
                    Delete(At(name) + New);
                    WorldCopies.Write(At(name) + New, data);
                    Replace(name);
                }
                catch (Exception e) when (WorldCopies.IsDisk(e)) { Log.Warn($"restore: {name} stays as it is: {e.Message}"); }
            Tidy(folder);
        }
    }

    /// <summary>World.bin and all players' files of a folder.</summary>
    private static Dictionary<string, byte[]> Files(string folder)
    {
        var files = new Dictionary<string, byte[]>();
        foreach (var file in Directory.GetFiles(folder))
            if (Path.GetFileName(file) is var name && (name == World || WorldCopies.RunOf(name) != null)) WorldCopies.Patiently(() => files[name] = WorldCopies.ReadAll(file));
        return files;
    }

    private static bool Same(Dictionary<string, byte[]> a, Dictionary<string, byte[]> b) =>
        a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out var other) && f.Value.AsSpan().SequenceEqual(other));

    private static bool Holds(string file, byte[] data)
    {
        try { return File.Exists(file) && WorldCopies.ReadAll(file).AsSpan().SequenceEqual(data); }
        catch (Exception e) when (WorldCopies.IsDisk(e)) { return false; }
    }

    private static IEnumerable<string> Left(string folder) => Directory.GetFiles(folder).Where(f => f.EndsWith(New) || f.EndsWith(Old));

    private static void Tidy(string folder)
    {
        try { foreach (var left in Left(folder)) Delete(left); }
        catch (Exception e) when (WorldCopies.IsDisk(e)) { Log.Warn($"restore: a file that nobody needs any more stays: {e.Message}"); }
    }

    // ---------------------------------------------------------------- the players' file for either world

    private static double At(JsonElement save) => save.GetProperty("play_seconds").GetDouble();

    private static List<JsonElement> Saves(byte[] players, double at)
    {
        using var doc = JsonDocument.Parse(OldFiles.Players(players, at));
        var saves = doc.RootElement.GetProperty("saves").EnumerateArray().Select(s => s.Clone()).ToList();
        foreach (var s in saves) At(s);
        return saves;
    }

    /// <summary>What goes with the copy comes first, then what goes with the world that is there, if it is the same one (until: how long that
    /// was played), then whatever else its file has: the game itself may go back to a state from before. null: nobody else was ever in either.</summary>
    private static byte[]? Both(byte[]? copys, WorldCheck.About copy, byte[]? there, double? until)
    {
        if (copys == null && there == null) return null;
        var mine = copys == null ? [] : Saves(copys, copy.Seconds);
        List<JsonElement> before = [];
        try { if (there != null) before = Saves(there, until ?? copy.Seconds); }
        catch (Exception e) when (IsJson(e)) { } // nobody can read it, so it goes with no world
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("run_id", copy.Run.ToString("N"));
            if (copys != null)
                using (var doc = JsonDocument.Parse(OldFiles.Players(copys, copy.Seconds)))
                    foreach (var p in doc.RootElement.EnumerateObject()) if (p.Name is not ("run_id" or "saves")) p.WriteTo(w);
            w.WriteStartArray("saves");
            Save(mine, copy.Seconds);
            if (until is { } u && u != copy.Seconds) Save(before, u);
            foreach (var s in before) if (At(s) != copy.Seconds && At(s) != until) s.WriteTo(w);
            w.WriteEndArray();
            w.WriteEndObject();

            // As Players.cs chooses: the one with this play time, else the first. With none, the others had nothing then.
            void Save(List<JsonElement> saves, double at)
            {
                w.WriteStartObject();
                w.WriteNumber("play_seconds", at);
                if (saves.Count == 0) { w.WriteStartObject("players"); w.WriteEndObject(); }
                else foreach (var p in saves[Math.Max(0, saves.FindIndex(s => At(s) == at))].EnumerateObject()) if (p.Name != "play_seconds") p.WriteTo(w);
                w.WriteEndObject();
            }
        }
        return ms.ToArray();
    }
}
