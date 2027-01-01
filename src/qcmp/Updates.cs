using System.Diagnostics;

namespace Qcmp;

/// <summary>
/// "Update now" on the Multiplayer screen: asks GitHub whether this mod has a newer version, fetches its setup (Releases.cs
/// checks it), and has the setup install it once the game has closed. Only GitHub's answer counts, never what another player's
/// PC says of versions. Menu.cs shows it. No game calls here: harness/updatecheck runs it without the game.
/// </summary>
internal static class Updates
{
    public enum Step { NotLooked, Looking, NoAnswer, Newest, Newer, Downloading, NoDownload, Ready, Starting, NotStarted, Close }

    public static Step Now { get; private set; }
    /// <summary>The newest there is, once it's known.</summary>
    public static string Version => _found?.Version ?? "";
    public static float Progress { get; private set; }

    private static Releases _releases = null!;
    private static string _mine = "", _game = "";
    private static bool _looked;
    private static Releases.Found? _found;
    private static byte[] _setup = [];
    private static Task<Releases.Found?>? _looking;
    private static Task<byte[]>? _downloading;
    private static Task<bool>? _starting;
    private static CancellationTokenSource _stop = new();

    // Tests have their own.
    private static string _folder = Releases.HandoverFolder;
    private static Action<string> _start = StartWithWindows;
    private static int _patienceMs = 30_000;

    public static void Init(string repository, string version, string gameFolder)
    {
        _releases = new(repository, "QCMP", version, s => Log.Info("update: " + s));
        (_mine, _game) = (version, gameFolder);
    }

    /// <summary>Another server, on this PC only, another folder, and what to do instead of starting the setup.</summary>
    public static void Test(string url, string folder, Action<string> start, int patienceMs = 30_000)
    {
        (_releases.Url, _folder, _start, _patienceMs) = (url, folder, start, patienceMs);
        (Now, _found) = (Step.NotLooked, null);
    }

    /// <summary>By itself, when the player opens the screen for the first time: GitHub gets to know this PC's IP address, and the
    /// version of the mod. Once per start of the game, and not at all with update_check = 0.</summary>
    public static void LookOnce()
    {
        if (!_looked) Look();
    }

    public static void Look()
    {
        if (Now is not (Step.NotLooked or Step.NoAnswer or Step.Newest)) return;
        _looked = true;
        Now = Step.Looking;
        _looking = Task.Run(() => _releases.Look(Releases.SetupName));
    }

    /// <summary>The player pressed "Update now".</summary>
    public static void Get()
    {
        if (Now is not (Step.Newer or Step.NoDownload or Step.NotStarted) || _found is not { } found) return;
        Now = Step.Downloading;
        Progress = 0;
        _stop = new();
        var stop = _stop.Token;
        _downloading = Task.Run(() => _releases.Download(found, p => Progress = p, stop), stop);
    }

    public static void Cancel()
    {
        if (Now is not (Step.Downloading or Step.Ready)) return;
        _stop.Cancel();
        _setup = [];
        Now = Step.Newer;
    }

    /// <summary>Goes on with what is done by now. mayClose: the player's world is saved, and nobody has to be asked any more.
    /// True, once: the setup waits for the game to close.</summary>
    public static bool Tick(bool mayClose)
    {
        switch (Now)
        {
            case Step.Looking when _looking!.IsCompleted:
                _found = _looking.Result;
                Now = _found == null ? Step.NoAnswer : Releases.Newer(_found.Version, _mine) ? Step.Newer : Step.Newest;
                break;
            case Step.Downloading when _downloading!.IsCompletedSuccessfully:
                _setup = _downloading.Result;
                Now = Step.Ready;
                break;
            case Step.Downloading when _downloading!.IsCompleted:
                Log.Warn($"update: download failed: {_downloading.Exception?.InnerException?.Message}");
                Now = Step.NoDownload;
                break;
            case Step.Ready when mayClose:
                Now = Step.Starting;
                var (setup, sha) = (_setup, _found!.Sha256);
                _setup = [];
                _starting = Task.Run(() => HandOver(setup, sha));
                break;
            case Step.Starting when _starting!.IsCompleted:
                Now = _starting.Result ? Step.Close : Step.NotStarted;
                return Now == Step.Close;
        }
        return false;
    }

    /// <summary>Starts the setup, and waits until it has read the note: from then on it waits for the game to close.</summary>
    private static bool HandOver(byte[] setup, string sha256)
    {
        try
        {
            Directory.CreateDirectory(_folder);
            string exe = Path.Combine(_folder, Releases.SetupName), note = Path.Combine(_folder, Releases.HandoverNote);
            File.WriteAllBytes(exe, setup);
            // What starts is what was checked: nobody can write to the file while this is open.
            using var held = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Releases.Matches(held, sha256)) throw new InvalidDataException("the setup was changed");
            File.WriteAllLines(note, [Environment.ProcessId.ToString(), _game]);
            _start(exe);
            for (var t = Stopwatch.StartNew(); File.Exists(note); Thread.Sleep(50))
                if (t.ElapsedMilliseconds > _patienceMs)
                {
                    File.Delete(note); // or it would go on if it did start later
                    throw new TimeoutException("the setup didn't answer");
                }
            Log.Info($"update: the setup of version {Version} waits for the game to close");
            return true;
        }
        catch (Exception e) { Log.Error("update: can't start the setup", e); return false; }
    }

    /// <summary>Steam counts every program that a game starts as part of it. A setup started the usual way would keep the game
    /// "running", and Steam wouldn't start it again. So Explorer starts it, which takes no more than a file's name.</summary>
    public static void StartWithWindows(string exe) =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{exe}\"")
            { UseShellExecute = false })?.Dispose();
}
