using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace QcmpSetup;

/// <summary>A version of the mod: the zip that players can also install by hand.</summary>
internal sealed record Package(string Version, byte[] Zip);

/// <summary>The newest version of the mod on GitHub, so that the setup someone already has also installs later ones.</summary>
internal static class Release
{
    private const string Asset = "QCMP-mod.zip";
    private const int MaxSize = 200 << 20;

    /// <summary>Tests put their own server here.</summary>
    public static string Url = $"https://api.github.com/repos/{Program.Repository}/releases/latest";

    internal sealed record Found(string Version, string Download, string Sha256);

    private static readonly HttpClient Http = Client();

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(100), MaxResponseContentBufferSize = 4 << 20 };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("QCMP-Setup", Program.Version));
        return c;
    }

    /// <summary>Null when GitHub can't be reached, or what it says is of no use.</summary>
    public static async Task<Found?> Look()
    {
        try
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var json = JsonDocument.Parse(await Http.GetStringAsync(Url, patience.Token).ConfigureAwait(false));
            var version = json.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v');
            if (!System.Version.TryParse(version, out _)) throw new InvalidDataException($"not a version: {version}");
            foreach (var a in json.RootElement.GetProperty("assets").EnumerateArray())
                if (a.GetProperty("name").GetString() == Asset)
                {
                    var sha = a.GetProperty("digest").GetString() ?? "";
                    if (!sha.StartsWith("sha256:")) throw new InvalidDataException("no checksum for " + Asset);
                    var from = a.GetProperty("browser_download_url").GetString()!;
                    if (!Uri.IsWellFormedUriString(from, UriKind.Absolute)) throw new InvalidDataException("no address for " + Asset);
                    Program.Log($"newest version on GitHub: {version}");
                    return new(version, from, sha["sha256:".Length..]);
                }
            throw new InvalidDataException($"version {version} has no {Asset}");
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            Program.Log($"no version yet at {Url}");
            return new(Program.Version, "", ""); // so this setup's is the newest
        }
        catch (Exception e) { Program.Log($"no version from {Url}: {e.Message}"); return null; }
    }

    public static async Task<Package> Download(Found found, Action<float> progress)
    {
        try
        {
            using var r = await Http.GetAsync(found.Download, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            r.EnsureSuccessStatusCode();
            long size = r.Content.Headers.ContentLength ?? 0;
            await using var from = await r.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var data = new MemoryStream();
            var part = new byte[1 << 16];
            using var patience = new CancellationTokenSource();
            while (true)
            {
                patience.CancelAfter(TimeSpan.FromSeconds(30)); // for each part, however long the whole takes
                int n = await from.ReadAsync(part, patience.Token).ConfigureAwait(false);
                if (n == 0) break;
                data.Write(part, 0, n);
                if (data.Length > MaxSize) throw new InvalidDataException("too big");
                if (size > 0) progress(Math.Min(1f, (float)data.Length / size));
            }
            var zip = data.ToArray();
            if (!Convert.ToHexString(SHA256.HashData(zip)).Equals(found.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("the file doesn't match its checksum");
            Program.Log($"downloaded version {found.Version} ({zip.Length} bytes)");
            return new(found.Version, zip);
        }
        catch (Exception e) { Program.Log("download failed: " + e); throw new DownloadFailed(); }
    }

    /// <summary>1.0.2 &lt; 1.0.2.1 (a fork's) &lt; 1.0.2.10 &lt; 1.0.3, and 1.0.3.0 is 1.0.3. What is no version is older than any.</summary>
    public static bool Newer(string a, string b) => Parts(a) > Parts(b);

    private static Version Parts(string version) =>
        System.Version.TryParse(version, out var v) ? new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) : new();
}

internal sealed class DownloadFailed : Exception;
