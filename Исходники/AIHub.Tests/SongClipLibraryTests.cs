using System.IO;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipLibraryTests
{
    private static SongClipProject NewProject()
    {
        var p = SongClipProject.CreateDraft();
        p.Name = "Проект • июнь";
        return p;
    }

    private static SongClipAttempt Next(SongClipProject project) => new(Guid.NewGuid().ToString("N"),
        project.Id, project.Song, "", project.Name, "", "", project.Settings, "", 1)
    { Model = project.Model };

    private static SongClipResult Finish(SongClipProject p, SongClipAttempt a)
    {
        var result = new SongClipResult(a.Id, $"results/{a.Id}.mp4", a.Model, 60, DateTimeOffset.UtcNow)
        { GeneratedWith = MusicSongMetadata.AppVersion };
        p.Results.Add(result);
        p.RecordRun(a, "ready");
        p.PendingAttemptId = "";
        return result;
    }

    [TestMethod]
    public void LatestGenerationWinsOverPastExportsAndIntermediateCopies()
    {
        var p = NewProject();
        Assert.AreEqual(1, p.LibraryVersion);
        Assert.AreEqual(ClipLibraryStatus.Draft, SongClipLibraryEntry.Describe(p).Status);
        var first = Next(p);
        Finish(p, first);
        var ready = SongClipLibraryEntry.Describe(p);
        Assert.AreEqual(ClipLibraryStatus.Ready, ready.Status);
        Assert.IsFalse(ready.LegacyExport);
        Assert.AreEqual(MusicSongMetadata.AppVersion, ready.Run?.Version);
        Assert.AreEqual(Environment.MachineName, ready.Run?.Computer);
        p.MarkExported(first.Id, false);
        Assert.AreEqual(ClipLibraryStatus.Completed, SongClipLibraryEntry.Describe(p).Status);
        var second = Next(p);
        p.PendingAttemptId = second.Id;
        p.RecordRun(second, "running");
        var state = new BackgroundOperationState { Kind = SongClipAttempt.Kind, Project = p.Id, Title = p.Name };
        Assert.AreEqual(ClipLibraryStatus.Running, SongClipLibraryEntry.Describe(p, state).Status);
        var pause = SongClipLibraryEntry.Describe(p, state with { Phase = BackgroundOperationPhase.Paused });
        Assert.IsTrue(pause.Protected);
        Assert.AreEqual(ClipLibraryStatus.Paused, pause.Status);
        p.MarkExported(second.Id, true);
        p.RecordRun(second, "failed");
        Assert.IsTrue(SongClipLibraryEntry.Describe(p).Intermediate);
        Assert.AreEqual(ClipLibraryStatus.Failed, SongClipLibraryEntry.Describe(p).Status);
        p.RecordRun(second, "stopped");
        p.PendingAttemptId = "";
        Assert.AreEqual(ClipLibraryStatus.Stopped, SongClipLibraryEntry.Describe(p).Status);
        Finish(p, second);
        p.MarkExported(first.Id, false);
        Assert.AreEqual(ClipLibraryStatus.Ready, SongClipLibraryEntry.Describe(p).Status);
    }

    [TestMethod]
    public void OldResultDoesNotGetFabricatedHistoryAndCanBeExportedAgain()
    {
        var old = new SongClipProject();
        var result = new SongClipResult(Guid.NewGuid().ToString("N"), "clip.mp4", old.Model, 12, DateTimeOffset.UtcNow);
        old.Results.Add(result);
        var item = SongClipLibraryEntry.Describe(old);
        Assert.AreEqual(0, old.LibraryVersion);
        Assert.IsTrue(item.LegacyExport);
        Assert.IsNull(item.Run?.Version);
        old.MarkExported(result.Id, false);
        Assert.IsFalse(SongClipLibraryEntry.Describe(old).LegacyExport);
        Assert.AreEqual(ClipLibraryStatus.Completed, SongClipLibraryEntry.Describe(old).Status);
    }

    [TestMethod]
    public void FavoriteAndHiddenArePersistentWithoutChangingContentDates()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var p = NewProject(); store.Save(p);
        var other = NewProject(); store.Save(other);
        store.SetLibraryFlags(p.Id, pinned: true);
        Assert.AreEqual(p.Id, store.List()[0].Id);
        Assert.AreEqual(p.UpdatedUtc, store.Load(p.Id).UpdatedUtc);
        store.SetLibraryFlags(p.Id, hidden: true);
        Assert.AreEqual(1, store.List().Count);
        Assert.AreEqual(2, store.List(includeHidden: true).Count);
        Assert.AreEqual(2, store.ReadLibrary(default).Projects.Length);
        store.SetLibraryFlags(p.Id, pinned: false, hidden: false);
        Assert.IsFalse(store.Load(p.Id).Pinned);
        Assert.AreEqual(2, store.List().Count);
    }

    [TestMethod]
    public void SeparateWorkAreaBelongsOnlyToSnapshotOwnerAndSharedSourcesAreKept()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var storage = new StorageCategorySettings { Locations = [new() { Path = files.Root }] };
        using var lease = ManagedWorkStorage.Use(new(Path.Combine(files.Root, "profile"), () => storage));
        var store = new SongClipStore();
        var one = NewProject();
        var two = NewProject();
        var first = Next(one);
        var second = Next(two);
        string Scene(SongClipAttempt a)
        {
            var work = store.Resolve(a.ProjectId, $"attempts/{a.Id}");
            SongClipStore.Atomic(Path.Combine(work, "snapshot.json"), a);
            var path = Path.Combine(work, "montage-clips", "000001.mp4");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[500]);
            return path;
        }
        var owned = Scene(first);
        var other = Scene(second);
        var shared = Path.Combine(store.Folder(one.Id), "attachments", new string('b', 64) + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(shared)!);
        File.WriteAllText(shared, "another project needs this file");
        SongClipStore.Atomic(Path.Combine(store.Folder(two.Id), "sources", new string('c', 64) + ".json"), shared);
        store.Save(one); store.Save(two);
        var plan = store.Measure(one, store.IndexLibrary(default), default);
        Assert.IsTrue(plan.Files.Any(file => file.Path == owned));
        Assert.IsFalse(plan.Files.Any(file => file.Path == other || file.Path == shared));
        store.DeleteOwned(plan);
        Assert.IsFalse(File.Exists(owned));
        Assert.IsTrue(File.Exists(other));
        Assert.IsTrue(File.Exists(shared));
        Assert.AreEqual(two.Id, store.List().Single().Id);
    }

    [TestMethod]
    public void RemovalCountsOnlyOwnedFilesAndRefusesChangedPlans()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var p = NewProject();
        var a = Next(p);
        var result = Finish(p, a);
        var song = files.File("music.mp3");
        File.WriteAllText(song, "external original");
        p.Song = "sources/" + new string('a', 64) + ".json";
        var root = store.Folder(p.Id);
        var link = Path.Combine(root, p.Song);
        SongClipStore.Atomic(link, song);
        store.Save(p);
        var clip = Path.Combine(root, result.File);
        Directory.CreateDirectory(Path.GetDirectoryName(clip)!);
        File.WriteAllBytes(clip, [1, 2, 3]);
        var exported = Path.Combine(root, "results", "my export.mp4");
        File.Copy(clip, exported);
        Assert.IsFalse(store.CanExportTo(p.Id, exported));
        Assert.IsTrue(store.CanExportTo(p.Id, files.File("outside.mp4")));
        var other = NewProject(); store.Save(other);
        var measure = store.Measure(p, store.IndexLibrary(default), default);
        Assert.AreEqual(3L + new FileInfo(link).Length + new FileInfo(Path.Combine(root, "project.json")).Length, measure.Bytes);
        File.AppendAllText(clip, "changed");
        Assert.ThrowsExactly<InvalidOperationException>(() => store.DeleteOwned(measure));
        Assert.IsTrue(File.Exists(clip));
        var newMeasure = store.Measure(p, store.IndexLibrary(default), default);
        using (File.OpenRead(clip))
            Assert.Throws<IOException>(() => store.DeleteOwned(newMeasure));
        Assert.IsTrue(File.Exists(link));
        Assert.AreEqual(p.Id, store.Load(p.Id).Id);
        store.DeleteOwned(newMeasure);
        Assert.IsFalse(File.Exists(clip));
        Assert.IsTrue(File.Exists(exported));
        Assert.AreEqual("external original", File.ReadAllText(song));
        Assert.AreEqual(other.Id, store.List().Single().Id);
    }
}
