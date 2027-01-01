using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The mod loader (docs/MODS.md). Players put .zip mods in QCMP\mods and turn them on in the panel. A mod is a native
/// DLL with the player's full rights, so it stays off until the player turns on that exact file (by its SHA-256), and
/// it's loaded at once, or at the next game start if it was on already. A zip can also, or only, bring content
/// (ContentFiles). Mods only change in the main menu, never in a game (Locked), and turning off one with a DLL takes a
/// restart. They are never downloaded, received or sent: the host only compares lists.
/// </summary>
internal static unsafe partial class Mods
{
    private const int MaxZips = 100, MaxEntries = 1000, MaxManifest = 64 * 1024;
    internal const long MaxZip = 64 << 20, MaxDll = 64 << 20, MaxTotal = 256 << 20;

    /// <summary>One zip of the mods folder, as it was at the last scan.</summary>
    internal sealed class Zip
    {
        public string File = "", Sha = "", Name = "", Version = "";
        public string Problem = ""; // why it can't be used
        public string Note = "";
        public bool Busy;           // couldn't be opened just now
        public bool Code;           // has a DLL, rather than only pictures, models and sounds
    }

    /// <summary>A problem to show to the player.</summary>
    private sealed class ModException(string message) : Exception(message);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint LoadLibraryExW(string path, nint file, uint flags);
    [DllImport("kernel32")] private static extern int SetThreadErrorMode(uint mode, uint* old);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern nint ShellExecuteW(nint hwnd, string verb, string file, string? args, string? dir, int show);

    private static string _dir = "";
    private static string StateFile => Path.Combine(_dir, "enabled.txt");
    private static string Marker => Path.Combine(_dir, ".loading");

    private static List<Zip> _zips = new();
    private static readonly Dictionary<string, string> _enabled = new(); // SHA-256 -> zip name when it was turned on
    private static readonly Dictionary<string, ContentFiles.Pack> _packs = new(); // SHA-256 -> what it brings, once read
    private static readonly Dictionary<string, string> _failed = new();  // SHA-256 -> why it didn't load
    private static readonly Dictionary<string, string> _notes = new();   // SHA-256 -> something to know about a loaded one
    /// <summary>The mods running in this game.</summary>
    internal static readonly List<Zip> Loaded = new();
    /// <summary>In a game, or with players connected: everyone's mods were compared, so they stay as they are.</summary>
    internal static bool Locked;
    /// <summary>Puts what the loaded mods bring in the game. False: some of the game's own needs a restart to come back.</summary>
    internal static Func<ContentFiles.Pack, bool> UseContent = _ => true;
    private static bool _leftovers;
    private static string Changed => Tr("the zip has just changed, press Refresh");
    private static string _crashed = "", _message = "";
    private static int _page;

    private static bool On(Zip z) => _enabled.ContainsKey(z.Sha);

    // ---------------------------------------------------------------- loading

    /// <summary>Main thread, at the end of boot: loads the mods the player turned on. Never throws.</summary>
    public static void LoadEnabled(string modDir)
    {
        _dir = Path.GetFullPath(Path.Combine(modDir, "mods"));
        _mainThread = Environment.CurrentManagedThreadId;
        try
        {
            Directory.CreateDirectory(_dir);
            ReadState();
            if (!CheckMarker()) return;
            Scan();
            Apply();
            CleanCache();
            Log.Info($"mods: {_zips.Count} in the folder, {_enabled.Count} on, {Loaded.Count} loaded");
        }
        catch (Exception e)
        {
            Log.Error("mods", e);
            _message = Tr("Something went wrong with the mods folder: see the log.");
        }
    }

    private static FileStream? _marker; // held open, so that another copy of the game doesn't take it for a crash
    private static string _marked = "";

    /// <summary>Notes which mods the next start turns off if the game dies now (CheckMarker). None: all went well.</summary>
    private static void Mark(params IEnumerable<Zip> mods)
    {
        var text = string.Join('\n', mods.Select(z => $"{z.Sha} {z.Name} {z.Version}"));
        if (text == _marked) return;
        _marked = text;
        if (text.Length == 0)
        {
            if (_marker == null) return; // it couldn't be made
            _marker.Dispose();
            _marker = null;
            File.Delete(Marker);
            return;
        }
        bool first = _marker == null;
        _marker ??= new FileStream(Marker, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0);
        _marker.SetLength(0);
        _marker.Write(Encoding.UTF8.GetBytes(text));
        if (first) _marker.Flush(true); // that takes a moment, and without it only a crash of the whole PC loses it
    }

    /// <summary>
    /// Content is about to put this file of a mod in the game, or (null) to use what it has put in: until Tried, a crash
    /// turns off the mod that brought it, or all that bring any.
    /// </summary>
    internal static void Trying(object? file) =>
        MarkIfPossible(Loaded.Where(z => _packs[z.Sha] is { Count: > 0 } p && (file == null || p.Has(file))));

    internal static void Tried() => MarkIfPossible([]);

    private static void MarkIfPossible(IEnumerable<Zip> mods)
    {
        try { Mark(mods); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // another copy of the game has it, say: go on without
    }

    /// <summary>A marker left behind means the game died while loading these mods: turn them off. False = load nothing now.</summary>
    private static bool CheckMarker()
    {
        if (!File.Exists(Marker)) return true;
        string text;
        try { text = File.ReadAllText(Marker); }
        catch (IOException)
        {
            // Still held open: another copy of the game is loading that mod right now.
            _message = Tr("Mods weren't loaded: another copy of the game was starting.");
            Log.Warn("mods: " + _message);
            return false;
        }
        var mods = text.Split('\n').Select(line => line.Split(' ', 2)).Where(m => m.Length == 2).ToList(); // SHA-256, then the name
        _crashed = mods.Count > 0 ? string.Join(", ", mods.Select(m => m[1])) : Tr("A mod");
        Log.Warn($"mods: the game stopped while loading {_crashed}: turned off");
        foreach (var m in mods) _enabled.Remove(m[0]);
        if (Save()) File.Delete(Marker);
        return true;
    }

    /// <summary>Loads what is on and drops what is off, as far as that goes without a restart.</summary>
    private static void Apply()
    {
        var before = Loaded.ToList();
        Loaded.RemoveAll(z => !z.Code && !_enabled.ContainsKey(z.Sha));
        foreach (var z in _zips.OrderBy(z => z.Name, StringComparer.Ordinal)) // the same order for everyone, whatever the zips are called
            // Another version that is still running has to go first.
            if (z.Problem.Length == 0 && On(z) && !_failed.ContainsKey(z.Sha) && !Loaded.Any(l => l.Name.Equals(z.Name, StringComparison.OrdinalIgnoreCase)))
                Load(z);
        foreach (var sha in _packs.Keys.Except(Loaded.Select(z => z.Sha)).ToList()) _packs.Remove(sha);
        if (before.SequenceEqual(Loaded)) return;
        var all = new ContentFiles.Pack();
        foreach (var z in SortedLoaded)
        {
            foreach (var e in _packs[z.Sha].Emotes) e.Key = $"{z.Name}/{e.File}";
            var taken = all.Merge(_packs[z.Sha]);
            _notes[z.Sha] = taken.Count == 0 ? "" : Trf($"another mod already replaces {string.Join(", ", taken.Take(3)) + (taken.Count > 3 ? "..." : "")}");
            if (taken.Count > 0) Log.Warn($"mods: {z.Name}: {_notes[z.Sha]}");
        }
        if (ModEmotes.Use(all.Emotes) is > 0 and var left) Log.Warn($"mods: too many emotes: {left} left out");
        _leftovers = !UseContent(all);
    }

    private static void Load(Zip z)
    {
        _current = z.Name;
        _newHooks.Clear();
        try
        {
            if (!_packs.ContainsKey(z.Sha)) _packs[z.Sha] = ReadContent(z);
            if (!z.Code) // no marker yet: so far its files are only read. Content puts them in the game (Trying)
            {
                Loaded.Add(z);
                Log.Info($"mods: {z.Name} {z.Version} loaded ({z.File}, {z.Sha}, no code)");
                return;
            }
            using var hold = Extract(z); // held open: nobody can swap the file between the check and the load
            try
            {
                Mark(z);
                Log.Info($"mods: loading {z.Name} {z.Version} ({z.File}, {z.Sha})");
                Hooks.Collect(); // its hooks go live in one step, once it's sure that it runs
                Start(hold.Name, z);
                if (!Hooks.GoLive()) throw new InvalidOperationException("its hooks can't go live");
            }
            finally { Mark(); } // doesn't run if the mod takes the game down
            Loaded.Add(z);
            Log.Info($"mods: {z.Name} {z.Version} loaded");
        }
        catch (Exception e)
        {
            _failed[z.Sha] = e is ModException ? e.Message : Tr("couldn't be loaded, see the log");
            Log.Error($"mods: {z.Name} {z.Version} not loaded", e);
            // Its DLL stays in memory, but nothing calls it any more.
            _callbacks.RemoveAll(c => c.Who == z.Name);
            Hooks.TurnOff(_newHooks);
        }
        _current = null;
    }

    private static ContentFiles.Pack ReadContent(Zip z)
    {
        using var s = Open(Path.Combine(_dir, z.File));
        if (Hash(s) != z.Sha) throw new ModException(Changed);
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        try { return ContentFiles.Read(zip, ReadCapped); }
        catch (ContentFiles.BadFile e) { throw new ModException(e.Message); }
    }

    private static void Start(string dll, Zip z)
    {
        uint old;
        SetThreadErrorMode(1, &old); // SEM_FAILCRITICALERRORS: no "Bad Image" message box over the game
        // LOAD_LIBRARY_SEARCH_SYSTEM32 only: neither the current directory nor PATH can supply its imports.
        var h = LoadLibraryExW(dll, 0, 0x800);
        int error = Marshal.GetLastPInvokeError();
        SetThreadErrorMode(old, null);
        if (h == 0)
            throw new ModException(error switch
            {
                193 => Tr("its DLL isn't a 64-bit Windows DLL"),
                126 => Tr("its DLL needs another DLL that isn't there"),
                _ => Trf($"Windows can't load its DLL (error {error})"),
            });
        if (!NativeLibrary.TryGetExport(h, "qcmod_init", out var init))
            throw new ModException(Tr("not a mod for this loader (no qcmod_init)"));
        int rc = ((delegate* unmanaged<QcModApi*, int>)init)(NewApi(Path.GetDirectoryName(dll)!, z));
        if (rc != 0) throw new ModException(Trf($"it reported error {rc}"));
    }

    /// <summary>Puts the mod's DLL in .cache\SHA-256\ unless it's there already, and opens it once it's checked.</summary>
    private static FileStream Extract(Zip z)
    {
        using var s = Open(Path.Combine(_dir, z.File));
        if (Hash(s) != z.Sha) throw new ModException(Changed);
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        var (manifest, dll) = Contents(zip);
        var code = ReadCapped(dll!, MaxDll); // only for a zip with one
        var wanted = SHA256.HashData(code);
        var dir = Path.Combine(_dir, ".cache", z.Sha);
        // Our own file names, never the zip's.
        var path = Path.Combine(dir, "mod.dll");
        if (File.Exists(path))
        {
            var there = Open(path);
            if (SHA256.HashData(there).AsSpan().SequenceEqual(wanted)) return there;
            there.Dispose();
            Log.Warn($"mods: {path} isn't what's in the zip: extracting it again");
        }
        var tmp = Path.Combine(_dir, ".cache", $"tmp-{Environment.ProcessId}");
        if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
        Directory.CreateDirectory(tmp);
        File.WriteAllBytes(Path.Combine(tmp, "manifest.json"), ReadCapped(manifest, MaxManifest));
        File.WriteAllBytes(Path.Combine(tmp, "mod.dll"), code);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.Move(tmp, dir);
        var file = Open(path);
        if (SHA256.HashData(file).AsSpan().SequenceEqual(wanted)) return file;
        file.Dispose();
        throw new ModException(Tr("its extracted DLL was changed by something else"));
    }

    /// <summary>Extracted copies of zips that are gone.</summary>
    private static void CleanCache()
    {
        var cache = new DirectoryInfo(Path.Combine(_dir, ".cache"));
        if (!cache.Exists) return;
        foreach (var d in cache.GetDirectories())
            if (!_zips.Any(z => z.Sha == d.Name))
                try { d.Delete(recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"mods: can't remove {d.FullName}: {e.Message}"); }
    }

    // ---------------------------------------------------------------- the folder

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private static string Hash(Stream s)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(s));
        s.Position = 0;
        return hash;
    }

    private static void Scan()
    {
        var zips = new DirectoryInfo(_dir).GetFiles("*.zip").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxZips).Select(f => Read(f.FullName)).ToList();
        // Of two zips of the same mod, the one that's on counts.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var z in zips.Where(z => z.Problem.Length == 0).OrderByDescending(On).ToList())
            if (!names.Add(z.Name)) z.Problem = Tr("another zip here is the same mod");
        bool changed = false;
        foreach (var (sha, file) in _enabled.ToList())
        {
            if (zips.Any(z => z.Problem.Length == 0 && z.Sha == sha || z.Busy && z.File == file)) continue;
            _enabled.Remove(sha);
            changed = true;
            Log.Warn($"mods: {file} is gone or has changed since it was turned on: off");
            if (zips.Find(z => z.File == file) is { } now) now.Note = Tr("the file has changed, so it's off again");
        }
        _zips = zips;
        if (changed) Save();
    }

    private static Zip Read(string path)
    {
        var z = new Zip { File = Path.GetFileName(path) };
        try
        {
            using var s = Open(path);
            if (s.Length > MaxZip) throw new ModException(Tr("larger than 64 MB"));
            z.Sha = Hash(s);
            using var zip = new ZipArchive(s, ZipArchiveMode.Read);
            var (manifest, dll) = Contents(zip);
            z.Code = dll != null;
            (z.Name, z.Version) = ParseManifest(ReadCapped(manifest, MaxManifest));
        }
        catch (ModException e) { z.Problem = e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { (z.Busy, z.Problem) = (true, "another program is using it, press Refresh"); Log.Warn($"mods: {z.File}: {e.Message}"); }
        catch (Exception e) { z.Problem = "not a readable zip file"; Log.Warn($"mods: {z.File}: {e.Message}"); }
        if (z.Problem.Length > 0) Log.Info($"mods: {z.File} can't be used: {z.Problem}");
        return z;
    }

    private static (ZipArchiveEntry manifest, ZipArchiveEntry? dll) Contents(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxEntries) throw new ModException(Trf($"more than {MaxEntries} files in it"));
        ZipArchiveEntry? manifest = null, dll = null;
        long total = 0;
        bool content = false;
        foreach (var e in zip.Entries)
        {
            var name = e.FullName.Replace('\\', '/');
            if (UnsafeName(name)) throw new ModException(Tr("unsafe file name in it"));
            if (e.Length is < 0 or > MaxTotal || (total += e.Length) > MaxTotal) throw new ModException(Tr("larger than 256 MB unpacked"));
            if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                manifest = manifest == null ? e : throw new ModException(Tr("several manifest.json"));
            else if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                if (dll != null) throw new ModException(Tr("several DLLs"));
                if (name.Contains('/') && !name.StartsWith("plugins/", StringComparison.OrdinalIgnoreCase))
                    throw new ModException(Tr("its DLL must be at the top or in plugins"));
                if (e.Length > MaxDll) throw new ModException(Tr("its DLL is larger than 64 MB"));
                dll = e;
            }
            else content |= ContentFiles.Kind(name) != null;
        }
        if (manifest == null) throw new ModException(Tr("no manifest.json"));
        if (dll == null && !content) throw new ModException(Tr("no DLL, and nothing in textures, models, sounds or emotes"));
        return (manifest, dll);
    }

    /// <summary>No such name is ever used as a path, but a zip that has one is up to no good.</summary>
    private static bool UnsafeName(string name) =>
        name.StartsWith('/') || name.Any(c => c is ':' or < ' ') || name.Split('/').Any(part =>
        {
            var stem = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            return part == ".." || stem is "CON" or "PRN" or "AUX" or "NUL" ||
                   stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsNumber(stem[3]);
        });

    /// <summary>The sizes in a zip can lie: count what comes out.</summary>
    private static byte[] ReadCapped(ZipArchiveEntry entry, long max)
    {
        using var s = entry.Open();
        var result = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = s.Read(buf)) > 0)
        {
            if (result.Length + n > max) throw new ModException(Trf($"{entry.Name} is too large"));
            result.Write(buf, 0, n);
        }
        return result.ToArray();
    }

    private static (string name, string version) ParseManifest(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(new MemoryStream(json)); // the stream overload accepts a byte order mark
            string Get(string key) => doc.RootElement.GetProperty(key).GetString() ?? "";
            string name = Get("name"), version = Get("version_number");
            // Thunderstore's own rules. They also keep both safe to show in the panel and to send.
            if (name.Length is 0 or > 128 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
                throw new ModException(Tr("bad name in manifest.json (letters, digits and _ only)"));
            var parts = version.Split('.');
            if (version.Length > MaxVersion || parts.Length != 3 || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)))
                throw new ModException(Tr("bad version_number in manifest.json (like 1.0.0)"));
            return (name, version);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new ModException(Tr("manifest.json can't be read, or has no name or version_number"));
        }
    }

    private static void ReadState()
    {
        if (!File.Exists(StateFile)) return;
        foreach (var line in File.ReadAllLines(StateFile))
            if (line.Length > 65 && line[64] == ' ') _enabled[line[..64]] = line[65..];
    }

    private static bool Save()
    {
        try
        {
            File.WriteAllLines(StateFile + ".tmp", _enabled.Select(e => $"{e.Key} {e.Value}"));
            File.Move(StateFile + ".tmp", StateFile, overwrite: true);
            _message = "";
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("mods: can't save", e);
            _message = Tr("Couldn't save which mods are on: see the log.");
            return false;
        }
    }

    // ---------------------------------------------------------------- the panel page

    /// <summary>The panel's Mods page: adds at most maxButtons buttons (3 or more) and returns the text above them.</summary>
    public static string Page(List<(string label, Action action)> items, int maxButtons)
    {
        if (Locked)
            return Tr("Mods can only be changed in the main menu, before a game.") + "\n" + (Loaded.Count == 0 ? Tr("This game runs without mods.")
                : Tr("In this game:") + string.Concat(Loaded.Select(z => $"\n{z.Name} {z.Version}")));
        int room = maxButtons - 2, pages = 1;
        if (_zips.Count > room)
        {
            room = Math.Max(1, room - 1);
            pages = (_zips.Count + room - 1) / room;
        }
        if (_page >= pages) _page = 0;
        var status = new StringBuilder(_zips.Count == 0
            ? Tr("No mods yet: put .zip mods in the mods folder, then press Refresh.")
            : Tr("A mod with code can do anything on your PC: only turn on mods you trust."));
        if (_crashed.Length > 0) status.Append('\n').Append(Trf($"{_crashed} crashed the game while loading, so it's off."));
        if (_message.Length > 0) status.Append('\n').Append(_message);
        if (RestartNeeded) status.Append('\n').Append(Tr("Restart the game to apply."));
        foreach (var z in _zips.Skip(_page * room).Take(room))
        {
            bool bad = z.Problem.Length > 0;
            var why = bad ? z.Problem : _failed.GetValueOrDefault(z.Sha, z.Note.Length > 0 ? z.Note : _notes.GetValueOrDefault(z.Sha, ""));
            var title = bad ? Cut(z.File, 24) : $"{Cut(z.Name, 20)} {z.Version}";
            if (why.Length > 0) status.Append($"\n{title}: {why}.");
            else if (!z.Code) status.Append('\n').Append(Trf($"{title} has no code, only pictures, models, sounds or emotes."));
            // An unusable one has nothing to turn on: its button looks at the folder again.
            items.Add(($"{(bad ? "[!]" : On(z) ? "[ON]" : "[OFF]")} {title}", bad ? Refresh : () => Toggle(z)));
        }
        if (pages > 1) items.Add((Trf($"More mods ({_page + 1}/{pages})"), () => _page++));
        items.Add((Tr("Open mods folder"), OpenFolder));
        items.Add((Tr("Refresh"), Refresh));
        return status.ToString();
    }

    private static bool RestartNeeded => _leftovers || Loaded.Any(z => !_enabled.ContainsKey(z.Sha)) ||
        _zips.Any(z => z.Problem.Length == 0 && On(z) && !_failed.ContainsKey(z.Sha) && !Loaded.Any(l => l.Sha == z.Sha));

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";

    private static void Toggle(Zip z)
    {
        if (Locked) return; // the screen can be a moment behind
        bool was = _enabled.Remove(z.Sha, out var file);
        if (!was) _enabled[z.Sha] = z.File;
        z.Note = "";
        if (Save())
        {
            Log.Info($"mods: {z.Name} {z.Version} turned {(was ? "off" : "on")}");
            if (!z.Code) _failed.Remove(z.Sha); // a DLL only gets one try
            _notes.Remove(z.Sha);
            Apply();
            Session.Net?.ModsChanged();
        }
        else if (was) _enabled[z.Sha] = file!;
        else _enabled.Remove(z.Sha);
    }

    private static void Refresh()
    {
        if (Locked) return;
        _message = "";
        try { Directory.CreateDirectory(_dir); Scan(); Apply(); Session.Net?.ModsChanged(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("mods: refresh", e);
            _message = Tr("Can't read the mods folder: see the log.");
        }
    }

    private static void OpenFolder()
    {
        // On its own thread: Explorer can take a while, and the shell wants an STA thread.
        var t = new Thread(() =>
        {
            try { Directory.CreateDirectory(_dir); ShellExecuteW(0, "explore", _dir, null, null, 1); }
            catch (Exception e) { Log.Error("mods: open folder", e); }
        }) { IsBackground = true, Name = "qcmp-explorer" };
        t.TrySetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>Control port.</summary>
    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteBoolean("mods_restart", RestartNeeded);
        w.WriteBoolean("mods_locked", Locked);
        w.WriteString("mods_crashed", _crashed);
        w.WriteStartArray("mods");
        foreach (var z in _zips)
        {
            w.WriteStartObject();
            w.WriteString("file", z.File);
            w.WriteString("name", z.Name);
            w.WriteString("version", z.Version);
            w.WriteBoolean("code", z.Code);
            w.WriteBoolean("on", z.Problem.Length == 0 && On(z));
            w.WriteBoolean("loaded", Loaded.Any(l => l.Sha == z.Sha));
            w.WriteString("problem", z.Problem.Length > 0 ? z.Problem : _failed.GetValueOrDefault(z.Sha, z.Note));
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
