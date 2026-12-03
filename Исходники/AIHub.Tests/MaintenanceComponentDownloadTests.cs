using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MaintenanceComponentDownloadTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task OutdatedRuntimesAreReplacedThroughTheOrdinaryDownloader()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_UPDATE_STAND_ROOT");
        if (root is null || Environment.GetEnvironmentVariable("LOPATA_ENGINE_MAINTENANCE_DOWNLOAD_TEST") != "1")
        {
            Assert.Inconclusive("The download check requires an explicit isolated profile.");
            return;
        }
        Assert.AreEqual(Path.GetFullPath(root), AppDataPaths.BaseDirectory);
        Assert.IsNull(AppDataPaths.ProjectRoot);
        Assert.AreNotEqual(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI_HUB"),
            AppDataPaths.BaseDirectory);
        var manager = new ComponentManager();
        var store = new ComponentStateStore();
        var state = store.Load();
        var priorRuntimes = new[] {
            ("runtime.java.temurin21", "21", "bin/java.exe"),
            ("runtime.apache-tika", "3.3.2", "tika-server.jar"),
            ("runtime.imagemagick", "7.1.2-27", "magick.exe"),
            ("runtime.whisper.cpu", "1.9.1", "Release/whisper-cli.exe"),
            ("runtime.whisper.cuda124", "1.9.1", "Release/whisper-cli.exe"),
        };
        foreach (var (id, version, relative) in priorRuntimes)
        {
            var old = Path.Combine(AppDataPaths.ComponentRuntimesDirectory, id, version);
            var marker = Path.Combine(old, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, "This fixture represents the previously installed version");
            state.Components.RemoveAll(row => row.ComponentId == id);
            state.Components.Add(new() { ComponentId = id, Version = version, InstallPath = old,
                Status = ComponentInstallStatuses.Installed, VerifiedAt = DateTimeOffset.UtcNow });
        }
        store.Save(state);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        foreach (var (id, _, _) in priorRuntimes)
        {
            var previous = manager.GetStatus().Single(row => row.Entry.Id == id);
            Assert.IsFalse(previous.IsAvailable);
            var ready = await manager.DownloadAndInstallAsync(id, null, timeout.Token);
            Assert.IsTrue(ready.IsAvailable, ready.Record.LastError);
            Assert.AreEqual(ready.Entry.Version, ready.Record.Version);
            Assert.AreEqual(manager.GetInstallDirectory(ready.Entry), ready.Record.InstallPath);
            Assert.AreNotEqual(previous.Record.InstallPath, ready.Record.InstallPath);
            Assert.IsTrue(Directory.Exists(previous.Record.InstallPath));
            using var archive = File.OpenRead(ready.Record.DownloadPath);
            Assert.AreEqual(ready.Entry.DownloadSizeBytes, archive.Length);
            Assert.AreEqual(ready.Entry.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(archive, timeout.Token)));
            var repeat = await manager.DownloadAndInstallAsync(id, null, timeout.Token);
            Assert.AreEqual(ready.Record.InstalledAt, repeat.Record.InstalledAt);
            Assert.AreEqual(ready.Record.DownloadedAt, repeat.Record.DownloadedAt);
        }
    }
}
