using System.Security.Cryptography;
using System.Text;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class IdeogramLicenseTests
{
    [TestMethod]
    public void OptionalDownloadsMatchThePinnedSourcesAndTerms()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var catalog = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"), files.File("receipts.json"));
        var entries = catalog.Entries.Where(e => e.Id.StartsWith("generation-ideogram46-", StringComparison.Ordinal))
            .ToDictionary(e => e.Id);
        var artifacts = ImageGenerationCatalog.Manifest.Artifacts
            .Where(a => a.Id.StartsWith("generation-ideogram46-", StringComparison.Ordinal)).ToArray();
        CollectionAssert.AreEquivalent(new[] { "generation-ideogram46-base", "generation-ideogram46-vae",
            "generation-ideogram46-comfy", "generation-ideogram46-realism" }, entries.Keys.ToArray());
        CollectionAssert.AreEquivalent(artifacts.Select(a => a.Id).ToArray(), entries.Keys.ToArray());
        foreach (var artifact in artifacts)
        {
            var entry = entries[artifact.Id];
            Assert.IsFalse(entry.Basic);
            Assert.AreEqual("download", entry.Delivery);
            Assert.AreEqual(artifact.Revision, entry.Version);
            Assert.AreEqual(artifact.License, entry.License);
            Assert.EndsWith($"/{artifact.Repository}/tree/{artifact.Revision}", entry.Source);
            var text = entry.License + entry.Ru + entry.En + string.Concat(entry.Texts.Select(catalog.ReadText));
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))), entry.Terms, artifact.Id);
        }

        var model = entries["generation-ideogram46-base"];
        Assert.Contains("ausboss/Ideogram-4.6-dev-Comfy", model.Source);
        Assert.Contains("texts/Ideogram-4.6.txt", model.Texts);
        Assert.Contains("texts/Ideogram-4.6-NOTICE.txt", model.Texts);
        Assert.Contains("Copyright © Ideogram, Inc.", catalog.ReadText("texts/Ideogram-4.6-NOTICE.txt"));
        Assert.AreEqual("CC-BY-4.0", entries["generation-ideogram46-realism"].License);
        Assert.AreEqual("RazzzHF", entries["generation-ideogram46-realism"].Author);
    }

    [TestMethod]
    public async Task AcknowledgingBaseDoesNotCoverRealismAdapter()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var catalog = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"), files.File("receipts.json"));
        const string baseModel = "generation-ideogram46-base";
        const string realism = "generation-ideogram46-realism";
        await catalog.EnsureAsync([baseModel], _ => Task.FromResult(true), default);
        await Assert.ThrowsAsync<OperationCanceledException>(() => catalog.EnsureAsync([baseModel, realism], pending =>
        {
            Assert.AreEqual(realism, pending.Single().Id);
            return Task.FromResult(false);
        }, default));
        Assert.AreEqual(baseModel, catalog.ReadReceipts().Single().Id);
    }
}
