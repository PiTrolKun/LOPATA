using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipUltraImprovementsTests
{
    [TestMethod]
    [DataRow("SS12", 1, 3, false, false)]
    [DataRow("RV91C", 0, 0, false, false)]
    [DataRow("RG91", 1, 3, true, false)]
    [DataRow("RV91", 1, 8, true, true)]
    public void IsolateNewAttemptsAndBindOnlySelectedComponents(string profile, int revision,
        int scripts, bool was, bool restore)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var settings = SongClipUltra.Create(profile, 1920, 1080);
        var old = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "song.wav", "", "Fixture", "", "", SongClipProject.DefaultDenoSettings() with { Deno = settings },
            files.Root, 4)
        {
            Model = H3MusicRunner.ModelId, References = [], PlanningVersion = 1, DenoRevision = 1,
            UltraMotionRevision = SongClipUltraMotion.RevisionFor(profile)
        };
        var current = SongClipDeno.ForNewAttempt(old);
        SongClipUltra.Validate(current);
        Assert.AreEqual(revision, current.UltraImprovementRevision);
        Assert.AreEqual(revision, JsonSerializer.Deserialize<SongClipAttempt>(
            JsonSerializer.Serialize(current))!.UltraImprovementRevision);
        Assert.IsFalse(JsonSerializer.SerializeToElement(old).TryGetProperty("UltraImprovementRevision", out _));
        Assert.AreEqual(3, H3MontageBinding.UltraAdapters(old).Length);
        Assert.AreEqual(3 + scripts, H3MontageBinding.UltraAdapters(current).Length);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipUltra.Validate(current with { UltraImprovementRevision = revision + 1 }));
        var variant = SongClipVariantCatalog.Current(old.Model, old.Settings.Motion.Mode);
        var before = SongClipAutomaticPreparation.CardsFor(old, variant);
        var after = SongClipAutomaticPreparation.CardsFor(current, variant);
        var added = after.Where(c => !before.Any(b => b.ModelArtifactId == c.ModelArtifactId)).ToArray();
        Assert.AreEqual(was, added.Any(c => c.ModelArtifactId == SongClipUltraImprovements.WasId));
        Assert.AreEqual(restore, added.Any(c => c.ModelArtifactId == SongClipUltraImprovements.RestoreId));
        Assert.AreEqual((was ? 1 : 0) + (restore ? 1 : 0), added.Length);
        if (revision == 0) Assert.AreEqual(old, current);
        var request = new JsonObject();
        SongClipUltraImprovements.Bind(request, current, profile);
        Assert.AreEqual(was, request.ContainsKey("ultraWas"));
        Assert.AreEqual(restore, request.ContainsKey("ultraRestore"));
        if (restore)
        {
            var restoreFiles = SongClipVariantCatalog.Files([SongClipUltraImprovements.Restore(files.Root)]);
            var paths = request["ultraRestore"]!.AsObject();
            Assert.AreEqual(restoreFiles.Length, paths.Count);
            foreach (var file in restoreFiles)
            {
                var entry = paths.Single(p => p.Value!["path"]!.GetValue<string>() == file.Path);
                Assert.AreEqual(file.File.Sha256, entry.Value!["sha256"]!.GetValue<string>());
            }
            Assert.IsTrue(new[] { "vovr", "dino", "features", "dit", "encoder", "decoder", "face", "pose", "yunet" }.All(paths.ContainsKey));
        }
        var note = SongClipUltra.Provenance(settings, null, revision);
        Assert.AreEqual(restore, note.Contains("VOVR V1", StringComparison.Ordinal));
        Assert.AreEqual(was, note.Contains("WAS r16", StringComparison.Ordinal));
        var catalog = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"), files.File("receipts.json"));
        foreach (var card in added)
        {
            var entry = catalog.Entries.Single(e => e.Id == card.ModelArtifactId);
            Assert.AreEqual(card.Revision, entry.Version);
            Assert.AreEqual(card.SourcePage, entry.Source);
            Assert.AreEqual("download", entry.Delivery);
            Assert.IsTrue(card.Files.All(f => f.SizeBytes > 0 && f.Sha256.Length == 64 && f.SourceUrl.StartsWith("https://", StringComparison.Ordinal)));
        }
        Assert.IsTrue(H3DenoMemory.IsRenderer(SongClipUltraImprovements.Worker));
        Assert.IsNotNull(SongClipLivePreview.WorkerArguments(files.Root, SongClipUltraImprovements.Worker, null, "request.json"));
    }
}
