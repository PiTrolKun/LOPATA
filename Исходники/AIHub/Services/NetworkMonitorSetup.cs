using System.Diagnostics;
using System.IO;
using Lopata.Updates;

namespace AIHub.Services;

internal static class NetworkMonitorSetup
{
    private const string RelativePath = "Setup/LOPATA.NetworkMonitor.Setup.exe";

    internal static bool IsPackaged => File.Exists(Path.Combine(AppContext.BaseDirectory, RelativePath));

    internal static async Task InstallAsync(bool russian, CancellationToken token)
    {
        var state = InstalledUpdateState.Read() ?? throw new InvalidDataException("Installed release was not found.");
        if (!string.Equals(Path.TrimEndingDirectorySeparator(state.AppDirectory),
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The running application is not the registered installation.");

        var manifestPath = SafeUpdatePath.Resolve(state.StateDirectory, "installed.signed.json");
        var signed = SignedManifest.Read(await File.ReadAllBytesAsync(manifestPath, token).ConfigureAwait(false));
        var manifest = signed.Verify(UpdateReleaseKeys.Trusted);
        var setup = manifest.Files.SingleOrDefault(file => file.Root == "app" && file.Path == RelativePath)
            ?? throw new InvalidDataException("The signed release does not contain a network monitor installer.");
        var executable = SafeUpdatePath.Resolve(state.AppDirectory, RelativePath);
        using var locked = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!await UpdatePlanner.MatchesAsync(executable, setup, token).ConfigureAwait(false))
            throw new InvalidDataException("The network monitor installer failed verification.");

        var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add(russian ? "/LANG=russian" : "/LANG=english");
        start.ArgumentList.Add("/VERYSILENT");
        start.ArgumentList.Add("/SUPPRESSMSGBOXES");
        start.ArgumentList.Add("/NETWORKMONITORCONSENT=1");
        start.ArgumentList.Add("/NORESTART");
        using var process = Process.Start(start) ?? throw new IOException("The network monitor installer did not start.");
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        if (process.ExitCode != 0) throw new IOException("The network monitor installation did not complete.");
    }
}
