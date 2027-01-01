namespace QcmpSetup;

/// <summary>A version of the mod: the zip that players can also install by hand. Build: of the game, that it is for; 0 = not known.</summary>
internal sealed record Package(string Version, byte[] Zip, uint Build);

/// <summary>The newest version of the mod on GitHub, so that the setup someone already has also installs later ones.</summary>
internal static class Release
{
    public static readonly Releases GitHub = new(Program.Repository, "QCMP-Setup", Program.Version, Program.Log);

    public static Task<Releases.Found?> Look() => GitHub.Look("QCMP-mod.zip");

    public static async Task<Package> Download(Releases.Found found, Action<float> progress)
    {
        try { return new(found.Version, await GitHub.Download(found, progress).ConfigureAwait(false), found.Build); }
        catch (Exception e) { Program.Log("download failed: " + e); throw new DownloadFailed(); }
    }
}

internal sealed class DownloadFailed : Exception;
