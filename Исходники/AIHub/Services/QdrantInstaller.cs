using System.IO;
using System.IO.Compression;
using System.Net.Http;
using Lopata.Network;
using System.Security.Cryptography;

namespace AIHub.Services;

public static class QdrantInstaller
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public static async Task<bool> IsInstalledAsync(QdrantOptions options, CancellationToken token)
    {
        options = options.Pin();
        if (!File.Exists(options.Executable)) return false;
        try
        {
            await ComponentAudit.RunAsync("qdrant", options.InstallDirectory, options.Package.ExecutableSha256,
                ct => {
                    ct.ThrowIfCancellationRequested();
                    if (!File.Exists(options.Executable)) throw new FileNotFoundException("Qdrant is missing.", options.Executable);
                    return Task.CompletedTask;
                }, async ct => {
                    await using var input = File.OpenRead(options.Executable);
                    var actual = Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
                    if (!actual.Equals(options.Package.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Qdrant executable SHA256 mismatch.");
                }, token);
            return true;
        }
        catch (InvalidDataException) { return false; }
    }

    public static async Task InstallAsync(QdrantOptions options, IProgress<double>? progress, CancellationToken token)
    {
        options = options.Pin();
        var package = options.Package;
        using var installation = ComponentAudit.Installation();
        await ComponentLicenseGate.EnsureAsync(QdrantOptions.LicenseId, token);
        await Gate.WaitAsync(token);
        try
        {
            if (await IsInstalledAsync(options, token)) return;
            var parent = Path.GetDirectoryName(options.InstallDirectory)!;
            Directory.CreateDirectory(parent);
            // Exclusive file lock covers another running copy of the application.
            await using var lease = new FileStream(Path.Combine(parent, ".install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (await IsInstalledAsync(options, token)) return;
            var stage = Path.Combine(parent, "install-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                var archive = Path.Combine(stage, "download.zip");
                using var http = new HttpClient(NetworkHttp.CreateHandler()) { Timeout = TimeSpan.FromMinutes(10) };
                using var response = await http.GetAsync(package.DownloadUri, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                await using (var source = await response.Content.ReadAsStreamAsync(token))
                await using (var output = File.Create(archive))
                {
                    var buffer = new byte[128 * 1024]; long total = 0; int read;
                    while ((read = await source.ReadAsync(buffer, token)) != 0)
                    {
                        total += read;
                        if (total > package.ArchiveBytes) throw new InvalidDataException("Qdrant archive exceeds pinned size.");
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                        progress?.Report(100d * total / package.ArchiveBytes);
                    }
                    if (total != package.ArchiveBytes) throw new InvalidDataException("Incomplete Qdrant archive.");
                }
                await using (var file = File.OpenRead(archive))
                    if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(package.ArchiveSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Qdrant archive SHA256 mismatch.");
                using (var zip = ZipFile.OpenRead(archive))
                {
                    var executable = zip.Entries.Single(e => e.FullName == "qdrant.exe");
                    executable.ExtractToFile(Path.Combine(stage, "qdrant.exe"));
                }
                var license = Path.Combine(AppContext.BaseDirectory, "Licenses", "texts", "qdrant-LICENSE.txt");
                File.Copy(license, Path.Combine(stage, "LICENSE.txt"));
                await using (var file = File.OpenRead(Path.Combine(stage, "qdrant.exe")))
                {
                    var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                    if (!actual.Equals(package.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Qdrant executable SHA256 mismatch.");
                    await File.WriteAllTextAsync(Path.Combine(stage, "qdrant.sha256"), actual, token);
                }
                File.Delete(archive);
                token.ThrowIfCancellationRequested();
                // Preserve an incomplete/changed old installation for inspection, never touch its data directory.
                if (Directory.Exists(options.InstallDirectory)) Directory.Move(options.InstallDirectory, options.InstallDirectory + ".previous-" + Guid.NewGuid().ToString("N"));
                Directory.Move(stage, options.InstallDirectory);
                ComponentAudit.Invalidate(options.InstallDirectory);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        }
        finally { Gate.Release(); }
    }
}
