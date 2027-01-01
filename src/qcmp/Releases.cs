using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// What a project has published on GitHub, for the mod's "Update now" (Updates.cs) and for the setup. What is fetched here gets
/// installed or run, so all of this has to be right: it is a file of a release of `repository`, which is built in (the file
/// REPOSITORY); every server on the way to it is GitHub's own, over HTTPS; and it has the checksum that GitHub's list of the
/// release gives. No game calls here.
/// </summary>
internal sealed class Releases(string repository, string program, string version, Action<string> log)
{
    private const int MaxList = 4 << 20, MaxFile = 100 << 20, MaxRedirects = 5;

    /// <summary>Where the mod puts the setup of a newer version for it to start from (Updates.cs), and what it writes beside it: its
    /// process id and the game's folder, a line each. Both ends of this are in different versions of the mod: leave it as it is.
    /// Other programs of this user can write there, but nobody else, nor a browser's sandbox (unlike in LocalLow).</summary>
    public static readonly string HandoverFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QCMP-Update");
    public const string HandoverNote = "game.txt", SetupName = "QCMP-Setup.exe";

    /// <summary>Build: of the game, that this version is for (Il2Cpp.BuildStamp); 0 = its page doesn't say.</summary>
    internal sealed record Found(string Version, string Address, string Sha256, uint Build = 0);

    /// <summary>The newest release. Tests put a server on this PC here.</summary>
    public string Url = $"https://api.github.com/repos/{repository}/releases/latest";
    private readonly string _files = $"https://github.com/{repository}/releases/download/";

    // Nothing is connected before the first question. Where a server sends us on to is checked first (Get).
    private readonly Lazy<HttpClient> _http = new(() =>
    {
        var c = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(100) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(program, version));
        return c;
    });

    /// <summary>The newest release, if it has this file. Null when GitHub can't be reached, or what it says is of no use.</summary>
    public async Task<Found?> Look(string file)
    {
        try
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var answer = await Get(new Uri(Url), 0, patience.Token).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await Read(answer, MaxList, null, patience.Token).ConfigureAwait(false));
            var newest = json.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v');
            if (!Version.TryParse(newest, out _)) throw new InvalidDataException($"not a version: {newest}");
            foreach (var a in json.RootElement.GetProperty("assets").EnumerateArray())
                if (a.GetProperty("name").GetString() == file)
                {
                    var sha = a.GetProperty("digest").GetString() ?? "";
                    if (!sha.StartsWith("sha256:")) throw new InvalidDataException("no checksum for " + file);
                    var from = a.GetProperty("browser_download_url").GetString()!;
                    if (!Ours(new Uri(from))) throw new InvalidDataException($"{file} isn't in this project's releases: {from}");
                    log($"newest version on GitHub: {newest}");
                    var page = json.RootElement.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
                    return new(newest, from, sha["sha256:".Length..], BuildIn(page));
                }
            throw new InvalidDataException($"version {newest} has no {file}");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            log($"no version yet at {Url}");
            return new(version, "", ""); // so this one is the newest
        }
        catch (Exception e) { log($"no version from {Url}: {e.Message}"); return null; }
    }

    /// <summary>The file, if it is the one in GitHub's list; else an exception.</summary>
    public async Task<byte[]> Download(Found found, Action<float> progress, CancellationToken stop = default)
    {
        using var answer = await Get(new Uri(found.Address), MaxRedirects, stop).ConfigureAwait(false);
        var data = await Read(answer, MaxFile, progress, stop).ConfigureAwait(false);
        if (!Matches(new MemoryStream(data), found.Sha256)) throw new InvalidDataException("the file doesn't match its checksum");
        log($"downloaded version {found.Version} ({data.Length} bytes)");
        return data;
    }

    /// <summary>"For build 27552034 of the game (2026-12-20, 6b280839).": made_for in harness/qc.py makes that line for a release's page.</summary>
    internal static uint BuildIn(string page)
    {
        int at = page.LastIndexOf(" of the game (", StringComparison.Ordinal), end = at < 0 ? -1 : page.IndexOf(')', at);
        return end - 8 > at && uint.TryParse(page.AsSpan(end - 8, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var build) ? build : 0;
    }

    public static bool Matches(Stream file, string sha256) =>
        Convert.ToHexString(SHA256.HashData(file)).Equals(sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>1.0.2 &lt; 1.0.2.1 (a fork's) &lt; 1.0.2.10 &lt; 1.0.3, and 1.0.3.0 is 1.0.3. What is no version is older than any.</summary>
    public static bool Newer(string a, string b) => Parts(a) > Parts(b);

    private static Version Parts(string version) =>
        Version.TryParse(version, out var v) ? new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) : new();

    private bool Testing => OnThisPc(new Uri(Url));
    private static bool OnThisPc(Uri at) => at.Scheme == "http" && at.IsLoopback;

    /// <summary>A file of one of this project's releases.</summary>
    internal bool Ours(Uri at) => at.AbsoluteUri.StartsWith(_files, StringComparison.OrdinalIgnoreCase) || Testing && OnThisPc(at);

    /// <summary>GitHub keeps the files of releases on servers of githubusercontent.com, and has changed which ones before.</summary>
    internal bool Allowed(Uri at) =>
        at.Scheme == "https" && at.IsDefaultPort && (at.Host is "api.github.com" or "github.com" || at.Host.EndsWith(".githubusercontent.com"))
        || Testing && OnThisPc(at);

    private async Task<HttpResponseMessage> Get(Uri at, int redirects, CancellationToken stop)
    {
        while (true)
        {
            if (!Allowed(at)) throw new InvalidDataException($"{at.Scheme}://{at.Authority} isn't GitHub");
            var answer = await _http.Value.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
            if ((int)answer.StatusCode is >= 300 and < 400 && answer.Headers.Location is { } next && redirects-- > 0)
            {
                answer.Dispose();
                at = new Uri(at, next);
                continue;
            }
            try { return answer.EnsureSuccessStatusCode(); }
            catch { answer.Dispose(); throw; }
        }
    }

    private static async Task<byte[]> Read(HttpResponseMessage answer, int most, Action<float>? progress, CancellationToken stop)
    {
        long size = answer.Content.Headers.ContentLength ?? 0;
        if (size > most) throw new InvalidDataException("too big");
        await using var from = await answer.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
        var data = new MemoryStream((int)size);
        var part = new byte[1 << 16];
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop);
        while (true)
        {
            patience.CancelAfter(TimeSpan.FromSeconds(30)); // for each part, however long the whole takes
            int n = await from.ReadAsync(part, patience.Token).ConfigureAwait(false);
            if (n == 0) return data.ToArray();
            data.Write(part, 0, n);
            if (data.Length > most) throw new InvalidDataException("too big");
            if (size > 0) progress?.Invoke(Math.Min(1f, (float)data.Length / size));
        }
    }
}
