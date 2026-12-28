using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipProjectArchiveTests
{
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Link(SongClipStore store, SongClipProject project, string path)
    {
        var relative = "sources/" + Hash(System.Text.Encoding.UTF8.GetBytes(path.ToUpperInvariant())) + ".json";
        SongClipStore.Atomic(Path.Combine(store.Folder(project.Id), relative), path);
        return relative;
    }

    private static SongClipProject Project(SongClipStore store, string audioName = "песня для теста.wav")
    {
        var project = SongClipProject.CreateDraft();
        project.Name = "Свет и море";
        project.ScreenwriterModel = "executor";
        var audio = Path.Combine(store.Root, audioName);
        Directory.CreateDirectory(store.Root);
        SongClipUltraBenchmark.WriteBacking(audio);
        project.Song = Link(store, project, audio);
        project.ImportedSongSha256 = Hash(File.ReadAllBytes(audio));
        project.SongFileName = Path.GetFileName(audio);
        store.Save(project);
        return project;
    }

    private static SongClipAttempt Attempt(SongClipProject project) =>
        new(Guid.NewGuid().ToString("N"), project.Id, project.Song, project.Reference, project.Name,
            project.Lyrics, project.Timings, project.Settings with { Seed = 124 }, "", 1)
        {
            Model = project.Model,
            NewDirection = true,
            References = SongClipReferences.For(project),
            PlanningVersion = 1,
            TimingVersion = 1
        };

    [TestMethod]
    public async Task WhileRenderingOnlyTheWritingProjectIsBlockedAndOtherArchivesExcludeDiagnostics()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("source"));
        var active = Project(store);
        var other = Project(store, "другой проект.wav");
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("operations.json")));
        var archive = new SongClipProjectArchive(store, controller: controller);
        var input = new BackgroundOperationState
        {
            Kind = H3MusicRunner.Kind, Project = active.Id, Title = "Render",
            Input = JsonSerializer.SerializeToElement(Attempt(active))
        };
        new SongClipWriterJournal(store.Resolve(other.Id, "screenwriter"), Guid.NewGuid(), Guid.NewGuid(), 1, false)
            .Record(SongClipWriterJournal.Action.Rejected, 33);
        Assert.IsTrue(SongClipWriterJournal.Available(store, other.Id));
        var path = files.File("other.zip");
        var blocked = files.File("busy.zip");
        await archive.EstimateAsync(active, default);
        var target = new SongClipStore(files.File("copies"));
        var result = await controller.RunAsync(input, async token =>
        {
            var failure = await Assert.ThrowsExactlyAsync<IOException>(() => archive.ExportAsync(active, blocked, false, token));
            Assert.AreEqual("SongClip.Library.RunningShare", failure.Message);
            Assert.IsFalse(File.Exists(blocked));
            await archive.EstimateAsync(other, token);
            await archive.ExportAsync(other, path, false, token);
            using (var zip = ZipFile.OpenRead(path))
                Assert.IsFalse(zip.Entries.Any(e => e.FullName.Contains("writer-events")));
            var copy = await new SongClipProjectArchive(target).ImportAsync(path, false, token);
            Assert.AreEqual(other.Name, copy.Name);
            Assert.IsFalse(SongClipWriterJournal.Available(target, copy.Id));
            Assert.AreEqual(input.Id, controller.FindOperations(input.Kind, active.Id).Single().Id);
            return true;
        }, () => Task.CompletedTask, CancellationToken.None);
        Assert.IsTrue(result);
        await archive.ExportAsync(active, blocked, false, default);
        Assert.IsTrue(File.Exists(blocked));
    }

    [TestMethod]
    public async Task ShareUsesActualSourcesAndCreatesIndependentCopiesWithNoResultsOrLocalData()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("откуда"));
        var project = Project(store);
        var originalAudio = store.Resolve(project.Id, project.Song);
        var audio = File.ReadAllBytes(originalAudio);
        var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        var source = files.File("фото.png");
        File.WriteAllBytes(source, image);
        var actor = SongClipDirectionReference.Create(Link(store, project, source), "Героиня", new() { Role = "dance" });
        var reading = new SongClipDirectionReading(Hash(image), SongClipDirectionReference.InputKey(actor, Hash(image)),
            "Светлое платье", "Венок", "", "", SongClipDirectionReference.VisionModel,
            SongClipDirectionReference.VisionProjector, DateTimeOffset.UtcNow);
        actor = actor with { Direction = actor.Direction! with { Reading = reading } };
        var owned = await store.ImportAsync(project.Id, source, default);
        var second = actor with { File = owned, CharacterId = Guid.NewGuid().ToString("N"), CharacterImageId = Guid.NewGuid().ToString("N") };
        project.Reference = actor.File;
        project.References = [actor, second];
        project.Lyrics = "Край воды";
        project.Timings = "[00:01.00]Край воды";
        project.Settings = project.Settings with { Prompt = "Камера поднимается над водой" };
        project.Pinned = project.Hidden = project.IntroEnabled = true;
        project.IntroAge18 = true;
        project.Credits = new SongClipCredits(true, 85, "Юлия").WithDetails("sample", new("Сценарист", null, "Windows 11"));
        project.PendingAttemptId = Guid.NewGuid().ToString("N");
        project.Results.Add(new(Guid.NewGuid().ToString("N"), "results/final.mp4", project.Model, 50, DateTimeOffset.UtcNow));
        project.RecordRun(Attempt(project), "ready");
        store.Save(project);
        SongClipStore.Atomic(store.Resolve(project.Id, "results/final.mp4"), "DO-NOT-INCLUDE");
        SongClipStore.Atomic(store.Resolve(project.Id, "debug/request.json"), files.Root);
        var archive = new SongClipProjectArchive(store);
        var estimate = await archive.EstimateAsync(project, default);
        Assert.IsFalse(estimate.CanResume);
        Assert.IsGreaterThan(audio.Length, estimate.ProjectBytes);
        var path = files.File("поделиться.zip");
        await archive.ExportAsync(project, path, false, default);
        Assert.IsFalse(await SongClipProjectArchive.HasProgressAsync(path, default));
        using (var zip = ZipFile.OpenRead(path))
        {
            CollectionAssert.AreEquivalent(new[] { "project.json", "manifest.json", "audio.wav", "images/0001.png",
                "images/0002.png" }, zip.Entries.Select(item => item.FullName).ToArray());
            using var index = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            var origin = index.RootElement.GetProperty("Origin");
            Assert.AreEqual("LOPATA", origin.GetProperty("Program").GetString());
            Assert.AreEqual("song-clip/share", origin.GetProperty("Scenario").GetString());
            Assert.AreEqual(2, origin.GetProperty("Models").GetArrayLength());
            using var reader = new StreamReader(zip.GetEntry("project.json")!.Open());
            var json = reader.ReadToEnd();
            Assert.IsFalse(json.Contains("results/", StringComparison.Ordinal));
            Assert.IsFalse(json.Contains("LOPATA-VideoPreparation-", StringComparison.Ordinal));
            Assert.IsFalse(json.Contains(project.PendingAttemptId, StringComparison.Ordinal));
        }
        File.Move(originalAudio, files.File("перемещено.wav"));
        File.Move(source, files.File("перемещено.png"));
        var destination = new SongClipStore(files.File("другой ПК"));
        var receiver = new SongClipProjectArchive(destination);
        var copy = await receiver.ImportAsync(path, true, default);
        var saved = destination.Load(copy.Id);
        Assert.AreNotEqual(project.Id, copy.Id);
        Assert.AreEqual(project.Settings, saved.Settings);
        Assert.AreEqual(project.Timings, saved.Timings);
        Assert.AreEqual(project.Lyrics, saved.Lyrics);
        Assert.IsTrue(saved.IntroEnabled);
        Assert.IsTrue(saved.IntroAge18);
        Assert.AreEqual(85, saved.Credits!.SpeedPercent);
        Assert.AreEqual("Юлия", saved.Credits.Artists);
        Assert.AreEqual("Windows 11", saved.Credits.For(null).Passport);
        Assert.AreEqual("Сценарист", saved.Credits.For(null).Video);
        Assert.IsFalse(saved.Hidden || saved.Pinned);
        Assert.IsNull(saved.LastRun);
        Assert.AreEqual("", saved.PendingAttemptId);
        Assert.AreEqual(0, saved.Results.Count);
        CollectionAssert.AreEqual(project.References, saved.References);
        CollectionAssert.AreEqual(audio, File.ReadAllBytes(destination.Resolve(copy.Id, copy.Song)));
        Assert.AreNotEqual(destination.Resolve(copy.Id, actor.File), destination.Resolve(copy.Id, second.File));
        foreach (var reference in saved.References!)
        {
            var local = destination.Resolve(copy.Id, reference.File);
            Assert.StartsWith(destination.Folder(copy.Id), local);
            CollectionAssert.AreEqual(image, File.ReadAllBytes(local));
        }
        var again = await receiver.ImportAsync(path, false, default);
        Assert.AreNotEqual(copy.Id, again.Id);
        Assert.AreNotEqual(destination.Resolve(copy.Id, copy.Song), destination.Resolve(again.Id, again.Song));
        Assert.AreEqual(2, destination.List().Count);
        var forwarded = files.File("повторная передача.zip");
        await receiver.ExportAsync(saved, forwarded, false, default);
        var secondCopy = await receiver.ImportAsync(forwarded, false, default);
        var footprint = destination.Measure(saved, destination.IndexLibrary(default), default);
        Assert.AreEqual(Directory.EnumerateFiles(destination.Folder(saved.Id), "*", SearchOption.AllDirectories)
            .Sum(file => new FileInfo(file).Length), footprint.Bytes);
        destination.DeleteOwned(footprint);
        Assert.IsFalse(Directory.Exists(destination.Folder(saved.Id)));
        Assert.IsTrue(File.Exists(forwarded));
        Assert.AreEqual(2, destination.List().Count);
        CollectionAssert.AreEqual(audio, File.ReadAllBytes(destination.Resolve(secondCopy.Id, secondCopy.Song)));
        CollectionAssert.AreEqual(project.References, secondCopy.References);
        foreach (var reference in secondCopy.References!)
            CollectionAssert.AreEqual(image, File.ReadAllBytes(destination.Resolve(secondCopy.Id, reference.File)));
    }

    [TestMethod]
    public async Task RebindsStoryToNewProjectAndReloadsEditedVersionThroughScreenwriter()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("from"));
        var project = Project(store);
        var attempt = Attempt(project);
        var key = await SongClipDirectionStory.InputKeyAsync(attempt, store, default);
        var (analysis, plan) = SongClipUltraBenchmark.SamplePlan(attempt);
        const string text = "Девушка выходит на берег и замечает парус за горизонтом.";
        var story = new SongClipDirectionStory(key, text, text, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "dev");
        var board = new SongClipDirectionBoard.Prepared(analysis, SongClipFilmier.Model,
            [new(0, 1, new("turn", "present", "Live action", 4, "A sail appears."))]);
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        version.AcceptPrefix(plan);
        const string edit = "The camera stops at the water's edge as a blue sail appears.";
        version.Scenes[0].Add(new(edit, null) { RussianText = "Появляется синий парус." });
        var binding = await SongClipScreenwriter.SourceBindingAsync(attempt, store, analysis, default);
        SongClipStore.Atomic(store.Resolve(project.Id, "screenwriter/script.json"), new SongClipScreenwriterState
        {
            Analysis = analysis,
            SourceBinding = binding,
            BindingSettings = attempt.Settings,
            Versions = [version],
            Direction = new(story, board)
        });
        var path = files.File("script.zip");
        await new SongClipProjectArchive(store).ExportAsync(project, path, false, default);
        var target = new SongClipStore(files.File("to"));
        var copy = await new SongClipProjectArchive(target).ImportAsync(path, false, default);
        var script = new SongClipScreenwriter(Attempt(copy), target);
        await script.TryLoadAsync(default);
        Assert.AreNotEqual(key, script.State!.Direction!.Story.Source);
        Assert.AreEqual(binding, script.State.SourceBinding);
        Assert.AreEqual(text, script.State.Direction.Story.Text);
        Assert.AreEqual(edit, script.State.Selected!.CurrentShot(1).Prompt);
        Assert.AreEqual(2, script.State.Selected.Scenes[0].Revisions.Count);
        Assert.AreEqual("Появляется синий парус.", script.State.Selected.Scenes[0].Current.RussianText);
        var next = files.File("из копии.zip");
        await new SongClipProjectArchive(target).ExportAsync(copy, next, false, default);
        var another = await new SongClipProjectArchive(target).ImportAsync(next, false, default);
        var reopened = new SongClipScreenwriter(Attempt(another), target);
        await reopened.TryLoadAsync(default);
        Assert.AreEqual(edit, reopened.State!.Selected!.CurrentShot(1).Prompt);
        Assert.AreNotEqual(script.State.Direction.Story.Source, reopened.State.Direction!.Story.Source);
    }

    [TestMethod]
    public async Task RestoresUnapprovedUntimedTextWithoutStartingPreparation()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("источник"));
        var project = Project(store);
        var key = await SongClipDirectionStory.InputKeyAsync(Attempt(project), store, default);
        const string text = "Девушка выходит на берег и замечает парус за горизонтом.";
        var story = new SongClipDirectionStory(key, text, text + " Важная правка.", SongClipFilmier.Model, false,
            DateTimeOffset.UtcNow, "dev");
        SongClipDirectionFiles.Write(store.Resolve(project.Id, $"direction/review/{key}/story.json"), key, story);
        var path = files.File("review.zip");
        await new SongClipProjectArchive(store).ExportAsync(project, path, false, default);
        var target = new SongClipStore(files.File("копия"));
        var copy = await new SongClipProjectArchive(target).ImportAsync(path, false, default);
        var script = new SongClipScreenwriter(Attempt(copy), target);
        Assert.IsTrue(await script.RestoreStoryReviewAsync(default));
        Assert.AreEqual(story.Text, script.PendingStory!.Text);
        Assert.IsFalse(script.PendingStory.Approved);
    }

    [TestMethod]
    public async Task AutomaticStoryAndBoardTravelWithoutActivatingAJobOrChangingMode()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("откуда"));
        var project = Project(store);
        project.ScreenwriterModel = null;
        var attempt = Attempt(project);
        var (analysis, plan) = SongClipUltraBenchmark.SamplePlan(attempt);
        const string text = "Девушка выходит на берег и замечает парус за горизонтом.";
        var story = new SongClipDirectionStory(plan.InputHash, text, text, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "dev");
        var board = new SongClipDirectionBoard.Prepared(analysis, SongClipFilmier.Model,
            [new(0, 1, new("turn", "present", "Live action", 4, "A sail appears."))]);
        store.EnsureAttemptSnapshot(attempt);
        project.RecordRun(attempt, "ready");
        store.Save(project);
        SongClipDirectionFiles.Write(store.Resolve(project.Id, $"direction/{attempt.Id}/render.json"), plan.InputHash,
            new SongClipDirectionProduction(story, board));
        var path = files.File("автоматический.zip");
        await new SongClipProjectArchive(store).ExportAsync(project, path, false, default);
        var target = new SongClipStore(files.File("копия"));
        var copy = await new SongClipProjectArchive(target).ImportAsync(path, false, default);
        var key = await SongClipDirectionStory.InputKeyAsync(Attempt(copy), target, default);
        var production = await SongClipDirectionFiles.ReadAsync<SongClipDirectionProduction>(
            target.Resolve(copy.Id, $"direction/shared/{key}.json"), key, default);
        Assert.AreEqual(text, production.Story.Text);
        Assert.AreEqual("Live action", production.Board.Entries[0].Note.Medium);
        Assert.IsNull(copy.ScreenwriterModel);
        Assert.AreEqual("", copy.PendingAttemptId);
        Assert.IsNull(copy.LastRun);
        Assert.IsFalse(File.Exists(target.Resolve(copy.Id, "screenwriter/script.json")));
    }

    [TestMethod]
    [DataRow("duplicate")]
    [DataRow("traversal")]
    [DataRow("damaged")]
    public async Task RejectsCorruptedArchiveAndLeavesNoProject(string mode)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("отправитель"));
        var path = files.File("проверка.zip");
        await new SongClipProjectArchive(store).ExportAsync(Project(store), path, false, default);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            if (mode == "duplicate") zip.CreateEntry("audio.wav");
            else if (mode == "traversal") zip.CreateEntry("../escaped.json");
            else
            {
                var old = zip.GetEntry("audio.wav")!;
                using var buffer = new MemoryStream();
                using (var input = old.Open()) input.CopyTo(buffer);
                old.Delete();
                var bytes = buffer.ToArray();
                bytes[^1] ^= 0x7f;
                using var output = zip.CreateEntry("audio.wav").Open();
                output.Write(bytes);
            }
        }
        var target = new SongClipStore(files.File("получатель"));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            new SongClipProjectArchive(target).ImportAsync(path, true, default));
        Assert.IsFalse(File.Exists(files.File("escaped.json")));
        Assert.IsFalse(Directory.Exists(target.Root) && Directory.EnumerateFileSystemEntries(target.Root).Any());
    }

    [TestMethod]
    public async Task RefusesLegacyProjectChangedAudioOverwriteAndCancellation()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("источник"));
        var project = Project(store);
        var archive = new SongClipProjectArchive(store);
        var path = files.File("занято.zip");
        File.WriteAllText(path, "existing");
        await Assert.ThrowsExactlyAsync<IOException>(() => archive.ExportAsync(project, path, false, default));
        Assert.AreEqual("existing", File.ReadAllText(path));
        var fresh = files.File("новый.zip");
        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() =>
            archive.ExportAsync(project, fresh, false, new CancellationToken(true)));
        project.LibraryVersion = 0;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => archive.ExportAsync(project, fresh, false, default));
        project.LibraryVersion = 1;
        await Assert.ThrowsExactlyAsync<SongClipProgressUnavailableException>(() =>
            archive.ExportAsync(project, fresh, true, default));
        File.AppendAllText(store.Resolve(project.Id, project.Song), "replaced");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => archive.ExportAsync(project, fresh, false, default));
        Assert.IsFalse(File.Exists(fresh));
        Assert.IsFalse(Directory.EnumerateFiles(files.Root, "*.tmp").Any());
    }
}
