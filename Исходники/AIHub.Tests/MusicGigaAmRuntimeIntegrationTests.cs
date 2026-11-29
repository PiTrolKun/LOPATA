using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Services;

namespace AIHub.Tests;

/// <summary>Explicit isolated opt-in: real installer, immutable CPU profile and real song copy.</summary>
[TestClass, DoNotParallelize]
public sealed class MusicGigaAmRuntimeIntegrationTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task ManagedMigrationInstallsVerifiedCachedAssetsWithOnlyLegacyWeightsPresent()
    {
        if (Environment.GetEnvironmentVariable("AIHUB_GIGAAM_INSTALL_TEST") != "1" || AppDataPaths.ProjectRoot is not null)
            Assert.Inconclusive("Requires the legacy-only stand with verified cached replacement files.");
        var manager = new ComponentManager();
        Assert.IsTrue(manager.HasRetiredMusicLyrics());
        Assert.IsFalse(MusicLyricsComponentCatalog.IsAvailable(manager));
        foreach (var entry in MusicLyricsComponentCatalog.Entries.Where(entry => entry.DeliveryKind == AIHub.Models.ComponentDeliveryKinds.File))
        {
            var path = Path.Combine(AppDataPaths.ComponentDownloadsDirectory, entry.FileName);
            await using var cached = File.OpenRead(path);
            Assert.AreEqual(entry.DownloadSizeBytes, cached.Length);
            Assert.AreEqual(entry.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(cached)));
        }
        var previous = ComponentLicenseGate.ConfirmAsync;
        ComponentLicenseGate.ConfirmAsync = (_, token) => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        try
        {
            using var preparation = new MusicPreparationService();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await preparation.MigrateLyricsAsync(null, deadline.Token);
            Assert.IsTrue(preparation.LyricsComponentsReady);
            Assert.IsFalse(manager.HasRetiredMusicLyrics());
            Assert.IsTrue(File.Exists(MusicLyricsComponentCatalog.GetModelPath(manager)));
        }
        finally { ComponentLicenseGate.ConfirmAsync = previous; }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ManagedMigrationLeavesLegacyFileUntilNewBundleIsReady(bool auditEnabled)
    {
        if (Environment.GetEnvironmentVariable("AIHUB_GIGAAM_RUNTIME_TEST") != "1" || AppDataPaths.ProjectRoot is not null)
            Assert.Inconclusive("Requires an explicitly enabled isolated UPDATE_STAND with seeded components.");
        using var audit = ComponentAudit.UseTestStore(Path.Combine(AppDataPaths.BaseDirectory, "migration-audit"), auditEnabled);
        var directory = Path.Combine(AppDataPaths.ComponentModelsDirectory, "model.gigaam.v3-ctc", "v3-ctc-a20a9b5b8ed9");
        Directory.CreateDirectory(directory);
        var retired = Path.Combine(directory, "v3_ctc.ckpt");
        var unrelated = Path.Combine(directory, "keep.txt");
        await File.WriteAllTextAsync(retired, "stand fixture");
        await File.WriteAllTextAsync(unrelated, "keep");
        var manager = new ComponentManager();
        Assert.IsTrue(MusicLyricsComponentCatalog.IsAvailable(manager));
        Assert.IsTrue(manager.HasRetiredMusicLyrics());
        var previous = ComponentLicenseGate.ConfirmAsync;
        ComponentLicenseGate.ConfirmAsync = (_, token) => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        try
        {
            using var preparation = new MusicPreparationService();
            await Assert.ThrowsAsync<OperationCanceledException>(() => preparation.MigrateLyricsAsync(null, new CancellationToken(true)));
            Assert.IsTrue(File.Exists(retired));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await preparation.MigrateLyricsAsync(null, timeout.Token);
            Assert.IsFalse(manager.HasRetiredMusicLyrics());
            Assert.IsFalse(File.Exists(retired));
            Assert.IsTrue(File.Exists(unrelated));
            Assert.IsTrue(preparation.LyricsComponentsReady);
        }
        finally { ComponentLicenseGate.ConfirmAsync = previous; }
    }

    [TestMethod]
    public async Task RealManagedCpuAlignsSongAndCancellationReleasesItsWorker()
    {
        if (Environment.GetEnvironmentVariable("AIHUB_GIGAAM_RUNTIME_TEST") != "1" || AppDataPaths.ProjectRoot is not null)
            Assert.Inconclusive("Requires an explicitly enabled isolated UPDATE_STAND with prepared CPU libraries.");
        var audio = Environment.GetEnvironmentVariable("AIHUB_GIGAAM_AUDIO_COPY")!;
        var lyricsPath = Environment.GetEnvironmentVariable("AIHUB_GIGAAM_LYRICS_COPY")!;
        Assert.IsTrue(File.Exists(audio) && File.Exists(lyricsPath));
        Assert.IsTrue(Path.GetFullPath(audio).StartsWith(AppDataPaths.BaseDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),
            "Only the stand's copy may be processed.");
        var lyrics = await File.ReadAllTextAsync(lyricsPath);
        string before;
        using (var beforeStream = File.OpenRead(audio)) before = Convert.ToHexString(await SHA256.HashDataAsync(beforeStream));
        var prior = ComponentLicenseGate.ConfirmAsync;
        var acknowledgements = new HashSet<string>();
        try
        {
            // Fixture policy only. Never writes the user's licence receipts or substitutes the desktop dialog.
            ComponentLicenseGate.ConfirmAsync = (ids, token) => {
                token.ThrowIfCancellationRequested(); foreach (var id in ids) acknowledgements.Add(id);
                return Task.CompletedTask;
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var manager = new ComponentManager();
            Assert.IsTrue(MusicLyricsComponentCatalog.IsAvailable(manager), "Seed the isolated stand with the pinned components before running.");
            await MusicLyricsComponentCatalog.PrepareAsync(true, null, timeout.Token);
            await MusicLyricsComponentCatalog.VerifyAsync(manager, timeout.Token);
            Assert.IsTrue(MusicLyricsComponentCatalog.IsAvailable(manager));
            foreach (var id in MusicLyricsComponentCatalog.LicenseIds) Assert.IsTrue(acknowledgements.Contains(id),id);
            var service = new MusicLyricsAlignmentService(manager);
            var messages = new List<string>();
            service.Log += message => { lock(messages) messages.Add(message); };
            var result = await service.AlignAsync(audio,lyrics,Path.Combine(AppDataPaths.BaseDirectory,"successful-analysis"),timeout.Token,"ru");
            Assert.AreEqual(MusicLyricsAlignmentService.Provider,result.Provider);
            Assert.AreEqual(MusicLyricsAlignmentService.ProviderVersion, result.ProviderVersion);
            Assert.IsNotNull(result.Performance);
            Assert.IsTrue(result.Performance.Entries.Count(line => line.IsSpoken) >= 2);
            Assert.IsTrue(result.Performance.Entries.Where(line => line.IsSpoken).All(line => line.StartSeconds is not null));
            Assert.IsTrue(messages.Any(m=>m.Contains("CPU",StringComparison.Ordinal)));
            TestContext.WriteLine(JsonSerializer.Serialize(result));
            await File.WriteAllTextAsync(Path.Combine(AppDataPaths.BaseDirectory,"validated-result.json"),JsonSerializer.Serialize(result));

            using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var cancellable = new MusicLyricsAlignmentService(manager);
            cancellable.Log += message => {
                if(message.StartsWith("[Lyrics] Acoustic frames:",StringComparison.Ordinal)) cancel.Cancel();
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => cancellable.AlignAsync(audio,lyrics,
                Path.Combine(AppDataPaths.BaseDirectory,"cancelled-analysis"),cancel.Token,"ru"));
            Assert.IsFalse(OwnedProcessRegistry.Shared.GetSnapshot().Any(p=>p.Component=="Music.LyricsAlignment"),
                "Cancellation returned while the owned acoustic worker was still running.");
            Assert.IsFalse(Directory.GetFiles(Path.Combine(AppDataPaths.BaseDirectory,"cancelled-analysis"),"alignment.json",SearchOption.AllDirectories).Any());
            using var afterStream = File.OpenRead(audio);
            Assert.AreEqual(before,Convert.ToHexString(await SHA256.HashDataAsync(afterStream)));
        }
        finally { ComponentLicenseGate.ConfirmAsync = prior; }
    }
}
