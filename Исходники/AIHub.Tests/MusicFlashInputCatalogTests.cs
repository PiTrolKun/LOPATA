using System.IO;
using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashInputCatalogTests
{
    [TestMethod]
    public void InputWeightsArePinnedAndSeparateFromOrdinaryGeneration()
    {
        using var files = new MusicProjectTests.Files();
        var card = MusicFlashInputCatalog.Card(files.Root);
        var main = MusicModelVariants.Cards(files.Root, MusicFlashCatalog.Variation).Single();
        Assert.AreEqual(MusicFlashInputCatalog.Id, card.ModelArtifactId);
        Assert.AreNotEqual(main.ModelArtifactId, card.ModelArtifactId);
        Assert.IsFalse(MusicFlashCatalog.Components.Contains(card.ModelArtifactId));
        Assert.AreEqual(10_534_333_088L, main.TotalBytes);
        Assert.AreEqual(main.RepositoryId, card.RepositoryId);
        Assert.AreEqual(main.Revision, card.Revision);
        Assert.AreEqual(Path.Combine(files.Root, "Music", "ace-flash-input", card.Revision[..12]), card.InstallDirectory);
        Assert.AreEqual(441_178_496L, card.TotalBytes);
        CollectionAssert.AreEquivalent(new[] { MusicFlashInputCatalog.EncoderFile, MusicFlashInputCatalog.TokenizerFile },
            card.Files.Select(f => f.RelativePath).ToArray());
        foreach (var file in card.Files)
        {
            Assert.IsTrue(file.IsRequired);
            Assert.HasCount(32, Convert.FromHexString(file.Sha256));
            Assert.AreEqual($"https://huggingface.co/{card.RepositoryId}/resolve/{card.Revision}/{file.RelativePath}", file.SourceUrl);
        }
        var licenses = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"), Path.Combine(files.Root, "receipts.json"));
        var license = licenses.Entries.Single(entry => entry.Id == card.ModelArtifactId);
        Assert.AreEqual(card.Revision, license.Version);
        Assert.IsFalse(license.Basic);
        Assert.HasCount(32, Convert.FromHexString(license.Terms));
    }

    [TestMethod]
    public async Task DeclinedInputLicenseStopsBeforeRegistrationOrDownload()
    {
        using var files = new MusicProjectTests.Files();
        var store = new ManagedModelLibraryStore(Path.Combine(files.Root, "library"));
        var previous = ComponentLicenseGate.ConfirmAsync;
        try
        {
            ComponentLicenseGate.ConfirmAsync = (ids, _) =>
            {
                Assert.AreEqual(MusicFlashInputCatalog.Id, ids.Single());
                throw new OperationCanceledException();
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                MusicFlashInputCatalog.PrepareAsync(store, files.Root, true, null, default));
            Assert.IsNull(store.Load(MusicFlashInputCatalog.Id));
        }
        finally { ComponentLicenseGate.ConfirmAsync = previous; }
    }

    [TestMethod]
    public async Task CheckOnlyReportsMissingWeightsWithoutDownloadingOrChangingMainCard()
    {
        using var files = new MusicProjectTests.Files();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), enabled: false);
        var store = new ManagedModelLibraryStore(Path.Combine(files.Root, "library"));
        var main = store.Upsert(MusicFlashCatalog.Cards(files.Root).Single());
        var reports = new List<ComponentDownloadProgress>();
        await Assert.ThrowsAsync<IOException>(() => MusicFlashInputCatalog.PrepareAsync(store, files.Root, false,
            new InlineProgress<ComponentDownloadProgress>(reports.Add), default));
        var card = store.Load(MusicFlashInputCatalog.Id);
        Assert.IsNotNull(card);
        Assert.AreEqual(ManagedModelStatuses.FilesRemoved, card.Status);
        Assert.IsFalse(Directory.Exists(card.InstallDirectory));
        Assert.IsTrue(reports.Any(p => p.ComponentId == card.ModelArtifactId && p.TotalBytes == card.TotalBytes));
        Assert.AreEqual(main.TotalBytes, store.Load(main.ModelArtifactId)!.TotalBytes);
    }

    [TestMethod]
    [DataRow(259, false)]
    [DataRow(260, true)]
    [DataRow(328, false)]
    public async Task BothWeightsAreAuditedAndReadableAtWindowsPathBoundaries(int length, bool enabled)
    {
        using var files = new MusicProjectTests.Files();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), enabled);
        var store = new ManagedModelLibraryStore(Path.Combine(files.Root, "library"));
        var prefix = Path.Combine(files.Root, "Мои модели ");
        var path = Path.Combine(MusicFlashInputCatalog.Card(prefix).InstallDirectory, MusicFlashInputCatalog.EncoderFile);
        var card = MusicFlashInputCatalog.Card(prefix + new string('я', length - path.Length));
        Assert.AreEqual(length, Path.Combine(card.InstallDirectory, MusicFlashInputCatalog.EncoderFile).Length);
        Directory.CreateDirectory(card.InstallDirectory);
        foreach (var file in card.Files)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(file.RelativePath);
            file.SizeBytes = bytes.Length;
            file.Sha256 = Convert.ToHexString(SHA256.HashData(bytes));
            File.WriteAllBytes(MusicFlashWorker.NativePath(Path.Combine(card.InstallDirectory, file.RelativePath)), bytes);
        }
        store.Upsert(card);
        using var acquisition = new ManagedModelAcquisitionService(store);
        async Task<string> Status() => (await acquisition.VerifyAsync(card.ModelArtifactId, null, default)).Status;
        Assert.AreEqual(ManagedModelStatuses.Installed, await Status());
        File.WriteAllBytes(Path.Combine(card.InstallDirectory, MusicFlashInputCatalog.TokenizerFile), [0]);
        if (!enabled) Assert.AreEqual(ManagedModelStatuses.Installed, await Status());
        ComponentAudit.Invalidate(card.InstallDirectory);
        Assert.AreEqual(ManagedModelStatuses.Corrupted, await Status());
    }
}
