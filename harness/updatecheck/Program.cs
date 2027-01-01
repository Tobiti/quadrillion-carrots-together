// Checks "Update now" (Updates.cs, Releases.cs) against a server on this PC. Needs neither the game nor the internet:
//   dotnet run -c Release --project harness/updatecheck
//   dotnet run -c Release --project harness/updatecheck -- QCMP-Setup.exe VERSION GAMEFOLDER LOG
// With a setup it plays the game's part once, for `qc.py test setupgame`: it fetches that setup, hands over to it and quits.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Qcmp;
using Step = Qcmp.Updates.Step;

const string Repository = "Tobiti/quadrillion-carrots-together", Mine = "1.0.2.4";
int bad = 0;
void Check(bool ok, string what) { if (!ok) bad++; Console.WriteLine((ok ? "ok   " : "FAIL ") + what); }

var folder = Path.Combine(Path.GetTempPath(), $"qcmp-update-{Environment.ProcessId}");
string exe = Path.Combine(folder, Releases.SetupName), note = Path.Combine(folder, Releases.HandoverNote);

// The step that it comes to from here, as Menu.cs calls it while the game runs.
Step Until(bool mayClose = false, int ms = 15_000)
{
    var from = Updates.Now;
    for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < ms; Thread.Sleep(5))
    {
        Updates.Tick(mayClose);
        if (Updates.Now != from && Updates.Now is not (Step.Looking or Step.Downloading or Step.Starting)) break;
    }
    return Updates.Now;
}

if (args.Length == 4)
{
    using var real = new Server(File.ReadAllBytes(args[0]), args[1]);
    Updates.Init(Repository, "0.9", args[2]);
    Updates.Test(real.Latest, folder, at => Process.Start(at, ["/S", "/noregistry", $"/fromgame={folder}", $"/log={args[3]}"]));
    Updates.Look();
    Check(Until() == Step.Newer, $"version {Updates.Version} is there");
    Updates.Get();
    Check(Until() == Step.Ready, "fetched");
    Check(Until(mayClose: true) == Step.Close, "the setup waits for this process to end");
    return bad;
}

// ---------------------------------------------------------------- whose files, and from where

var ours = new Releases(Repository, "QCMP", Mine, _ => { });
const string Files = $"https://github.com/{Repository}/releases/download/v1.0.2.5/QCMP-Setup.exe";
Check(ours.Ours(new(Files)), "a file of this project's releases");
foreach (var other in new[] { "https://github.com/ImRyuma/quadrillion-carrots-together/releases/download/v1.0.2.5/QCMP-Setup.exe", Files.Replace("https", "http"),
             Files.Replace("/v1.0.2.5", "/../../../../someone/else/releases/download/v1"), Files.Replace("/v1.0.2.5", "/%2e%2e/%2e%2e/%2e%2e/%2e%2e/someone/else"),
             Files.Replace("github.com", "github.com.example.com"), "http://127.0.0.1/QCMP-Setup.exe", "file:///C:/QCMP-Setup.exe" })
    Check(!ours.Ours(new(other)), $"not one: {other}");
foreach (var good in new[] { "https://api.github.com/x", Files, "https://release-assets.githubusercontent.com/x?y=z", "https://objects.githubusercontent.com/x" })
    Check(ours.Allowed(new(good)), $"GitHub: {good}");
foreach (var other in new[] { "http://github.com/x", "https://githubusercontent.com.example.com/x", "https://notgithubusercontent.com/x", "https://github.com:8443/x",
             "https://github.com@example.com/x", "https://gist.github.com/x", "http://127.0.0.1/x", "ftp://github.com/x", "file:///C:/x" })
    Check(!ours.Allowed(new(other)), $"not GitHub: {other}");

// ---------------------------------------------------------------- what GitHub says

var setup = RandomNumberGenerator.GetBytes(3_000_000);
Updates.Init(Repository, Mine, @"C:\Games\Quadrillion Carrots");
int started = 0;
void Use(string url, Action<string>? start = null, int patienceMs = 5000) =>
    Updates.Test(url, folder, at => { started++; (start ?? (_ => File.Delete(note)))(at); }, patienceMs);

foreach (var (there, want) in new[] { ("1.0.2.5", Step.Newer), ("1.0.2.10", Step.Newer), ("1.0.3", Step.Newer), ("1.0.2.4", Step.Newest), ("1.0.2.4.0", Step.NoAnswer),
             ("1.0.2.3", Step.Newest), ("1.0.2", Step.Newest), ("0.9.9.9", Step.Newest), ("2.0-beta", Step.NoAnswer) })
{
    using var hub = new Server(setup, there);
    Use(hub.Latest);
    Updates.Look();
    Check(Until() == want, $"{Mine}, and {there} on GitHub: {Updates.Now}");
    if (want == Step.Newer) continue;
    Updates.Get();
    Check(Updates.Now == want && !hub.Asked.Contains("/file"), "and nothing can be fetched");
}
foreach (var (page, build) in new[] { ("For build 27552034 of the game (2026-12-20, 6b280839).", 0x6b280839u), ("The end of the game (at last)\r\n\r\nFor build 1 of the game (2027-01-02, FFFFFFFF).\r\n", uint.MaxValue),
             ("", 0u), ("the end of the game (at last)", 0u), (" of the game (", 0u), (" of the game ()", 0u), ("For build 1 of the game (2026-12-20, 6b28083x).", 0u) })
    Check(Releases.BuildIn(page) == build, $"for the game's build {build:x8}: {page.Trim()}");
foreach (var (what, status, list, want) in new (string, int, string, Step)[]
         {
             ("no release yet", 404, "{\"message\": \"Not Found\"}", Step.Newest), ("asked too often", 403, "{}", Step.NoAnswer), ("a network's sign-in page", 200, "<html>Sign in</html>", Step.NoAnswer),
             ("nothing", 200, "", Step.NoAnswer), ("another list", 200, "[]", Step.NoAnswer), ("no files", 200, "{\"tag_name\": \"v9.0.0\", \"assets\": []}", Step.NoAnswer),
             ("sent to another page", 302, "", Step.NoAnswer),
         })
{
    using var hub = new Server(setup, "9.0.0") { List = Server.Answer(status, Encoding.UTF8.GetBytes(list), status == 302 ? "Location: /file\r\n" : "") };
    Use(hub.Latest);
    Updates.Look();
    Check(Until() == want, $"{what}: {Updates.Now}");
}
foreach (var (what, file) in new (string, object)[]
         {
             ("no setup in it", new { name = "QCMP-mod.zip", digest = "sha256:00", browser_download_url = "http://127.0.0.1/file" }),
             ("no checksum", new { name = "QCMP-Setup.exe", digest = (string?)null, browser_download_url = "http://127.0.0.1/file" }),
             ("another checksum", new { name = "QCMP-Setup.exe", digest = "md5:00", browser_download_url = "http://127.0.0.1/file" }),
             ("no address", new { name = "QCMP-Setup.exe", digest = "sha256:00", browser_download_url = (string?)null }),
             ("a file somewhere else", new { name = "QCMP-Setup.exe", digest = "sha256:00", browser_download_url = "https://github.com/someone/else/releases/download/v9/QCMP-Setup.exe" }),
         })
{
    using var hub = new Server(setup, "9.0.0") { List = Server.Answer(200, JsonSerializer.SerializeToUtf8Bytes(new { tag_name = "v9.0.0", assets = new[] { file } })) };
    Use(hub.Latest);
    Updates.Look();
    Check(Until() == Step.NoAnswer, $"{what}: {Updates.Now}");
}
Use("http://127.0.0.1:9/latest");
Updates.Look();
Check(Until() == Step.NoAnswer, "without internet");

// ---------------------------------------------------------------- the file

var wrong = (byte[])setup.Clone();
wrong[^1] ^= 1;
var whole = Server.Answer(200, setup);
foreach (var (what, file, want) in new (string, byte[], Step)[]
         {
             ("the file", whole, Step.Ready), ("one bit is another", Server.Answer(200, wrong), Step.NoDownload), ("cut off", whole[..^1000], Step.NoDownload),
             ("gone", Server.Answer(404, []), Step.NoDownload), ("empty", Server.Answer(200, []), Step.NoDownload), ("much too big", Server.Answer(200, [], "", 1L << 40), Step.NoDownload),
             ("sent on, on this server", Server.Answer(302, [], "Location: /again\r\n"), Step.Ready), ("sent round in circles", Server.Answer(302, [], "Location: /file\r\n"), Step.NoDownload),
             ("sent to another server", Server.Answer(302, [], "Location: http://example.invalid/QCMP-Setup.exe\r\n"), Step.NoDownload),
             ("sent to another project", Server.Answer(302, [], "Location: http://github.com/someone/else\r\n"), Step.NoDownload), ("sent to a file", Server.Answer(302, [], "Location: file:///C:/Windows/notepad.exe\r\n"), Step.NoDownload),
         })
{
    using var hub = new Server(setup, "1.0.2.5") { File = file };
    Use(hub.Latest);
    Updates.Look();
    Until();
    Updates.Get();
    Check(Until() == want, $"{what}: {Updates.Now}");
    if (want == Step.NoDownload) Check(Until(mayClose: true, ms: 100) == Step.NoDownload && !Directory.Exists(folder) && started == 0, "  nothing is written or started");
    else Updates.Cancel();
    if (what != "cut off") continue;
    hub.File = whole;
    Updates.Get();
    Check(Until() == Step.Ready, "  and again: Ready");
}

// ---------------------------------------------------------------- the setup

using (var hub = new Server(setup, "1.0.2.5"))
{
    string[] said = [];
    bool same = false, closed = false;
    Use(hub.Latest, at =>
    {
        said = File.ReadAllLines(note);
        same = at == exe && File.ReadAllBytes(at).AsSpan().SequenceEqual(setup);
        try { using var _ = File.OpenWrite(at); } catch (IOException) { closed = true; }
        File.Delete(note);
    });
    Check(Updates.Now == Step.NotLooked && hub.Asked.Count == 0, "nobody is asked before somebody looks");
    Updates.Look();
    Until();
    Check(hub.Asked.SequenceEqual(["/latest"]) && Until(mayClose: true, ms: 200) == Step.Newer, "looking fetches nothing");
    Updates.Get();
    Until();
    Check(Until(ms: 300) == Step.Ready && started == 0 && !Directory.Exists(folder), "fetched: nothing starts before the game may close");
    Updates.Cancel();
    Check(Until(mayClose: true, ms: 200) == Step.Newer && started == 0, "nor after Cancel");
    Updates.Get();
    Until();
    bool close = false;
    for (var t = Stopwatch.StartNew(); !close && t.ElapsedMilliseconds < 10_000; Thread.Sleep(5)) close = Updates.Tick(true);
    Check(close && Updates.Now == Step.Close && started == 1, "then the setup starts, and the game closes");
    Check(said is [var pid, @"C:\Games\Quadrillion Carrots"] && pid == Environment.ProcessId.ToString(), $"the setup is told: {string.Join(", ", said)}");
    Check(same && closed, "it is the file that was fetched, and nobody can change it");
    Check(!Updates.Tick(true) && started == 1, "once");
    Check(hub.Heads.All(h => h.Order().SequenceEqual([$"Host: {hub.Host}", $"User-Agent: QCMP/{Mine}"])), $"GitHub hears: {string.Join(", ", hub.Heads[0])}");

    started = 0;
    Use(hub.Latest, _ => { }, 300);
    Updates.Look();
    Until();
    Updates.Get();
    Until();
    Check(Until(mayClose: true) == Step.NotStarted && started == 1 && !File.Exists(note), "a setup that doesn't answer: the game goes on, and the note is gone");
    Use(hub.Latest, _ => throw new InvalidOperationException("no explorer"));
    Updates.Look();
    Until();
    Updates.Get();
    Until();
    Check(Until(mayClose: true) == Step.NotStarted, "a setup that can't be started: the game goes on");
    Updates.Get();
    Check(Until() == Step.Ready, "and can try again");
}
using (var slow = new Server(setup, "1.0.2.5") { Slow = true })
{
    Use(slow.Latest);
    Updates.Look();
    Until();
    Updates.Get();
    for (var t = Stopwatch.StartNew(); Updates.Progress == 0 && t.ElapsedMilliseconds < 5000; Thread.Sleep(5)) Updates.Tick(true);
    Check(Updates.Now == Step.Downloading && Updates.Progress is > 0 and < 1, $"on its way: {Updates.Progress:P0}");
    Updates.Cancel();
    Check(Until(mayClose: true, ms: 300) == Step.Newer, "Cancel stops it");
}
using (var hub = new Server(setup, "1.0.2.5"))
{
    Use(hub.Latest);
    Updates.LookOnce();
    Check(Updates.Now == Step.NotLooked && hub.Asked.Count == 0, "by itself it looks once per start, and somebody has looked already");
}

if (Directory.Exists(folder)) Directory.Delete(folder, true);
Console.WriteLine(bad == 0 ? "PASS" : $"{bad} FAILED");
return bad;

/// <summary>GitHub, as far as it matters here: /latest is the list of a release, and /file (also /again) its setup.</summary>
internal sealed class Server : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public readonly string Host, Latest;
    public readonly List<string> Asked = [];
    public readonly List<string[]> Heads = [];
    public byte[] List, File;
    public bool Slow;

    public Server(byte[] setup, string version)
    {
        _listener.Start();
        Host = _listener.LocalEndpoint.ToString()!;
        Latest = $"http://{Host}/latest";
        var again = File = Answer(200, setup);
        List = Answer(200, JsonSerializer.SerializeToUtf8Bytes(new { tag_name = "v" + version, assets = new[] {
            new { name = "QCMP-mod.zip", digest = "sha256:00", browser_download_url = $"http://{Host}/zip" },
            new { name = "QCMP-Setup.exe", digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(setup)), browser_download_url = $"http://{Host}/file" } } }));
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                _ = Task.Run(() => { try { Serve(c, again); } catch (IOException) { } });
            }
        });
    }

    private void Serve(TcpClient c, byte[] again)
    {
        using var _ = c;
        using var s = c.GetStream();
        var r = new StreamReader(s);
        var path = r.ReadLine()!.Split(' ')[1];
        var head = new List<string>();
        while (r.ReadLine() is { Length: > 0 } line) head.Add(line);
        lock (Asked) { Asked.Add(path); Heads.Add([.. head]); }
        var answer = path switch { "/latest" => List, "/file" => File, _ => again };
        if (!Slow || path == "/latest") { s.Write(answer); return; }
        foreach (var part in answer.Chunk(50_000)) { s.Write(part); Thread.Sleep(50); }
    }

    public static byte[] Answer(int status, byte[] body, string more = "", long? length = null) =>
        [.. Encoding.ASCII.GetBytes($"HTTP/1.1 {status} x\r\nContent-Length: {length ?? body.Length}\r\nConnection: close\r\n{more}\r\n"), .. body];

    public void Dispose() => _listener.Stop();
}
