using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Compression;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace QcmpSetup;

/// <summary>
/// QCMP-Setup.exe: installs, updates and uninstalls the Quadrillion Carrots multiplayer mod.
///   QCMP-Setup.exe                      a window (Window.cs) to install, update, repair or uninstall
///   QCMP-Setup.exe /uninstall           uninstall (what Windows' "Installed apps" runs)
///   /S                                  silent: no questions, no message boxes (exit code 0 = done)
///   /update                             with /S: install the newest version from GitHub (see Repository) if it's newer than this setup's
///   /releases=<url>                     where to look for it (tests: a server on this PC)
///   /fromgame=<folder>                  the mod's "Update now" started it: see RunFromGame (tests: else it is started without arguments in Releases.HandoverFolder)
///   /D=&lt;game folder&gt;                    the folder with Quadrillion_Carrots.exe (skips the Steam lookup)
///   /noregistry                         don't touch the "Installed apps" entry (tests)
///   /log=&lt;file&gt;                         write what happened to a file
/// Nothing of the game itself is changed: the mod is version.dll next to the exe plus the QCMP folder.
/// A version.dll that isn't ours is kept as version.dll.qcmp-backup and put back on uninstall.
/// </summary>
internal static unsafe class Program
{
    public const string AppId = "5152560";
    public const string ExeName = "Quadrillion_Carrots.exe";
    public const string Title = "Quadrillion Carrots Together";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\QCMP";
    private const string Manifest = @"QCMP\install-manifest.json";
    private const string DevManifest = @"QCMP\deploy-manifest.json"; // python harness/qc.py deploy
    // Player data the mod keeps in QCMP: never deleted by an uninstall.
    private static readonly string[] PlayerData = ["client-save", "qcmp-inventory", "qcmp-player-id.txt"];

    private static bool _silent, _noRegistry, _update;
    private static readonly StringBuilder LogText = new();
    private static string? _logPath;

    public static string Version =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>OWNER/NAME on GitHub of the project that made this setup, from the REPOSITORY file. Newer versions come only from there.</summary>
    public static string Repository => Encoding.UTF8.GetString(Resource("REPOSITORY")).Trim();

    /// <summary>Who changed the mod, if this setup is a fork's.</summary>
    public static string? Fork => Repository.Split('/')[0] is var owner && owner != Author ? owner : null;
    public static string Publisher => Fork is { } owner ? $"{Author}, fork by {owner}" : Author;
    private const string Author = "ImRyuma";

    [STAThread]
    private static int Main(string[] args)
    {
        bool uninstall = false;
        string? dir = null, fromGame = null;
        if (args.Length == 0 && Releases.HandoverFolder.Equals(Path.GetDirectoryName(Environment.ProcessPath), StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(Releases.HandoverFolder, Releases.HandoverNote))) fromGame = Releases.HandoverFolder;
        foreach (var a in args)
        {
            var l = a.ToLowerInvariant();
            if (l is "/s" or "-s" or "/silent") _silent = true;
            else if (l is "/uninstall" or "-uninstall" or "/u") uninstall = true;
            else if (l is "/noregistry") _noRegistry = true;
            else if (l is "/update") _update = true;
            else if (l.StartsWith("/releases=")) Release.GitHub.Url = a[10..].Trim('"');
            else if (l.StartsWith("/fromgame=")) fromGame = a[10..].Trim('"');
            else if (l.StartsWith("/d=")) dir = a[3..].Trim('"');
            else if (l.StartsWith("/log=")) _logPath = a[5..].Trim('"');
        }
        Lang.UseWindows();
        try
        {
            return fromGame != null ? RunFromGame(fromGame) : Run(uninstall, dir, args);
        }
        catch (Exception e)
        {
            return Fail(Explain(e));
        }
        finally
        {
            if (_logPath != null) try { File.AppendAllText(_logPath, LogText.ToString()); } catch { }
        }
    }

    /// <summary>What went wrong, for the player.</summary>
    public static string Explain(Exception e) => e switch
    {
        UnauthorizedAccessException => Trf($"Windows didn't let the setup write to the game folder ({e.Message}).\n\nRight-click QCMP-Setup.exe and choose \"Run as administrator\". If you already did, restart the PC and run the setup before opening the game."),
        DownloadFailed => Tr("The download failed. Check your internet connection and try again."),
        IOException => Trf($"A file is in use or can't be written: {e.Message}\n\nClose the game (and Steam's \"Verify files\", if running) and try again."),
        _ => Trf($"Something went wrong: {e}"),
    };

    private static int Run(bool uninstall, string? dir, string[] args)
    {
        Log($"QCMP setup {Version} of {Repository}, {(uninstall ? "uninstall" : "install")}, args: {string.Join(' ', args)}");
        if (args.Any(a => a.Equals("/find", StringComparison.OrdinalIgnoreCase)))
            return FindGame() is string found ? Done("game: " + found) : Fail("game not found"); // tests: the Steam lookup only
        var self = Environment.ProcessPath!;
        bool window = !_silent && !uninstall;
        dir ??= window && InstalledDir() is string there && File.Exists(Path.Combine(there, ExeName)) ? there
            : uninstall ? InstalledDir() ?? FindGame() : FindGame();
        if (dir != null && Directory.Exists(dir)) dir = RealCase(Path.GetFullPath(dir));

        // Running from the copy inside the game folder (Installed apps > Uninstall): work from a temporary copy,
        // so the QCMP folder can go.
        if (dir != null && self.StartsWith(Path.Combine(dir, "QCMP") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var tmp = Path.Combine(Path.GetTempPath(), $"QCMP-Setup-{Guid.NewGuid():N}.exe");
            File.Copy(self, tmp);
            var rest = args.Where(a => !a.StartsWith("/d=", StringComparison.OrdinalIgnoreCase)).Append($"/D={dir}").Append("/cleanup");
            var p = Process.Start(new ProcessStartInfo(tmp) { UseShellExecute = false, Arguments = string.Join(' ', rest.Select(Quote)) })!;
            if (_silent) { p.WaitForExit(); return p.ExitCode; }
            return 0;
        }
        int rc = window ? Window.Show(dir) : uninstall ? RunUninstall(dir) : RunInstall(dir);
        if (args.Any(a => a.Equals("/cleanup", StringComparison.OrdinalIgnoreCase))) DeleteLater(self);
        return rc;
    }

    private static int RunInstall(string? dir)
    {
        if (dir == null || !File.Exists(Path.Combine(dir, ExeName)))
            return Fail(dir == null ? "Quadrillion Carrots not found (pass /D=<game folder>)" : $"no {ExeName} in {dir}");
        if (!GameClosed(dir)) return Fail("Quadrillion Carrots is running: close it first");
        var package = Bundled();
        if (_update && Release.Look().GetAwaiter().GetResult() is { } newest && Releases.Newer(newest.Version, package.Version))
            package = Release.Download(newest, _ => { }).GetAwaiter().GetResult();
        Install(dir, package);
        return 0;
    }

    /// <summary>The mod's "Update now" (Updates.cs) fetched this setup, which is the newer version, and waits until its note is gone;
    /// then the game closes. Installs itself after that and starts the game again. The player only sees a message if that fails.</summary>
    private static int RunFromGame(string folder)
    {
        var note = Path.Combine(folder, Releases.HandoverNote);
        var said = File.ReadAllLines(note);
        var dir = said[1];
        _logPath ??= Path.Combine(dir, "QCMP", "logs", "update.log");
        Log($"QCMP setup {Version} of {Repository}, from the game in {dir}");
        try
        {
            using var game = Process.GetProcessById(int.Parse(said[0]));
            File.Delete(note);
            game.WaitForExit(120_000);
        }
        catch (Exception e) { Log("can't wait for the game: " + e.Message); } // closed already, or runs as an administrator
        File.Delete(note);
        if (!File.Exists(Path.Combine(dir, ExeName))) return Fail(Trf($"There's no {ExeName} in\n{dir}"));
        if (!GameClosed(dir)) return _silent ? Fail("Quadrillion Carrots is running: close it first") : Cancelled();
        if (InstalledVersion(dir) is { } there && !Releases.Newer(Version, there)) Log($"version {there} is there: nothing to update");
        else Install(dir, Bundled());
        if (!_silent) StartGame();
        DeleteLater(Environment.ProcessPath!, folder);
        return 0;
    }

    /// <summary>Through Steam, as the player does. Steam doesn't start a game that it thinks is running, and notices a moment late
    /// that it has closed.</summary>
    private static void StartGame()
    {
        static bool Running()
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\Apps\" + AppId);
            return k?.GetValue("Running") is int and not 0;
        }
        for (int i = 0; i < 60 && Running(); i++) Thread.Sleep(250);
        Log(Running() ? "Steam still has the game as running: trying all the same" : "starting the game through Steam");
        Process.Start(new ProcessStartInfo("steam://rungameid/" + AppId) { UseShellExecute = true })?.Dispose();
    }

    private static int RunUninstall(string? dir)
    {
        if (dir != null && !Directory.Exists(dir))
        {
            if (!_noRegistry) Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
            return Done("the game folder is gone, and the mod with it");
        }
        // Without the game, what it leaves behind (Steam only removes its own files) can still be cleaned up.
        if (dir == null || !File.Exists(Path.Combine(dir, ExeName)) && !File.Exists(Path.Combine(dir, Manifest)))
            return Fail(dir == null ? Tr("The game wasn't found. Choose the folder with Quadrillion_Carrots.exe.") : Trf($"There's no {ExeName} in\n{dir}"));
        if (!_silent && !AskUninstall(0, dir) || !GameClosed(dir)) return _silent ? Fail("Quadrillion Carrots is running: close it first") : Cancelled();
        var said = Uninstall(dir);
        if (!_silent) Ask(0, said, MB_OK | MB_ICONINFORMATION);
        return 0;
    }

    public static bool AskUninstall(nint owner, string dir) =>
        Ask(owner, Trf($"Remove {Title} from\n{dir}?\n\nThe game and your saves are not touched."), MB_OKCANCEL | MB_ICONQUESTION) == IDOK;

    /// <summary>Asks to close the game while it runs from this folder (silent: only looks).</summary>
    public static bool GameClosed(string dir, nint owner = 0)
    {
        bool Here(Process p)
        {
            try { return p.MainModule is not { } m || Path.GetFullPath(m.FileName).Equals(Path.GetFullPath(Path.Combine(dir, ExeName)), StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return !p.HasExited; } // Windows won't tell: better to ask once too often
        }
        while (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)).Any(Here))
            if (_silent || Ask(owner, Tr("Quadrillion Carrots is running. Close the game, then press Retry."), MB_RETRYCANCEL | MB_ICONWARNING) != IDRETRY)
                return false;
        return true;
    }

    /// <summary>The version of the mod in this folder; null when it isn't there, "" when it's unknown. The file itself knows best:
    /// another version, also another project's, may have been unpacked by hand over what the setup installed.</summary>
    public static string? InstalledVersion(string dir)
    {
        var dll = Path.Combine(dir, "QCMP", "qcmp.dll");
        return File.Exists(dll) ? VersionIn(dll) ?? LoadManifest(dir).Version : null;
    }

    /// <summary>The version that Windows shows in a dll's properties. Found by hand, as .NET's own way loads version.dll, and would
    /// take one that lies next to the setup.</summary>
    private static string? VersionIn(string dll)
    {
        try
        {
            var bytes = File.ReadAllBytes(dll).AsSpan();
            var name = Encoding.Unicode.GetBytes("ProductVersion\0");
            int at = bytes.IndexOf(name);
            if (at < 0) return null;
            var value = Encoding.Unicode.GetString(bytes.Slice(at + name.Length, 64)).TrimStart('\0').Split('\0')[0];
            return System.Version.TryParse(value, out _) ? value : null;
        }
        catch (Exception e) { Log($"no version in {dll}: {e.Message}"); return null; }
    }

    /// <summary>The version inside this setup: works without internet.</summary>
    public static Package Bundled() => new(Version, Resource("QCMP-mod.zip"), Build);

    /// <summary>The build of the game that the version in this setup is for: the mod's own Names.cs reads it in the same place.</summary>
    public static uint Build => Convert.ToUInt32(Encoding.UTF8.GetString(Resource("names.txt")).Split('\n').First(l => l.StartsWith("b "))[2..].Trim(), 16);

    /// <summary>The build of the game in this folder, as the mod looks at it when it starts (Il2Cpp.BuildStamp): when it was made. 0 = can't tell.</summary>
    public static uint GameBuild(string dir)
    {
        try
        {
            using var r = new BinaryReader(File.OpenRead(Path.Combine(dir, "GameAssembly.dll")));
            r.BaseStream.Position = 0x3C;
            r.BaseStream.Position = r.ReadInt32() + 8L;
            return r.ReadUInt32();
        }
        catch (Exception e) { Log("can't tell the game's build: " + e.Message); return 0; }
    }

    /// <summary>In any other build of the game the mod stays off (Mod.Boot).</summary>
    public static bool Fits(string dir, uint build) => build == 0 || GameBuild(dir) is var game && (game == 0 || game == build);

    // ---------------------------------------------------------------- install

    public static void Install(string dir, Package package)
    {
        Log("game folder: " + dir);
        RemoveOldFiles(dir);
        var self = Environment.ProcessPath!;
        var m = LoadManifest(dir);
        var qdir = Path.Combine(dir, "QCMP");
        Directory.CreateDirectory(qdir);

        void Place(string rel, byte[] data)
        {
            var path = Path.Combine(dir, rel);
            // version.dll is a name other mods use as well: only what's in the file says whose it is now. The QCMP folder is ours.
            if (rel == "version.dll" && File.Exists(path) && !LooksLikeOurProxy(path))
            {
                var bak = rel + ".qcmp-backup";
                for (int i = 2; File.Exists(Path.Combine(dir, bak)); i++) bak = $"{rel}.qcmp-backup{i}";
                File.Copy(path, Path.Combine(dir, bak));
                m.Backups[rel] = bak;
                SaveManifest(dir, m); // before anything is overwritten
                Log($"kept the existing {rel} as {bak}");
            }
            else if (!m.Backups.ContainsKey(rel)) m.Created.Add(rel);
            WriteAtomic(path, data);
            Log("installed " + rel);
        }

        string template = "";
        using (var zip = new ZipArchive(new MemoryStream(package.Zip)))
            foreach (var e in zip.Entries)
            {
                var rel = e.FullName == "QCMP-INSTALL.txt" ? @"QCMP\README.txt" : e.FullName.Replace('/', '\\');
                if (rel.EndsWith('\\')) continue;
                if (rel != "version.dll" && !rel.StartsWith(@"QCMP\") || !StaysInside(rel))
                    throw new InvalidDataException("unexpected file in the mod: " + e.FullName);
                using var from = e.Open();
                var data = new MemoryStream();
                from.CopyTo(data);
                if (rel == @"QCMP\qcmp.ini") template = Encoding.UTF8.GetString(data.ToArray());
                else Place(rel, data.ToArray());
            }

        // Settings: a new file, the player's own file as it is, or an old-format one upgraded (keeping their choices).
        var ini = Path.Combine(qdir, "qcmp.ini");
        if (!File.Exists(ini))
        {
            WriteAtomic(ini, Encoding.UTF8.GetBytes(template));
            m.Created.Add(@"QCMP\qcmp.ini");
            Log("installed QCMP\\qcmp.ini");
        }
        else
        {
            m.Created.Add(@"QCMP\qcmp.ini");
            var old = File.ReadAllText(ini);
            var upgraded = UpgradeIni(old, template);
            if (upgraded != old)
            {
                File.Copy(ini, ini + ".old", overwrite: true);
                m.Created.Add(@"QCMP\qcmp.ini.old");
                WriteAtomic(ini, Encoding.UTF8.GetBytes(upgraded));
                Log("upgraded QCMP\\qcmp.ini (old one in qcmp.ini.old)");
            }
            else Log("kept QCMP\\qcmp.ini");
        }

        // A copy of the setup for uninstalling later.
        var setupCopy = Path.Combine(qdir, "QCMP-Setup.exe");
        if (!string.Equals(Path.GetFullPath(self), setupCopy, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Copy(self, setupCopy, overwrite: true); }
            catch (IOException e) when (File.Exists(setupCopy)) { Log("kept the old QCMP-Setup.exe (in use): " + e.Message); }
            m.Created.Add(@"QCMP\QCMP-Setup.exe");
        }
        m.Version = package.Version;
        SaveManifest(dir, m);
        if (!_noRegistry) Register(dir, setupCopy, package.Version);
        Log("installed " + package.Version);
        if (!Fits(dir, package.Build)) Log($"it is for build {package.Build:x8} of the game, and this is {GameBuild(dir):x8}: the mod will stay off");
    }

    // ---------------------------------------------------------------- uninstall

    /// <summary>Gives what to tell the player.</summary>
    public static string Uninstall(string dir)
    {
        Log("game folder: " + dir);
        RemoveOldFiles(dir);
        var m = LoadManifest(dir);
        var proxy = Path.Combine(dir, "version.dll");
        bool othersProxy = File.Exists(proxy) && !LooksLikeOurProxy(proxy);
        if (othersProxy) Log("version.dll is another mod's now: left alone");
        foreach (var (rel, bak) in m.Backups)
        {
            if (rel == "version.dll" && othersProxy) continue;
            var src = Path.Combine(dir, bak);
            if (!File.Exists(src)) continue;
            File.Move(src, Path.Combine(dir, rel), overwrite: true);
            Log($"put back the original {rel}");
        }
        foreach (var rel in m.Created.Where(r => !m.Backups.ContainsKey(r) && r != "version.dll" && !r.EndsWith("QCMP-Setup.exe", StringComparison.OrdinalIgnoreCase)))
            Delete(Path.Combine(dir, rel));
        // Without a manifest (copied by hand), remove the mod's own files.
        Delete(Path.Combine(dir, @"QCMP\qcmp.dll"));
        if (!m.Backups.ContainsKey("version.dll") && !othersProxy) Delete(proxy);
        var qdir = Path.Combine(dir, "QCMP");
        foreach (var f in new[] { "qcmp.ini", "qcmp.ini.old", "README.txt", "boot.log", "install-manifest.json", "deploy-manifest.json" })
            Delete(Path.Combine(qdir, f));
        var setupCopy = Path.Combine(qdir, "QCMP-Setup.exe");
        bool setupLater = false;
        try { Delete(setupCopy); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It started this uninstall and is still waiting for it: it goes a moment after it exits.
            setupLater = true;
            Log("QCMP-Setup.exe still running: removing it once it exits");
        }
        if (Directory.Exists(Path.Combine(qdir, "logs"))) { Directory.Delete(Path.Combine(qdir, "logs"), recursive: true); Log("removed QCMP\\logs"); }
        var mods = Path.Combine(qdir, "mods");
        if (Directory.Exists(Path.Combine(mods, ".cache"))) Directory.Delete(Path.Combine(mods, ".cache"), recursive: true);
        foreach (var f in new[] { "enabled.txt", "enabled.txt.tmp", ".loading" }) Delete(Path.Combine(mods, f));
        if (Directory.Exists(mods) && !Directory.EnumerateFileSystemEntries(mods).Any()) Directory.Delete(mods);
        bool kept = Directory.Exists(qdir) && Directory.EnumerateFileSystemEntries(qdir).Any(e => !setupLater || !e.Equals(setupCopy, StringComparison.OrdinalIgnoreCase));
        if (setupLater) DeleteLater(setupCopy, kept ? null : qdir);
        else if (Directory.Exists(qdir) && !kept) Directory.Delete(qdir);
        if (!_noRegistry) Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        Log("uninstalled" + (kept ? "; kept player data in QCMP" : ""));
        return Trf($"{Title} is removed.") + (kept
            ? "\n\n" + Tr("The QCMP folder still holds your multiplayer data (friends' worlds you played in, your player id, the mods you put in QCMP\\mods); delete it if you don't need it.")
            : "");
    }

    /// <summary>Our proxy exports qcmp's loader string; another mod's version.dll won't have it.</summary>
    private static bool LooksLikeOurProxy(string path)
    {
        if (!File.Exists(path)) return false;
        var bytes = File.ReadAllBytes(path);
        var needle = Encoding.Unicode.GetBytes("qcmp.dll");
        return bytes.AsSpan().IndexOf(needle) >= 0 || bytes.AsSpan().IndexOf("qcmp_init"u8) >= 0;
    }

    private static void Delete(string path)
    {
        if (!File.Exists(path)) return;
        File.Delete(path);
        Log("removed " + path);
    }

    // ---------------------------------------------------------------- manifest

    private sealed class InstallManifest
    {
        public string Version = "";
        public readonly HashSet<string> Created = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Backups = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>A path that can't lead out of the game folder. Windows drops dots and spaces at the end of a name, so ".. " is "..".</summary>
    private static bool StaysInside(string rel) =>
        rel.IndexOfAny(['/', ':']) < 0 && rel.Split('\\').All(p => p.Length > 0 && p[^1] is not ('.' or ' '));

    /// <summary>One of the places where the setup and the deploy script put files: QCMP, version.dll and its backups, steam_appid.txt.</summary>
    private static bool InOurPlace(string rel) => StaysInside(rel) && (rel.Contains('\\')
        ? rel.StartsWith(@"QCMP\", StringComparison.OrdinalIgnoreCase)
        : rel is "version.dll" or "steam_appid.txt" || rel.StartsWith("version.dll.qcmp-backup", StringComparison.Ordinal));

    private static InstallManifest LoadManifest(string dir)
    {
        var m = new InstallManifest();
        // Our own manifest, plus one left by the developers' deploy script (its backups are ours to put back).
        foreach (var rel in new[] { Manifest, DevManifest })
        {
            var path = Path.Combine(dir, rel);
            if (!File.Exists(path)) continue;
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                if (j["version"] is JsonNode v) m.Version = v.GetValue<string>();
                // These files get moved and deleted: nothing outside of what the setup and the deploy script put there.
                bool Ours(string file)
                {
                    if (InOurPlace(file)) return true;
                    Log($"{rel}: ignoring '{file}'");
                    return false;
                }
                if (j["created"] is JsonArray created)
                    foreach (var c in created) if (c!.GetValue<string>() is var file && Ours(file)) m.Created.Add(file);
                if (j["backups"] is JsonObject backups)
                    foreach (var (k, b) in backups) if (b!.GetValue<string>() is var bak && Ours(k) && Ours(bak)) m.Backups[k] = bak;
            }
            catch (Exception e) { Log($"ignoring a broken {rel}: {e.Message}"); }
        }
        return m;
    }

    private static void SaveManifest(string dir, InstallManifest m)
    {
        var created = new JsonArray();
        foreach (var c in m.Created.Where(c => !m.Backups.ContainsKey(c)).Order()) created.Add((JsonNode?)JsonValue.Create(c));
        var backups = new JsonObject();
        foreach (var (k, b) in m.Backups) backups[k] = b;
        var j = new JsonObject { ["version"] = m.Version, ["created"] = created, ["backups"] = backups };
        WriteAtomic(Path.Combine(dir, Manifest), Encoding.UTF8.GetBytes(j.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
        Delete(Path.Combine(dir, DevManifest)); // merged into ours
    }

    // ---------------------------------------------------------------- settings upgrade (same rules as qc.py deploy)

    private static readonly string[] IniKeys = ["role", "host", "port", "name", "control_port", "join", "save_dir"];

    private static Dictionary<string, string> ParseIni(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';' or '[' || !line.Contains('=')) continue;
            var eq = line.IndexOf('=');
            d[line[..eq].Trim().ToLowerInvariant()] = line[(eq + 1)..].Trim();
        }
        return d;
    }

    /// <summary>Settings from before Steam multiplayer (role = off, name = Player hid the panel and the Steam name):
    /// rewrite from the current template, keeping what the player chose. Anything else is the player's: kept.</summary>
    internal static string UpgradeIni(string old, string template)
    {
        if (!old.Contains("# role: off | host | client")) return old;
        var keep = ParseIni(old);
        if (keep.TryGetValue("role", out var role) && role.Equals("off", StringComparison.OrdinalIgnoreCase)) keep.Remove("role");
        if (keep.TryGetValue("name", out var name) && name == "Player") keep.Remove("name");
        var nl = template.Contains("\r\n") ? "\r\n" : "\n";
        var lines = new List<string>();
        foreach (var raw in template.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw;
            var s = raw.Trim();
            if (s.Contains('='))
            {
                var key = s.TrimStart('#').Split('=')[0].Trim().ToLowerInvariant();
                if (IniKeys.Contains(key) && keep.TryGetValue(key, out var v) && (!s.StartsWith('#') || key == "save_dir"))
                    line = $"{key} = {v}";
            }
            lines.Add(line);
        }
        return string.Join(nl, lines).TrimEnd() + nl;
    }

    // ---------------------------------------------------------------- finding the game

    private static string? InstalledDir()
    {
        using var k = Registry.CurrentUser.OpenSubKey(UninstallKey);
        return k?.GetValue("InstallLocation") as string;
    }

    /// <summary>Steam's library folders (libraryfolders.vdf) and the game's app manifest.</summary>
    private static string? FindGame()
    {
        var roots = new List<string>();
        foreach (var (hive, key, value) in new[] {
                     (Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                     (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
                     (Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath") })
        {
            try
            {
                using var k = hive.OpenSubKey(key);
                if (k?.GetValue(value) is string p && p.Length > 0) roots.Add(Path.GetFullPath(p.Replace('/', '\\')));
            }
            catch (Exception) { }
        }
        roots.Add(@"C:\Program Files (x86)\Steam");
        var libraries = new List<string>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            libraries.Add(root);
            var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            foreach (var line in File.ReadAllLines(vdf))
            {
                var parts = line.Split('"', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.Length > 0).ToArray();
                if (parts.Length == 2 && parts[0].Equals("path", StringComparison.OrdinalIgnoreCase))
                    libraries.Add(parts[1].Replace(@"\\", @"\"));
            }
        }
        foreach (var lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var acf = Path.Combine(lib, "steamapps", $"appmanifest_{AppId}.acf");
            string folder = "Quadrillion Carrots";
            if (File.Exists(acf))
                foreach (var line in File.ReadAllLines(acf))
                {
                    var parts = line.Split('"', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.Length > 0).ToArray();
                    if (parts.Length == 2 && parts[0].Equals("installdir", StringComparison.OrdinalIgnoreCase)) folder = parts[1];
                }
            var dir = Path.Combine(lib, "steamapps", "common", folder);
            if (File.Exists(Path.Combine(dir, ExeName))) { Log("found the game through Steam: " + dir); return dir; }
        }
        return null;
    }

    // ---------------------------------------------------------------- registry, files

    private static void Register(string dir, string setup, string version)
    {
        using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
        k.SetValue("DisplayName", Title);
        k.SetValue("DisplayVersion", version);
        k.SetValue("Publisher", Publisher);
        k.SetValue("InstallLocation", dir);
        k.SetValue("DisplayIcon", setup);
        k.SetValue("UninstallString", $"\"{setup}\" /uninstall");
        k.SetValue("QuietUninstallString", $"\"{setup}\" /uninstall /S");
        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        k.SetValue("EstimatedSize", (int)(new FileInfo(setup).Length / 1024 + 4096), RegistryValueKind.DWord);
        Log("registered in Installed apps");
    }

    public static byte[] Resource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException("setup is missing " + name);
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static void WriteAtomic(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".qcmp-new";
        File.WriteAllBytes(tmp, data);
        if (File.Exists(path)) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        try { File.Move(tmp, path, overwrite: true); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException && File.Exists(path))
        {
            // A program still has the old file loaded (the game's crash handler loads version.dll too and can outlive the
            // game). Windows won't replace a loaded dll, not even for an administrator, but it can be renamed.
            var old = $"{path}.{DateTime.Now.Ticks:x}{OldSuffix}";
            try { File.Move(path, old); }
            catch (Exception) { try { File.Delete(tmp); } catch (Exception) { } throw e; }
            try { File.Move(tmp, path); }
            catch (Exception) { File.Move(old, path); throw; }
            Log($"{Path.GetFileName(path)} was in use: the old one is now {Path.GetFileName(old)}");
        }
    }

    private const string OldSuffix = ".qcmp-old";

    /// <summary>Old files that were in use when they were replaced: gone as soon as nothing uses them any more. And what a zip
    /// unpacked by hand leaves next to the game: the setup has it as QCMP\README.txt.</summary>
    private static void RemoveOldFiles(string dir)
    {
        foreach (var d in new[] { dir, Path.Combine(dir, "QCMP") })
            if (Directory.Exists(d))
                foreach (var f in Directory.GetFiles(d, "*" + OldSuffix).Append(Path.Combine(d, "QCMP-INSTALL.txt")))
                    try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("still in use: " + f); }
    }

    private static void DeleteLater(string path, string? emptyDir = null)
    {
        try
        {
            var rd = emptyDir != null ? $" & rmdir \"{emptyDir}\"" : "";
            // With their full paths: a cmd.exe lying next to the setup would be started before the one of Windows.
            var system = Environment.SystemDirectory;
            Process.Start(new ProcessStartInfo(Path.Combine(system, "cmd.exe"), $"/c {Path.Combine(system, "ping.exe")} 127.0.0.1 -n 3 >nul & del /f /q \"{path}\"{rd}")
                { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Exception) { }
    }

    /// <summary>The path as the file system spells it (Steam's registry value is all lower case).</summary>
    private static string RealCase(string path)
    {
        try
        {
            var parts = path.TrimEnd('\\').Split('\\');
            var cur = parts[0].ToUpperInvariant() + "\\";
            foreach (var part in parts.Skip(1))
            {
                var match = new DirectoryInfo(cur).GetDirectories(part).FirstOrDefault();
                cur = Path.Combine(cur, match?.Name ?? part);
            }
            return cur;
        }
        catch (Exception) { return path; }
    }

    private static string Quote(string a) => a.Contains(' ') ? $"\"{a}\"" : a;

    // ---------------------------------------------------------------- UI

    public static void Log(string msg) { lock (LogText) LogText.AppendLine($"{DateTime.Now:HH:mm:ss} {msg}"); }

    private static int Fail(string msg)
    {
        Log("ERROR: " + msg);
        if (!_silent) Ask(0, msg, MB_OK | MB_ICONERROR);
        return 1;
    }

    private static int Done(string msg)
    {
        Log(msg);
        return 0;
    }

    private static int Cancelled()
    {
        Log("cancelled");
        return 2;
    }

    public const uint MB_OK = 0, MB_OKCANCEL = 1, MB_RETRYCANCEL = 5,
        MB_ICONERROR = 0x10, MB_ICONQUESTION = 0x20, MB_ICONWARNING = 0x30, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000;
    private const int IDOK = 1, IDRETRY = 4;

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(nint hwnd, string text, string caption, uint type);

    public static int Ask(nint owner, string text, uint type) => MessageBoxW(owner, text, Title, type | MB_SETFOREGROUND);
}
