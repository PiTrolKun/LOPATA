using System.IO;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class MusicFlashCompatibilityTests
{
    // Use the serialized values from 0.11.68 so a later catalog update cannot silently change this case.
    private const string OldFlash = "83c10ad23774d71cc6796581c319b613bd7d42c3";

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OpenLastBuildWithoutRewritingTheJobAndRejectMixedPacks(bool hybrid)
    {
        using var files = new MusicProjectTests.Files();
        var jobs = new MusicGenerationJobs(Path.Combine(files.Root, "jobs"));
        var options = hybrid ? MusicHybridSettings.Defaults() : MusicFlashCatalog.Defaults();
        var job = jobs.Create(files.Root, files.Root, "Song", 1, 60, "jazz", "Лето", expert: options);
        var revision = hybrid ? OldFlash + "+" + MusicFtwCatalog.RuntimeRevision : OldFlash;
        var old = job with { RuntimeRevision = revision, RuntimePack = hybrid ? job.RuntimePack : OldFlash };
        Assert.AreNotEqual(revision, job.RuntimeRevision);
        jobs.Save(old);
        var path = Path.Combine(jobs.Folder(old.Id), "job.json");
        var before = File.ReadAllBytes(path);
        var read = jobs.Load(old.Id);
        Assert.AreEqual(revision, read.RuntimeRevision);
        Assert.AreEqual(old.RuntimePack, read.RuntimePack);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Assert.ThrowsExactly<InvalidDataException>(() => jobs.Save(old with { RuntimePack = hybrid ? OldFlash : job.RuntimePack }));
        Assert.ThrowsExactly<InvalidDataException>(() => jobs.Save(old with { RuntimeRevision = revision + "!" }));
        Assert.ThrowsExactly<InvalidDataException>(() => jobs.Save(old with { ModelRevision = "other" }));
        if (!hybrid)
        {
            Assert.ThrowsExactly<InvalidDataException>(() => jobs.Save(job with { RuntimePack = OldFlash }));
            Assert.ThrowsExactly<InvalidDataException>(() => jobs.Save(old with { RuntimePack = "other", RuntimeRevision = "other" }));
        }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }
}
