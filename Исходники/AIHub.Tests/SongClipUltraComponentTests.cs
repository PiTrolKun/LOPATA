using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SongClipUltraComponentTests
{
    [TestMethod]
    public void CompleteKitReusesFl2vaAndAddsOnlyThePinnedAdapter()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var root = files.File("models");
        var kit = SongClipUltraComponents.Cards(root);
        var basis = SongClipVariantCatalog.Cards(SongClipDeno.Mode, root, denoAccelerated: true);
        Assert.AreEqual(basis.Length + 2, kit.Length);
        Assert.AreEqual(kit.Sum(card => card.Files.Count), SongClipVariantCatalog.DescribeFiles(kit).Length);
        Assert.IsFalse(basis.Any(card => card.ModelArtifactId is GeekatplayComponents.ModelId or SongClipUltraComponents.AdapterId));
        Assert.IsFalse(kit.Any(card => card.ModelArtifactId is GeekatplayComponents.SourceId or "song-clip-glitch-sdxl"));
        var fl = kit.Single(card => card.ModelArtifactId == GeekatplayComponents.ModelId);
        var adapter = kit.Single(card => card.ModelArtifactId == SongClipUltraComponents.AdapterId);
        Assert.AreEqual(20970379616L, fl.TotalBytes);
        Assert.AreEqual(1956195288L, adapter.TotalBytes);
        Assert.AreEqual(GeekatplayComponents.Fl2va(root).Files.Single().Sha256, fl.Files.Single().Sha256);
        Assert.AreEqual("25f9af42427b4301ebb4eadf8a67f862e79b98ca7408fd87ceb22b2eae92cf51", adapter.Files.Single().Sha256);
        Assert.AreEqual("f81f29e4daed980eaf70ca3c653257911f780d6d", adapter.Revision);
        Assert.AreEqual($"https://huggingface.co/{adapter.RepositoryId}/resolve/{adapter.Revision}/{adapter.Files.Single().RelativePath}",
            adapter.Files.Single().SourceUrl);
        var catalog = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"), files.File("receipts.json"));
        var terms = catalog.Entries.Single(entry => entry.Id == adapter.ModelArtifactId);
        Assert.AreEqual(adapter.Revision, terms.Version);
        Assert.AreEqual(adapter.SourcePage, terms.Source);
        Assert.AreEqual("download", terms.Delivery);
        Assert.IsFalse(terms.Basic);
        Assert.IsTrue(kit.All(card => catalog.Entries.Any(entry => entry.Id == card.ModelArtifactId)));
    }

    [TestMethod]
    [DataRow("SS12", false, false)]
    [DataRow("RV91C", true, false)]
    [DataRow("RG91", true, true)]
    [DataRow("RV91", true, true)]
    public void AttemptRequiresOnlyTheModelsItWillUse(string profile, bool fl2va, bool adapter)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var settings = SongClipProject.DefaultDenoSettings() with { Deno = SongClipUltra.Create(profile, 3840, 2160) };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "attachments/song.wav", "", "ULTRA", "", "", settings, files.Root, 8)
            { Model = H3MusicRunner.ModelId, DenoRevision = 1 };
        var cards = SongClipAutomaticPreparation.CardsFor(attempt, SongClipVariantCatalog.Default);
        Assert.AreEqual(fl2va, cards.Any(card => card.ModelArtifactId == GeekatplayComponents.ModelId));
        Assert.AreEqual(adapter, cards.Any(card => card.ModelArtifactId == SongClipUltraComponents.AdapterId));
        Assert.IsTrue(cards.Any(card => card.ModelArtifactId == SongClipDenoComponents.SolTorchId));
        Assert.IsFalse(cards.Any(card => card.ModelArtifactId == SongClipDenoCodecOpsd.ComponentId));
        Assert.Throws<InvalidDataException>(() => SongClipUltraComponents.Extras(files.Root, "unknown"));
    }

    [TestMethod]
    public void LegacyRemovalProtectsRegisteredUltraKit()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var root = files.File("models");
        var store = new ManagedModelLibraryStore(files.File("library"));
        foreach (var path in new[] { SongClipUltraComponents.Fl2vaPath(root), SongClipUltraComponents.AdapterPath(root) })
        {
            Assert.IsTrue(path.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1]);
        }
        var plan = SongClipComponentRemoval.Plan(root, [PiH3Components.VariantId, SongClipDeno.Mode], store);
        Assert.Contains(SongClipUltra.Title, plan.ProtectedBy);
        Assert.IsTrue(plan.Keep.Any(file => file.Card.ModelArtifactId == GeekatplayComponents.ModelId));
        Assert.IsFalse(plan.Remove.Any(file => file.Card.ModelArtifactId is GeekatplayComponents.ModelId or SongClipUltraComponents.AdapterId));
        Assert.Contains(SongClipUltra.Title, SongClipComponentRemoval.PlanBase(root, store).Affected);
    }

    [TestMethod]
    public async Task MandatoryFirstAuditThenPresenceWithAuditOffAndInvalidationAfterReinstall()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: false);
        var store = new ManagedModelLibraryStore(files.File("library"));
        var root = files.File("models");
        var card = new ManagedModelArtifactCard
        {
            ModelArtifactId = SongClipUltraComponents.AdapterId, Revision = "test", IsManaged = true,
            Origin = ManagedModelOrigins.PredefinedScenario, Role = ManagedModelRoles.Tool,
            InstallDirectory = Path.Combine(root, "fixture"), ModelsRoot = root,
            Files = [new() { RelativePath = "adapter.bin", SizeBytes = 3, Sha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })) }]
        };
        Directory.CreateDirectory(card.InstallDirectory);
        var path = Path.Combine(card.InstallDirectory, card.Files.Single().RelativePath);
        Task Verify() => SongClipUltraComponents.VerifyCardsAsync([card], 1, CancellationToken.None, store);
        File.WriteAllBytes(path, [9, 9, 9]);
        var error = await Assert.ThrowsAsync<SongClipUltraComponents.Damaged>(Verify);
        Assert.AreEqual(card.ModelArtifactId, error.Card.ModelArtifactId);
        Assert.AreEqual("adapter.bin", error.File?.RelativePath);
        File.WriteAllBytes(path, [1, 2, 3]);
        await Verify();
        File.WriteAllBytes(path, [9, 9, 9]);
        await Verify();
        ComponentAudit.Invalidate(card.InstallDirectory);
        await Assert.ThrowsAsync<SongClipUltraComponents.Damaged>(Verify);
        File.WriteAllBytes(path, [1, 2, 3]);
        await Verify();
        File.WriteAllBytes(path, [9, 9, 9]);
        using (ComponentAudit.UseTestStore(files.File("audit"), enabled: true))
            await Assert.ThrowsAsync<SongClipUltraComponents.Damaged>(Verify);
        File.Delete(path);
        await Assert.ThrowsAsync<SongClipUltraComponents.Damaged>(Verify);
    }
}
