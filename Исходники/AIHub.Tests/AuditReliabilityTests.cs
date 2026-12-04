using System.IO;
using System.Text.Json;
using System.Diagnostics;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class AuditReliabilityTests
{
    [TestMethod]
    public async Task IncompleteLiteraryBackupIsRepairedWithTheOldCopyPreserved()
    {
        var root = MusicOutputTests.Temporary();
        try
        {
            File.WriteAllText(Path.Combine(root, "project.json"), JsonSerializer.Serialize(new LiteraryProject()));
            var draft = Path.Combine(root, "working-draft.txt");
            File.WriteAllText(draft, new string('x', 4096));
            var backup = Directory.CreateDirectory(Path.Combine(root, "MigrationBackup-v1")).FullName;
            var copy = Path.Combine(backup, "working-draft.txt");
            File.WriteAllText(copy, "x");

            var progress = new Progress<LiteraryPreparationProgress>();
            using (var locked = File.Open(draft, FileMode.Open, FileAccess.Read, FileShare.None))
                await Assert.ThrowsAsync<IOException>(() => LiteraryStorageMigration.MigrateAsync(root, progress, CancellationToken.None));
            Assert.IsFalse(File.Exists(Path.Combine(backup, ".complete")));

            await LiteraryStorageMigration.MigrateAsync(root, progress, CancellationToken.None);
            Assert.IsTrue(new LiteraryProjectLayout(root).Migrated);
            Assert.IsTrue(File.Exists(Path.Combine(backup, ".complete")));
            CollectionAssert.AreEqual(File.ReadAllBytes(draft), File.ReadAllBytes(copy));
            var oldCopies = Path.Combine(backup, ".unverified");
            Assert.AreEqual("x", File.ReadAllText(Directory.GetFiles(oldCopies, "working-draft.txt", SearchOption.AllDirectories).Single()));
            await LiteraryStorageMigration.MigrateAsync(root, progress, CancellationToken.None);
            Assert.HasCount(1, Directory.GetFiles(oldCopies, "working-draft.txt", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task MismatchedLegacyCompletedLiteraryBackupDoesNotMigrateOrOverwrite()
    {
        var root = MusicOutputTests.Temporary();
        try
        {
            var project = JsonSerializer.Serialize(new LiteraryProject());
            File.WriteAllText(Path.Combine(root, "project.json"), project);
            File.WriteAllText(Path.Combine(root, "working-draft.txt"), "edited after backup");
            var backup = Directory.CreateDirectory(Path.Combine(root, "MigrationBackup-v1")).FullName;
            File.WriteAllText(Path.Combine(backup, "project.json"), project);
            File.WriteAllText(Path.Combine(backup, "working-draft.txt"), "original");
            File.WriteAllText(Path.Combine(backup, ".complete"), "Legacy marker");

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                LiteraryStorageMigration.MigrateAsync(root, new Progress<LiteraryPreparationProgress>(), CancellationToken.None));
            Assert.IsFalse(new LiteraryProjectLayout(root).Migrated);
            Assert.IsFalse(File.Exists(Path.Combine(backup, ".complete")));
            Assert.AreEqual("Legacy marker", File.ReadAllText(Path.Combine(backup, ".legacy-complete")));
            Assert.AreEqual("original", File.ReadAllText(Path.Combine(backup, "working-draft.txt")));
            Assert.AreEqual("edited after backup", File.ReadAllText(Path.Combine(root, "working-draft.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DamagedSettingsAreDistinctFromMissingOrLockedAndRecoveryKeepsOriginal()
    {
        var root = MusicOutputTests.Temporary();
        try
        {
            var path = Path.Combine(root, "state.json");
            Assert.IsNull(SetupConfigurationFile.Read<AppState>(path));
            File.WriteAllText(path, "{\"hasCompletedSetup\":");
            var damaged = Assert.ThrowsExactly<SetupConfigurationReadException>(() => SetupConfigurationFile.Read<AppState>(path));
            Assert.IsTrue(damaged.Damaged);
            var replacement = new AppState { HasCompletedSetup = true };
            Assert.ThrowsExactly<SetupConfigurationReadException>(() => SetupConfigurationFile.Save(path, replacement, recover: false));
            using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var unavailable = Assert.ThrowsExactly<SetupConfigurationReadException>(() => SetupConfigurationFile.Read<AppState>(path));
                Assert.IsFalse(unavailable.Damaged);
                Assert.ThrowsExactly<SetupConfigurationReadException>(() => SetupConfigurationFile.Save(path, replacement, recover: true));
            }
            SetupConfigurationFile.Save(path, replacement, recover: true);
            Assert.AreEqual("{\"hasCompletedSetup\":", File.ReadAllText(Directory.GetFiles(root, "*.damaged-*").Single()));
            Assert.IsTrue(SetupConfigurationFile.Read<AppState>(path)!.HasCompletedSetup);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void FailedShellRegistrationDoesNotSkipOtherGroups()
    {
        var order = new List<string>();
        var failures = WindowsShellRegistration.Apply("test",
            ("ImagesAndBooks", () => order.Add("images")),
            ("Audio", () => { order.Add("audio"); throw new IOException("Synthetic failure"); }),
            ("VideoConverter", () => order.Add("video")));
        CollectionAssert.AreEqual(new[] { "images", "audio", "video" }, order);
        CollectionAssert.AreEqual(new[] { "Audio" }, failures);
    }

    [TestMethod]
    public void TemporaryWorkspaceUsesSelectedFolderAndFailsWithoutFallback()
    {
        var root = MusicOutputTests.Temporary();
        try
        {
            var selected = Directory.CreateDirectory(Path.Combine(root, "selected")).FullName;
            var settings = new StorageCategorySettings { Locations = [new() { Path = selected }] };
            using var storage = ManagedWorkStorage.Use(new(Path.Combine(root, "profile"), () => settings));
            string path;
            using (var work = ManagedTemporaryWorkspace.Create("ImageLayers", 1024))
            {
                path = work.Path;
                StringAssert.StartsWith(path, Path.Combine(selected, "AI_HUB", "Temporary", "ImageLayers") + Path.DirectorySeparatorChar);
                File.WriteAllText(Path.Combine(path, "input.png"), "fixture");
            }
            Assert.IsFalse(Directory.Exists(path));
            var space = Assert.ThrowsExactly<TemporaryWorkspaceException>(() =>
                ManagedTemporaryWorkspace.Create("ImageLayers", new DriveInfo(Path.GetPathRoot(root)!).TotalSize));
            StringAssert.Contains(space.Message, "bytes available");
            settings.Locations[0].Path = Path.Combine(root, "unavailable");
            var missing = Assert.ThrowsExactly<TemporaryWorkspaceException>(() => ManagedTemporaryWorkspace.Create("ImageLayers", 1024));
            StringAssert.Contains(missing.Message, settings.Locations[0].Path);
            Assert.IsFalse(Directory.Exists(Path.Combine(root, "profile", "Temporary")));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task BundledGameAndRasterWorkerUseTheReservedWorkspace()
    {
        var fixtureRoot = Environment.GetEnvironmentVariable("LOPATA_AUDIT_WORK_ROOT");
        if (string.IsNullOrWhiteSpace(fixtureRoot))
            Assert.Inconclusive("Set LOPATA_AUDIT_WORK_ROOT to an existing isolated test folder.");
        var selected = Path.Combine(fixtureRoot!, Guid.NewGuid().ToString("N"));
        var output = MusicOutputTests.Temporary();
        try
        {
            Directory.CreateDirectory(selected);
            var profile = Path.Combine(output, "profile");
            var settings = new StorageCategorySettings { Locations = [new() { Path = selected }] };
            var storage = new ManagedWorkStorage(profile, () => settings);
            using var storageScope = ManagedWorkStorage.Use(storage);
            var token = CancellationToken.None;

            var store = new ThrowingGameProjects(storage);
            var project = store.CreateExample(ThrowingGameExample.ArchivePath, token);
            var options = new ThrowingGameExportOptions { Title = "Audit fixture", FileName = "audit", Folder = output };
            await VerifyWorkspaceAsync("ThrowingGameExport", async () =>
            {
                await ThrowingGameExportBundle.CreateAsync(store, project.Id, options, "ru", "audit", false, token);
                Assert.AreEqual(options.Title, FileVersionInfo.GetVersionInfo(options.Destination()).ProductName);
            });
            Assert.HasCount(0, Directory.GetFiles(output, ".lopata-game-*"));

            Assert.IsTrue(File.Exists(LayerRasterRuntime.Python), "The pinned local raster runtime must be available.");
            using var bitmap = new SkiaSharp.SKBitmap(16, 16);
            bitmap.Erase(SkiaSharp.SKColors.White);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var png = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            var source = LayerSource.Load("audit.png", png.ToArray());
            var map = new LayerMap("audit", null, "Audit", [0, 0, 1000, 1000]);
            var piece = new LayerRasterPiece(source.Frame, [new([[2, 2], [12, 2], [12, 12], [2, 12]], [])]);
            await VerifyWorkspaceAsync("ImageLayers", async () =>
            {
                var masks = await LayerRasterBatch.RunAsync(source, source.Frame, [new(map, [piece])], token);
                Assert.HasCount(1, masks);
                Assert.IsTrue(masks[0].Any);
            });
        }
        finally
        {
            if (Directory.Exists(selected)) Directory.Delete(selected, true);
            Directory.Delete(output, true);
        }

        async Task VerifyWorkspaceAsync(string family, Func<Task> run)
        {
            var familyFolder = Directory.CreateDirectory(Path.Combine(selected, "AI_HUB", "Temporary", family)).FullName;
            using var watcher = new FileSystemWatcher(familyFolder) { NotifyFilter = NotifyFilters.DirectoryName };
            var created = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.Created += (_, args) => created.TrySetResult(args.FullPath);
            watcher.EnableRaisingEvents = true;
            await run();
            var path = await created.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(Directory.Exists(path));
        }
    }
}
