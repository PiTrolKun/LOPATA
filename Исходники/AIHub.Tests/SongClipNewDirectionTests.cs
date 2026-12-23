using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipNewDirectionTests
{
    private const string Draft = "A musician walks into an empty circus. His guitar wakes the audience.";
    private const string Edit = "В финале гитарист гасит свечу, которую швейцар зажёг в первом кадре.";

    private static async Task<SongClipAttempt> SampleAsync(SongClipStore store)
    {
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(store.Folder(id));
        var input = await SongClipUltraBenchmark.CreateAttemptAsync(store, id, store.Root, 4, 1920, 1080, default);
        return input with { NewDirection = true, ApprovedScript = null };
    }

    [TestMethod]
    public void DetailInsertDropsOnlyAnUnusedPortraitAndPreservesExplicitTags()
    {
        SongClipReferenceRole[] roles = [new(1, "performer", "Guitarist"), new(2, "object", "Boots")];
        var detail = new SongClipMontageShot(13, 64.29167, 12.54167, "Photogram of boot leather and a vest.",
            [], "fresh", false, [1, 2], "close_up", "high_angle");
        var revised = SongClipDirectionProduction.ResolveCutaway(detail, roles);
        CollectionAssert.AreEqual(new[] { 2 }, revised.ReferenceIndices);
        Assert.AreEqual(detail.Prompt, revised.Prompt);
        foreach (var original in new[] { detail with { PerformerVisible = true },
            detail with { Prompt = "The boots of <Subject 1> in a photogram." },
            detail with { Prompt = "<Subject 1.1> appears in a photogram." },
            detail with { ReferenceIndices = [1, 1, 2] } })
            Assert.AreSame(original, SongClipDirectionProduction.ResolveCutaway(original, roles));
    }

    [TestMethod]
    public async Task DesktopSongReimportPreservesLockedDirectionUntilTheBytesChange()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var settings = new StorageCategorySettings { Locations = [new() { Path = files.Root }] };
        using var storage = ManagedWorkStorage.Use(new(Path.Combine(files.Root, "profile"), () => settings));
        var store = new SongClipStore();
        var original = SongClipProject.CreateDraft();
        original.NewDirection = original.DirectionLocked = true;
        var song = Path.Combine(files.Root, "test.wav");
        await File.WriteAllBytesAsync(song, [1, 2, 3]);
        var first = await SongClipImport.AddSongAsync(store, original, song, default);
        store.Save(first);
        Assert.StartsWith("sources/", first.Song);
        var again = await SongClipImport.AddSongAsync(store, store.Load(first.Id), song, default);
        Assert.AreEqual(first.Id, again.Id);
        Assert.IsTrue(again.NewDirection);
        Assert.IsTrue(again.DirectionLocked);
        await File.WriteAllBytesAsync(song, [3, 2, 1]);
        var next = await SongClipImport.AddSongAsync(store, again, song, default);
        Assert.AreNotEqual(first.Id, next.Id);
        Assert.IsTrue(next.NewDirection);
        Assert.IsFalse(next.DirectionLocked);
        Assert.IsFalse(next.HasDirectionCards);
    }

    [TestMethod]
    public async Task LegacySnapshotsKeepTheirShapeAndCannotResumeAsNewDirection()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var next = await SampleAsync(store);
        var old = next with { NewDirection = false };
        Assert.DoesNotContain("NewDirection", JsonSerializer.Serialize(old));
        var imported = JsonSerializer.Deserialize<SongClipProject>("{}")!;
        Assert.IsNull(imported.NewDirection);
        Assert.IsFalse(imported.HasDirectionCards);
        Assert.DoesNotContain("NewDirection", JsonSerializer.Serialize(imported));
        var (analysis, plan) = SongClipUltraBenchmark.SamplePlan(old);
        Assert.AreNotEqual(plan.InputHash, SongClipMontageProtocol.InputHash(next, analysis));
        store.EnsureAttemptSnapshot(old);
        Assert.ThrowsExactly<InvalidDataException>(() => store.EnsureAttemptSnapshot(next));
        Assert.DoesNotContain("in the first batch", SongClipMontageProtocol.DirectionInstructions());
        Assert.Contains("in the first batch", SongClipMontageProtocol.DraftInstructions(true));
    }

    [TestMethod]
    public async Task ManualStoryReopensEditedTextAndPreservesOriginalWhileAutomaticNeverWaits()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var attempt = await SampleAsync(store);
        var (analysis, _) = SongClipUltraBenchmark.SamplePlan(attempt);
        var key = await SongClipDirectionStory.InputKeyAsync(attempt, store, default);
        var calls = 0;
        var folder = Path.Combine(files.Root, "review");
        Task<SongClipDirectionStory> Write(bool review, string path, string hash) =>
            SongClipDirectionStory.EnsureAsync(path, hash, attempt, analysis, review, true, (_, _) => { }, default,
                (_, _, _, _, _) =>
                {
                    calls++;
                    return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { story = Draft }), SongClipFilmier.Model));
                });
        var first = await Write(true, folder, key);
        Assert.IsFalse(first.Approved);
        Assert.ThrowsExactly<InvalidDataException>(() => first.SaveReview(folder, "   ", true));
        first.SaveReview(folder, Edit, false);
        var reopened = await Write(true, folder, key);
        Assert.AreEqual(Edit, reopened.Text);
        Assert.IsFalse(reopened.Approved);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Write(false, folder, key));
        reopened.SaveReview(folder, reopened.Text, true);
        var approved = await Write(true, folder, key);
        Assert.AreEqual(Edit, approved.Text);
        Assert.AreEqual(Draft, approved.Original);
        Assert.IsTrue(approved.Approved);
        Assert.ThrowsExactly<InvalidOperationException>(() => approved.SaveReview(folder, Draft, false));
        var changed = await SongClipDirectionStory.InputKeyAsync(attempt with
        { Settings = attempt.Settings with { Prompt = "Now this is a theatre." } }, store, default);
        Assert.AreNotEqual(key, changed);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Write(true, folder, changed));
        Assert.AreEqual(1, calls);
        var automatic = await Write(false, Path.Combine(files.Root, "auto"), key);
        Assert.IsTrue(automatic.Approved);
        Assert.AreEqual(Draft, automatic.Text);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OnlyCompleteTimingCanEstablishTheSilentIntro(bool partial)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var sample = await SampleAsync(store);
        var (analysis, _) = SongClipUltraBenchmark.SamplePlan(sample);
        var attempt = sample with
        {
            PartialLyricTiming = partial,
            ConfirmedTiming = [new("Vocal", 2, 3, MusicPerformedLine.Matched)]
        };
        string? input = null;
        await SongClipDirectionStory.EnsureAsync(files.Root, "input", attempt, analysis, false, false,
            (_, _) => { }, default, (_, body, _, _, _) =>
            {
                input = body;
                return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { story = Draft }), SongClipFilmier.Model));
            });
        using var data = JsonDocument.Parse(input!);
        foreach (var field in new[] { "firstLyricAt", "lastLyricAt", "opening" })
            Assert.AreEqual(partial, data.RootElement.GetProperty(field).ValueKind == JsonValueKind.Null);
    }

    [TestMethod]
    public async Task IncompleteOutputDoesNotBecomeAStory()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var attempt = await SampleAsync(store);
        var (analysis, _) = SongClipUltraBenchmark.SamplePlan(attempt);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            SongClipDirectionStory.EnsureAsync(files.Root, "input", attempt, analysis, false, false,
                (_, _) => { }, default, (_, _, _, _, _) => Task.FromResult(new VideoStructuredAnswer(
                    JsonSerializer.Serialize(new { story = Draft }), SongClipFilmier.Model, true))));
        Assert.IsFalse(File.Exists(Path.Combine(files.Root, "story.json")));
    }

    [TestMethod]
    public async Task ManualStateRestoresApprovedBoardAndRejectsBrokenReview()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var attempt = await SampleAsync(store);
        var (analysis, _) = SongClipUltraBenchmark.SamplePlan(attempt);
        var source = await SongClipDirectionStory.InputKeyAsync(attempt, store, default);
        var story = new SongClipDirectionStory(source, Draft, Edit, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "dev");
        var board = new SongClipDirectionBoard.Prepared(analysis, SongClipFilmier.Model,
            [new(0, 1, new("turn", "present", "Live action", 4, "A candle goes out."))]);
        var file = store.Resolve(attempt.ProjectId, "screenwriter/script.json");
        var state = new SongClipScreenwriterState { Analysis = analysis, Direction = new(story, board),
            SourceBinding = await SongClipScreenwriter.SourceBindingAsync(attempt, store, analysis, default) };
        SongClipStore.Atomic(file, state);
        var restored = new SongClipScreenwriter(attempt, store);
        await restored.TryLoadAsync(default);
        Assert.AreEqual(Edit, restored.State!.Direction!.Story.Text);
        Assert.Contains(Edit, restored.State.Direction.Context(attempt, analysis.Slots));
        Assert.Contains("A candle goes out.", restored.State.Direction.Context(attempt, analysis.Slots));
        var input = SongClipMontageProtocol.Input(attempt, analysis, analysis.Slots, null, [], Edit, null, board);
        using var request = JsonDocument.Parse(input);
        var scene = request.RootElement.GetProperty("slots")[0].GetProperty("approvedScene");
        Assert.AreEqual("Live action", scene.GetProperty("medium").GetString());
        Assert.AreEqual("A candle goes out.", scene.GetProperty("action")[0].GetString());
        SongClipStore.Atomic(file, new SongClipScreenwriterState { Analysis = analysis,
            Direction = new(story with { Approved = false }, board), SourceBinding = state.SourceBinding });
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => new SongClipScreenwriter(attempt, store).TryLoadAsync(default));
    }
}
