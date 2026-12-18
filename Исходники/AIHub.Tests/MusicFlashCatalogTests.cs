using System.IO;
using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashCatalogTests
{
    private const string Variation = MusicFlashCatalog.Variation;

    [TestMethod]
    public void StandaloneFlashHasPinnedBf16FilesAndSeparateAcknowledgements()
    {
        using var files = new MusicProjectTests.Files();
        var root = Path.Combine(files.Root, "Мои модели");
        var card = MusicModelVariants.Cards(root, Variation).Single();
        Assert.AreEqual(Path.Combine(root, "Music", "ace-flash", MusicFlashCatalog.ModelRevision[..12]), card.InstallDirectory);
        Assert.AreEqual(card.InstallDirectory, MusicModelVariants.Artifact(root, Variation, MusicModelVariants.Decoder(Variation)));
        Assert.AreEqual(10_534_333_088L, card.TotalBytes);
        CollectionAssert.AreEquivalent(new[] { MusicFlashCatalog.LmFile, MusicFlashCatalog.DitFile, MusicFlashCatalog.DecoderFile },
            card.Files.Select(f => f.RelativePath).ToArray());
        foreach (var file in card.Files)
        {
            Assert.HasCount(32, Convert.FromHexString(file.Sha256));
            Assert.AreEqual($"https://huggingface.co/{card.RepositoryId}/resolve/{card.Revision}/{file.RelativePath}", file.SourceUrl);
        }
        var licenses = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"), Path.Combine(files.Root, "consent.json"));
        var ids = MusicModelVariants.GenerationComponents(Variation);
        CollectionAssert.AreEquivalent(new[] { Variation, MusicFlashCatalog.RuntimeId }, ids.ToArray());
        foreach (var id in ids)
        {
            var entry = licenses.Entries.Single(e => e.Id == id);
            Assert.IsFalse(entry.Basic);
            Assert.AreEqual(id == Variation ? card.Revision : MusicFlashCatalog.RuntimeRevision, entry.Version);
            Assert.HasCount(32, Convert.FromHexString(entry.Terms));
            foreach (var path in entry.Texts)
                Assert.IsTrue(File.Exists(Path.Combine(AppContext.BaseDirectory, "Licenses", path)), path);
        }
    }

    [TestMethod]
    public void FlashPresetsPreserveSeedsAndOnlyTuneSupportedSamplingStages()
    {
        var settings = MusicModelVariants.Defaults(Variation);
        settings.Validate();
        Assert.AreEqual(1, settings.Integer("preview"));
        Assert.AreEqual(600, MusicDurationPolicy.MaximumManualSeconds(Variation));
        Assert.AreEqual("off", settings.Cot);
        Assert.IsFalse(MusicTuningProfile.Position(settings).CompositionEnabled);
        settings.Values["abc"] = 1;
        settings.Values["lm_seed"] = 13;
        settings.Values["seed"] = 17;
        Assert.AreEqual("full", settings.Cot);
        var moved = MusicTuningProfile.Move(settings, -1, 1);
        Assert.AreEqual(.55, moved.Get("abc_sampling.temperature"));
        Assert.AreEqual(200, moved.Integer("semantic_sampling.top_k"));
        Assert.IsFalse(MusicTuningProfile.Position(settings, suppliedPlan: true).CompositionEnabled);
        var ordinary = MusicTuningRecipes.Ordinary(moved);
        ordinary.Validate();
        Assert.IsTrue(ordinary.SameAs(settings));
        Assert.IsFalse(ordinary.Values.ContainsKey("cfg_scale"));
        using var files = new MusicProjectTests.Files();
        var path = Path.Combine(files.Root, "настройки.json");
        var preset = ModelExpertPresets.Create("Вальс", moved, "Expert");
        ModelExpertPresets.Export(path, preset);
        Assert.IsTrue(ModelExpertPresets.Import(path).Settings.SameAs(moved));
        Assert.Throws<InvalidDataException>(() => ModelExpertPresets.Validate(preset with { SchemaVersion = 3 }));
        Assert.Throws<InvalidDataException>(() => MusicModelVariants.Transfer(moved, MusicStudioRuntime.Variation));
    }

    [TestMethod]
    [DataRow("steps", 0d)]
    [DataRow("bpm", 0d)]
    [DataRow("sampler", 2d)]
    [DataRow("lm_seed", 0.5d)]
    [DataRow("preview", -1d)]
    [DataRow("abc_sampling.top_p", double.NaN)]
    [DataRow("semantic_sampling.top_k", 1001d)]
    [DataRow("cfg_scale", 1d)]
    public void RejectsUnsupportedSettings(string key, double value)
    {
        var settings = MusicFlashCatalog.Defaults();
        settings.Values[key] = value;
        Assert.Throws<InvalidDataException>(() => settings.Validate());
    }

    [TestMethod]
    public async Task RemovingFlashKeepsOtherFilesAndInvalidatesQuickAudit()
    {
        using var files = new MusicProjectTests.Files();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), enabled: false);
        var store = new ManagedModelLibraryStore(Path.Combine(files.Root, "library"));
        var root = Path.Combine(files.Root, "Мои модели с пробелами");
        var card = MusicFlashCatalog.Cards(root).Single();
        Directory.CreateDirectory(card.InstallDirectory);
        var other = Path.Combine(card.InstallDirectory, "other.txt");
        File.WriteAllText(other, "keep");
        byte[] content = [1, 2, 3];
        foreach (var f in card.Files)
        {
            f.SizeBytes = content.Length;
            f.Sha256 = Convert.ToHexString(SHA256.HashData(content));
            File.WriteAllBytes(Path.Combine(card.InstallDirectory, f.RelativePath), content);
        }
        store.Upsert(card);
        using var acquisition = new ManagedModelAcquisitionService(store);
        async Task<string> Status() => (await acquisition.VerifyAsync(Variation, null, CancellationToken.None)).Status;
        Assert.AreEqual(ManagedModelStatuses.Installed, await Status());
        File.WriteAllBytes(Path.Combine(card.InstallDirectory, MusicFlashCatalog.DitFile), [0, 0, 0]);
        Assert.AreEqual(ManagedModelStatuses.Installed, await Status());
        var removal = new MusicModelRemovalService(store, new NullModelUsageGuard());
        var plan = removal.Preview(Variation, [root]);
        Assert.AreEqual(9L, removal.Remove(plan));
        Assert.AreEqual("keep", File.ReadAllText(other));
        foreach (var file in card.Files)
            File.WriteAllBytes(Path.Combine(card.InstallDirectory, file.RelativePath), [0, 0, 0]);
        Assert.AreEqual(ManagedModelStatuses.Corrupted, await Status());
    }
}
