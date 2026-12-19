using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipWaveCutPackageTests
{
    [TestMethod]
    public async Task ScreenwriterRequiresBothOptionalTermsAndRemembersConsent()
    {
        using var files = new MusicProjectTests.Files();
        var licenses = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(files.Root, "receipts.json"));
        var ids = SongClipWaveCut.Cards(files.Root).Select(c => c.ModelArtifactId).ToArray();
        var entries = licenses.Entries.Where(e => ids.Contains(e.Id)).ToList();
        Assert.HasCount(2, entries);
        foreach (var e in entries)
        {
            Assert.IsFalse(e.Basic);
            Assert.AreEqual("download", e.Delivery);
            var contents = e.License + e.Ru + e.En + string.Concat(e.Texts.Select(licenses.ReadText));
            Assert.AreEqual(e.Terms, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents))));
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            licenses.EnsureAsync(ids, _ => Task.FromResult(false), default));
        Assert.IsEmpty(licenses.ReadReceipts());
        await licenses.EnsureAsync(ids, _ => Task.FromResult(true), default);
        await licenses.EnsureAsync(ids, _ => throw new InvalidOperationException("Duplicate prompt"), default);
        Assert.HasCount(2, licenses.ReadReceipts());
    }

    [TestMethod]
    public async Task WarmupAsksForBothComponentsBeforeStartingOrOpeningFiles()
    {
        using var files = new MusicProjectTests.Files();
        var previous = ComponentLicenseGate.ConfirmAsync;
        string[] asked = [];
        try
        {
            ComponentLicenseGate.ConfirmAsync = (ids, _) =>
            {
                asked = ids.ToArray();
                return Task.FromCanceled(new CancellationToken(true));
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => SongClipWaveCut.OpenAsync(files.Root, default));
            CollectionAssert.AreEquivalent(new[] { SongClipWaveCutPackage.Id, SongClipWaveCutPackage.EngineId }, asked);
        }
        finally { ComponentLicenseGate.ConfirmAsync = previous; }
    }

    [TestMethod]
    public async Task PinsCoverOnlyTheTwoMatchingMirrorsAndKeepOldPartialWeightsSeparate()
    {
        using var files = new MusicProjectTests.Files();
        var storage = new ModelStorageAddresses(Path.Combine(files.Root, "library"));
        var package = await SongClipWaveCutPackage.ResolveAsync(files.Root, default, storage);
        Assert.AreEqual(33960166252L, package.MissingBytes);
        Assert.AreEqual("2a09a2a47c81", package.Runtime.Revision);
        Assert.AreEqual(801176684L, package.Engine.TotalBytes);
        Assert.IsNull(SongClipWaveCutPackage.Mirror(package.Engine, package.Engine.Files.Single()));
        var path = SongClipWaveCutPackage.PathOf(package.Weights);
        var original = Path.Combine(package.Weights.InstallDirectory, SongClipWaveCutPackage.MainFile);
        Assert.AreNotEqual(original, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(original + ".part", "old bytes");
        await File.WriteAllBytesAsync(path + ".mirror.part", new byte[97]);
        var resumed = await SongClipWaveCutPackage.ResolveAsync(files.Root, default, storage);
        Assert.AreEqual(package.MissingBytes - 97, resumed.MissingBytes);
        foreach (var file in package.Weights.Files)
        {
            var mirror = SongClipWaveCutPackage.Mirror(package.Weights, file);
            Assert.IsNotNull(mirror);
            Assert.AreEqual(file.Sha256, mirror.Sha256);
            Assert.AreEqual(file.SizeBytes, mirror.SizeBytes);
            StringAssert.Matches(mirror.SourceUrl, new(@"^https://huggingface\.co/LOPATA-AI-Hub/WaveCut-[^/]+/resolve/[0-9a-f]{40}/"));
            StringAssert.EndsWith(mirror.SourceUrl, "/" + Path.GetFileName(file.RelativePath));
            file.SourceUrl = "https://example.invalid/replaced";
            Assert.IsNull(SongClipWaveCutPackage.Mirror(package.Weights, file));
        }
    }

    [TestMethod]
    public async Task MissingSourceRefreshesStaleLibraryCardAndKeepsPartialDataOnBothOrigins()
    {
        using var files = new MusicProjectTests.Files();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "receipts"), false);
        var store = new ManagedModelLibraryStore(Path.Combine(files.Root, "library"));
        var card = SongClipWaveCutPackage.NewCards(files.Root, store.Addresses)[0];
        var path = SongClipWaveCutPackage.PathOf(card);
        var primary = card.Files[0].SourceUrl;
        var backup = SongClipWaveCutPackage.Mirror(card, card.Files[0])!.SourceUrl;
        var fake = new MissingSource();
        using var http = new HttpClient(fake);
        using var acquisition = new ManagedModelAcquisitionService(store, http) { MaximumParallelConnections = 1 };
        card.Revision = SongClipWaveCutPackage.Previous;
        card.Files[0].RelativePath = SongClipWaveCutPackage.MainFile;
        card.Files[0].SourceUrl = "https://example.invalid/stale";
        store.Upsert(card);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path + ".part", [1, 2]);
        await File.WriteAllBytesAsync(path + ".mirror.part", [3, 4, 5]);
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() =>
            acquisition.DownloadAsync(card.ModelArtifactId, null, default));
        Assert.AreEqual(HttpStatusCode.NotFound, failure.StatusCode);
        CollectionAssert.AreEqual(new[] { primary, backup }, fake.Requests.Select(r => r.Url).ToArray());
        CollectionAssert.AreEqual(new long?[] { 2, 3 }, fake.Requests.Select(r => r.Offset).ToArray());
        Assert.IsFalse(File.Exists(path));
        Assert.AreEqual(2L, new FileInfo(path + ".part").Length);
        Assert.AreEqual(3L, new FileInfo(path + ".mirror.part").Length);
        Assert.AreEqual(SongClipWaveCutPackage.Current, store.Load(card.ModelArtifactId)!.Revision);
    }

    [TestMethod, DataRow(0, false), DataRow(1, false), DataRow(0, true), DataRow(1, true)]
    public async Task ReinstallFailureKeepsTheInstalledWaveCutRevision(int index, bool cancel)
    {
        using var files = new MusicProjectTests.Files();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "receipts"), false);
        var store = new ManagedModelLibraryStore(Path.Combine(files.Root, "library"));
        var card = SongClipWaveCutPackage.NewCards(files.Root, store.Addresses)[index];
        card.Revision = index == 0 ? SongClipWaveCutPackage.Previous : SongClipWaveCutPackage.Legacy.Revision;
        card.Files[0].RelativePath = index == 0 ? SongClipWaveCutPackage.MainFile : "engine-package/" + SongClipWaveCutPackage.Legacy.Archive;
        card.Files[0].SourceUrl = "https://example.invalid/stale";
        card.Status = ManagedModelStatuses.Installed;
        card.StoredBytes = card.TotalBytes;
        card.LastVerifiedAt = DateTimeOffset.UtcNow;
        store.Upsert(card);
        var path = SongClipWaveCutPackage.PathOf(card);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "retained");
        using var stop = new CancellationTokenSource();
        var handler = new MissingSource { Cancel = cancel ? stop : null };
        using var http = new HttpClient(handler);
        using var acquisition = new ManagedModelAcquisitionService(store, http) { MaximumParallelConnections = 1 };
        Task Reinstall() => acquisition.ReinstallAsync(card.ModelArtifactId, null, stop.Token);
        if (cancel) await Assert.ThrowsAsync<OperationCanceledException>(Reinstall);
        else await Assert.ThrowsAsync<HttpRequestException>(Reinstall);
        Assert.IsTrue(handler.Requests.Count > 0);
        Assert.IsFalse(handler.Requests.Any(r => r.Url.Contains("example.invalid")));
        var restored = store.Load(card.ModelArtifactId)!;
        Assert.AreEqual(card.Revision, restored.Revision);
        Assert.AreEqual(ManagedModelStatuses.Installed, restored.Status);
        Assert.AreEqual(card.StoredBytes, restored.StoredBytes);
        Assert.AreEqual(card.LastVerifiedAt, restored.LastVerifiedAt);
        Assert.AreEqual(path, SongClipWaveCutPackage.PathOf(restored));
        Assert.AreEqual("retained", await File.ReadAllTextAsync(path));
    }

    [TestMethod]
    public async Task FirstUseChecksContentAndDoesNotTrustEqualLengthAfterReplacementOrReinstall()
    {
        using var files = new MusicProjectTests.Files();
        var audit = Path.Combine(files.Root, "audit");
        var card = SongClipWaveCutPackage.NewCards(files.Root, new ModelStorageAddresses(files.Root))[0];
        var path = SongClipWaveCutPackage.PathOf(card);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = card.Files[0];
        file.SizeBytes = 4;
        file.Sha256 = Convert.ToHexStringLower(SHA256.HashData("good"u8));
        Task<bool> Check() => SongClipWaveCutPackage.ValidAsync(card, 0, default);
        using (ComponentAudit.UseTestStore(audit, false))
        {
            await File.WriteAllTextAsync(path, "fake");
            Assert.IsFalse(await Check());
            await File.WriteAllTextAsync(path, "good");
            using (ComponentAudit.Installation()) Assert.IsTrue(await Check());
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                await Assert.ThrowsAsync<IOException>(() => Check());
            Assert.IsTrue(await Check());
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.IsTrue(await Check());
            var stamp = File.GetLastWriteTimeUtc(path);
            await File.WriteAllTextAsync(path, "fake");
            File.SetLastWriteTimeUtc(path, stamp.AddSeconds(3));
            Assert.IsFalse(await Check());
            File.SetLastWriteTimeUtc(path, stamp);
            ComponentAudit.Invalidate(card.InstallDirectory);
            Assert.IsFalse(await Check());
            await File.WriteAllTextAsync(path, "good");
            Assert.IsTrue(await Check());
            stamp = File.GetLastWriteTimeUtc(path);
            await File.WriteAllTextAsync(path, "fake");
            File.SetLastWriteTimeUtc(path, stamp);
        }
        using (ComponentAudit.UseTestStore(audit, true)) Assert.IsFalse(await Check());
        using (ComponentAudit.UseTestStore(audit, false)) Assert.IsFalse(await Check());
    }

    [TestMethod]
    public void MovedModelAndEngineRetainTheirOwnDirectoriesWhenPinsChange()
    {
        using var files = new MusicProjectTests.Files();
        var storage = new ModelStorageAddresses(Path.Combine(files.Root, "library"));
        var first = Path.Combine(files.Root, "Перенос", "Веса");
        var second = Path.Combine(files.Root, "Перенос", "Движок");
        storage.Publish([new(SongClipWaveCutPackage.Id, SongClipWaveCutPackage.Previous, files.Root, first, []),
            new(SongClipWaveCutPackage.EngineId, SongClipWaveCutPackage.Legacy.Revision, files.Root, second, [])]);
        var cards = SongClipWaveCutPackage.NewCards(files.Root, storage);
        Assert.AreEqual(first, cards[0].InstallDirectory);
        Assert.AreEqual(second, cards[1].InstallDirectory);
    }

    [TestMethod]
    public async Task ExtractedEngineUsesPinnedInventoryAndRespectsTheSharedAuditPolicy()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), false);
        var bin = Path.Combine(files.Root, "ninfer-serve.exe");
        var dll = Path.Combine(files.Root, "backend.dll");
        var sums = Path.Combine(files.Root, "SHA256SUMS.txt");
        static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        var inventory = $"{Hash("serve")}  ninfer-serve.exe\n{Hash("base")}  backend.dll\n";
        var build = SongClipWaveCutPackage.Latest with { ServerHash = Hash("serve"), InventoryHash = Hash(inventory) };
        Task<bool> Check() => SongClipWaveCut.VerifyRuntimeAsync(files.Root, build, default);
        await File.WriteAllTextAsync(bin, "serve");
        await File.WriteAllTextAsync(sums, inventory);
        Assert.IsFalse(await Check());
        await File.WriteAllTextAsync(dll, "fake");
        Assert.IsFalse(await Check());
        await File.WriteAllTextAsync(dll, "base");
        Assert.IsTrue(await Check());
        using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.IsTrue(await Check());
        ComponentAudit.Invalidate(files.Root);
        using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => Check());
        Assert.IsTrue(await Check());
        var stamp = File.GetLastWriteTimeUtc(dll);
        await File.WriteAllTextAsync(dll, "fake");
        File.SetLastWriteTimeUtc(dll, stamp.AddSeconds(3));
        Assert.IsFalse(await Check());
        await File.WriteAllTextAsync(dll, "base");
        Assert.IsTrue(await Check());
        await File.WriteAllTextAsync(sums, inventory.Replace("backend.dll", "../escape"));
        Assert.IsFalse(await Check());
        await File.WriteAllTextAsync(sums, inventory);
        File.Delete(dll);
        Assert.IsFalse(await Check());
    }

    [TestMethod, DataRow(135), DataRow(259), DataRow(260), DataRow(329)]
    public void NativeModelPathsAndProcessDirectoryHaveSeparateWindowsLimits(int length)
    {
        using var files = new MusicProjectTests.Files();
        var prefix = Path.GetPathRoot(files.Root)! + @"Мои модели\";
        var path = prefix + new string('я', length - prefix.Length - 90) + @"\"
            + new string('ю', 45) + @"\" + new string('ф', 43);
        Assert.AreEqual(length, path.Length);
        var native = SongClipWaveCut.NativePath(path);
        Assert.AreEqual(length < 248 ? path : @"\\?\" + path, native);
        Assert.AreEqual(native, SongClipWaveCut.NativePath(native));
        var build = SongClipWaveCutPackage.Latest;
        var runtime = SongClipWaveCut.RuntimeDirectory(Path.GetDirectoryName(path)!, build);
        Assert.IsLessThan(260, Path.Combine(runtime, build.Folder, "ninfer-serve.exe").Length);
    }

    private sealed class MissingSource : HttpMessageHandler
    {
        public CancellationTokenSource? Cancel { get; init; }
        public List<(string Url, long? Offset)> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add((request.RequestUri!.AbsoluteUri, request.Headers.Range?.Ranges.First().From));
            Cancel?.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
