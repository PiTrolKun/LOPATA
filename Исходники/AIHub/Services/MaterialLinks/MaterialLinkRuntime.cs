using System.IO;
using System.IO.Compression;
using System.Net.Http;
using Lopata.Network;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Lopata.Updates;

namespace AIHub.Services.MaterialLinks;

internal static class MaterialLinkRuntime
{
    internal const string YtDlpVersion = "2026.12.06";
    internal const string DenoVersion = "2.9.8";
    private static readonly SemaphoreSlim Installation = new(1);
    private static readonly HttpClient Http = new(NetworkHttp.CreateHandler()) { Timeout = TimeSpan.FromMinutes(6) };

    internal static async Task<(string Downloader, string? Javascript)> PrepareAsync(bool youtube, CancellationToken token)
    {
        using var policy = ComponentAudit.CaptureOperation();
        var arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
        var architecture = arm ? "arm64" : "x64";
        var root = Path.Combine(AppDataPaths.ComponentRuntimesDirectory, "MaterialLinks");
        var executable = arm
            ? new PinnedTreeFile("yt-dlp.exe", 22827788, "C573B573E0A12D6889AB9C39A96377026CFB31B50503499F9793CCA69C0F6C82")
            : new PinnedTreeFile("yt-dlp.exe", 23634477, "AC8ABEF21E2C2A6A341CFF7969B05497AAD40390B22BEB5AB1BD1CDCF8792DF5");
        var downloader = await InstallAsync("media.links.yt-dlp", YtDlpVersion, architecture, root, executable,
            $"https://github.com/yt-dlp/yt-dlp/releases/download/{YtDlpVersion}/" + (arm ? "yt-dlp_arm64.exe" : "yt-dlp.exe"), null, token);
        return (downloader, youtube ? await PrepareJavascriptAsync(token) : null);
    }

    internal static async Task<string> PrepareJavascriptAsync(CancellationToken token)
    {
        var arm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
        var architecture = arm ? "arm64" : "x64";
        var root = Path.Combine(AppDataPaths.ComponentRuntimesDirectory, "MaterialLinks");
        var deno = arm
            ? new PinnedTreeFile("deno.exe", 89512224, "40D161BC35657CC7432A2E3832290922939CD63FDDD29F66DB2261D291E42478")
            : new PinnedTreeFile("deno.exe", 98081568, "924397800533D3EB0ED0C889B20AD70E18B970D93ACD8135BC043F425E528266");
        var archive = arm
            ? new PinnedTreeFile("deno.zip", 41163152, "B413B92B735B50C198E8FE3B85AF1AA50E29D5F72E229AAB701D132286E14CEF")
            : new PinnedTreeFile("deno.zip", 42917472, "CBA84B26E0DF5AE7F74FC66B86A95B866872A86292EBD84FA1E959927EDD93BF");
        var target = arm ? "aarch64" : "x86_64";
        return await InstallAsync("media.links.deno", DenoVersion, architecture, root, deno,
            $"https://github.com/denoland/deno/releases/download/v{DenoVersion}/deno-{target}-pc-windows-msvc.zip", archive, token);
    }

    internal static async Task<string> InstallAsync(string component, string version, string architecture, string root,
        PinnedTreeFile executable, string source, PinnedTreeFile? archive, CancellationToken token)
    {
        await ComponentLicenseGate.EnsureAsync(component, token);
        var directory = Path.Combine(root, component, version, architecture);
        var destination = Path.Combine(directory, executable.Path);
        var staging = destination + "." + Guid.NewGuid().ToString("N");
        await Installation.WaitAsync(token);
        try
        {
            SafeUpdatePath.RejectLinks(destination);
            if (!File.Exists(destination))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                try
                {
                    var artifact = archive ?? executable;
                    await FetchAsync(source, staging, artifact, token);
                    if (archive is null) File.Move(staging, destination);
                    else
                    {
                        using var zip = ZipFile.OpenRead(staging);
                        var entry = zip.GetEntry(executable.Path);
                        if (entry?.Length != executable.Size)
                            throw new InvalidDataException("The JavaScript runtime archive has an unexpected layout.");
                        var unpacked = staging + ".exe";
                        await using (var input = entry.Open())
                        {
                            await WriteCheckedAsync(input, unpacked, executable, token);
                        }
                        File.Move(unpacked, destination);
                    }
                    ComponentAudit.Invalidate(directory);
                }
                finally
                {
                    File.Delete(staging);
                    File.Delete(staging + ".exe");
                }
            }
        }
        finally { Installation.Release(); }
        await RuntimeFileAudit.VerifyAsync(component, directory, version, [executable], token);
        return destination;
    }

    private static async Task FetchAsync(string source, string destination, PinnedTreeFile expected, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(6));
        using var response = await Http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        await WriteCheckedAsync(input, destination, expected, timeout.Token);
    }

    private static async Task WriteCheckedAsync(Stream input, string destination, PinnedTreeFile expected, CancellationToken token)
    {
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long length = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token)) != 0)
        {
            length += read;
            if (length > expected.Size) throw new InvalidDataException("The component is larger than its pinned size.");
            hash.AppendData(buffer.AsSpan(0, read));
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
        if (length != expected.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded component does not match its pinned SHA-256.");
    }
}
