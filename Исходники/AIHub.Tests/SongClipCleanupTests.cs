using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipCleanupTests
{
    [TestMethod]
    public async Task FailedPublishKeepsWorkAndOnlySavedResultAllowsCleanup()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var location = new StorageLocationSettings { Path = files.Root, LimitGb = 0.000001 };
        var settings = new StorageCategorySettings { Locations = [location] };
        using var storage = ManagedWorkStorage.Use(new(Path.Combine(files.Root, "profile"), () => settings));
        var store = new SongClipStore();
        var project = new SongClipProject();
        var (work, result) = CreateAttempt(store, project);
        var source = Path.Combine(work, "clip.mp4");
        var snapshotPath = Path.Combine(work, "snapshot.json");
        var snapshot = File.ReadAllBytes(snapshotPath);
        var expected = File.ReadAllBytes(source);
        project.PendingAttemptId = result.Id;
        store.Save(project);

        var collision = Path.Combine(store.Folder(project.Id), "results", result.Id + ".mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(collision)!);
        File.WriteAllText(collision, "Unexpected contents");
        await Assert.ThrowsAsync<IOException>(() => store.PublishAsync(project.Id, result, default));
        Assert.IsTrue(File.Exists(source));
        Assert.IsTrue(Directory.Exists(Path.Combine(work, "chunks")));

        File.Delete(collision);
        var published = await store.PublishAsync(project.Id, result, default);
        Assert.IsFalse(store.ReleasePublished(project.Id, published));
        Assert.IsTrue(File.Exists(source));
        project.Results.Add(published);
        store.Save(project);
        Assert.IsFalse(store.ReleasePublished(project.Id, published));
        Assert.IsTrue(File.Exists(source));

        project.PendingAttemptId = "";
        store.Save(project);
        Assert.IsTrue(store.ReleasePublished(project.Id, published));
        Assert.IsTrue(store.ReleasePublished(project.Id, published));
        CollectionAssert.AreEqual(new[] { "snapshot.json" }, Directory.GetFileSystemEntries(work).Select(Path.GetFileName).ToArray());
        CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(snapshotPath));
        CollectionAssert.AreEqual(expected, File.ReadAllBytes(store.Resolve(project.Id, published.File)));
    }

    [TestMethod]
    public void OlderProjectKeepsItsResultInsideTheAttempt()
    {
        using var files = new MusicProjectTests.Files();
        var store = new SongClipStore(files.Root);
        var project = new SongClipProject();
        var (work, result) = CreateAttempt(store, project);
        var output = store.Resolve(project.Id, result.File);
        var expected = File.ReadAllBytes(output);
        project.Results.Add(result);
        store.Save(project);

        Assert.IsTrue(store.ReleasePublished(project.Id, result));
        Assert.IsFalse(Directory.Exists(Path.Combine(work, "chunks")));
        Assert.IsTrue(File.Exists(Path.Combine(work, "snapshot.json")));
        CollectionAssert.AreEqual(expected, File.ReadAllBytes(output));
    }

    [TestMethod]
    public void MissingResultAndMismatchedSnapshotLeaveWorkAvailable()
    {
        using var files = new MusicProjectTests.Files();
        var store = new SongClipStore(files.Root);
        var project = new SongClipProject();
        var (work, result) = CreateAttempt(store, project);
        var published = result with { File = $"results/{result.Id}.mp4" };
        project.Results.Add(published);
        store.Save(project);

        Assert.IsFalse(store.ReleasePublished(project.Id, published));
        Assert.IsTrue(Directory.Exists(Path.Combine(work, "chunks")));

        var output = store.Resolve(project.Id, published.File);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.Copy(store.Resolve(project.Id, result.File), output);
        File.WriteAllText(Path.Combine(work, "snapshot.json"), "{}");
        Assert.IsFalse(store.ReleasePublished(project.Id, published));
        Assert.IsTrue(Directory.Exists(Path.Combine(work, "chunks")));
    }

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void StorageMessagesNameTheCorrectSettingInBothLanguages(string language)
    {
        var dictionary = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Localization", language + ".json")))!;
        var path = Path.Combine(Path.GetTempPath(), "clip-results");
        var address = new WorkspaceCapacityException(WorkspaceCapacityLimit.Address, path, 1_000_000_000, 0);
        var total = new WorkspaceCapacityException(WorkspaceCapacityLimit.Total, path, 1_000_000_000, 0);
        var disk = new WorkspaceCapacityException(WorkspaceCapacityLimit.Disk, path, 1_000_000_000, 0);

        Assert.Contains(path, address.Localize(key => dictionary[key]));
        Assert.Contains(dictionary["Setup.LocationLimitLabel"], address.Localize(key => dictionary[key]));
        Assert.Contains(dictionary["Setup.TotalLimitGb"], total.Localize(key => dictionary[key]));
        Assert.DoesNotContain(dictionary["Setup.LocationLimitLabel"], disk.Localize(key => dictionary[key]));
        Assert.AreNotEqual(address.StatusKey, total.StatusKey);
        Assert.AreNotEqual(total.StatusKey, disk.StatusKey);
        Assert.IsTrue(new[] { address, total, disk }.All(error => dictionary.ContainsKey(error.StatusKey)));
    }

    private static (string Work, SongClipResult Result) CreateAttempt(SongClipStore store, SongClipProject project)
    {
        var id = Guid.NewGuid().ToString("N");
        var attempt = new SongClipAttempt(id, project.Id, "", "", "", "", "", new(), "", 1);
        store.EnsureAttemptSnapshot(attempt);
        var work = store.Resolve(project.Id, $"attempts/{id}");
        Directory.CreateDirectory(Path.Combine(work, "chunks", "nested"));
        File.WriteAllText(Path.Combine(work, "chunks", "nested", "frame.bin"), "intermediate");
        File.WriteAllBytes(Path.Combine(work, "clip.mp4"), new byte[4096]);
        return (work, new(id, $"attempts/{id}/clip.mp4", "h3_music_context", 1, DateTimeOffset.UtcNow));
    }
}
