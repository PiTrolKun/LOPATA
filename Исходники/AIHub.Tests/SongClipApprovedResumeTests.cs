using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.SongClip;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipApprovedResumeTests
{
    private static readonly OutputModelUse Model = new("writer", "Writer", "1", "storyboard");
    private static readonly SongClipMontageAnalysis Analysis = new()
    {
        AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = 10,
        Slots = [new(1, 0, 5), new(2, 5, 10)]
    };

    private static SongClipAttempt Draft(string project, long seed) =>
        new(Guid.NewGuid().ToString("N"), project, "song.wav", "", "Garden", "Two birds", "",
            SongClipProject.DefaultDenoSettings() with { Seed = seed }, "models", 1)
        {
            Model = H3MusicRunner.ModelId, NewDirection = true, PlanningVersion = 1, References = []
        };

    private static SongClipAttempt Approved(string project, long seed, string text = "Two birds land on the branch.")
    {
        var attempt = Draft(project, seed);
        var plan = new SongClipMontagePlan
        {
            InputHash = SongClipMontageProtocol.InputHash(attempt, Analysis),
            GlobalStyle = "Summer garden", Assistants = [Model],
            Shots = [new(1, 0, 5, text, [], "fresh", false, [], "medium", "eye_level"),
                new(2, 5, 5, "A green branch bends in the breeze.", [], "fresh", false, [], "wide", "eye_level")]
        };
        return attempt with { ApprovedScript = new(Analysis, plan, "bound", [Model]) };
    }

    [TestMethod]
    public void ReopeningClipScenarioUsesMatchingPausedProjectAndNeverStartsIt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var queue = new BackgroundOperationStore(Path.Combine(files.Root, "operation.json"));
        var controller = new BackgroundOperationController(queue);
        var project = SongClipProject.CreateDraft();
        var approved = Approved(project.Id, 123);
        project.PendingAttemptId = approved.Id;
        project.RecordRun(approved, "paused");
        store.Save(project);
        controller.RegisterImportedPause(H3MusicRunner.Kind, "Clip", project.Id, approved, 320);
        var other = SongClipProject.CreateDraft();
        var old = Approved(other.Id, 789);
        other.PendingAttemptId = Guid.NewGuid().ToString("N");
        store.Save(other);
        controller.RegisterImportedPause(H3MusicRunner.Kind, "Old attempt", other.Id, old, 60);

        var reopened = new BackgroundOperationController(queue);
        reopened.Load();
        SongClipProject? Selected() => AIHub.Controls.SongClipControl.PausedProject(store, reopened);
        Assert.AreEqual(project.Id, Selected()?.Id);
        Assert.AreEqual(approved.Id, Selected()?.PendingAttemptId);
        Assert.IsFalse(reopened.IsRunning);
        Assert.HasCount(2, reopened.PausedOperations);
        project.Hidden = true;
        store.Save(project);
        Assert.IsNull(Selected());
        project.Hidden = false;
        project.PendingAttemptId = "";
        store.Save(project);
        Assert.IsNull(Selected());
    }

    [TestMethod]
    public async Task UnresponsiveClipWorkerReleasesImageSlotWithoutLosingApprovedPlanOrFinishedScene()
    {
        // Isolated renderer substitute. Exercise the real job store, forced process tree
        // retirement, approval snapshot and dispatch without touching an installed GPU/model.
        using var files = new VideoPreparationTests.TestFiles();
        using var registry = new OwnedProcessRegistry();
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var limits = lifetime.Token;
        var store = new SongClipStore(files.Root);
        var queue = new BackgroundOperationStore(Path.Combine(files.Root, "operation.json"));
        var controller = new BackgroundOperationController(queue);
        var project = SongClipProject.CreateDraft();
        var approved = Approved(project.Id, 123);
        project.PendingAttemptId = approved.Id;
        project.RecordRun(approved, "paused");
        store.Save(project);
        store.EnsureAttemptSnapshot(approved);
        var directory = store.Resolve(project.Id, "attempts/" + approved.Id);
        var snapshot = Path.Combine(directory, "snapshot.json");
        var scene = Path.Combine(directory, "scene-1.fixture");
        File.WriteAllText(scene, "first scene complete");
        static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var expected = new[] { Hash(snapshot), Hash(scene) };
        var input = new BackgroundOperationState { Kind = H3MusicRunner.Kind, Title = "Clip fixture", Project = project.Id,
            Input = JsonSerializer.SerializeToElement(approved) };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = controller.RunAsync(input, async _ =>
        {
            controller.SaveCheckpoint(new { nextScene = 2, done = Hash(scene) });
            using var worker = registry.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "/d", "/c", "more.com" }
            }, "test.H3");
            while (registry.GetResourceProcessIds().Count < 3) await Task.Delay(20, limits);
            started.SetResult();
            await worker.WaitForExitAsync(limits); // Deliberately ignore this attempt's token.
            return "late answer";
        }, () => Task.CompletedTask, limits);
        await started.Task.WaitAsync(limits);
        var released = false;
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => { Assert.IsEmpty(registry.EmergencyWorkers()); released = true; return Task.CompletedTask; }, limits);
        await Assert.ThrowsAsync<OperationCanceledException>(() => running);
        Assert.IsTrue(released);
        Assert.IsFalse(controller.BlocksNewWork);
        Assert.IsNull(AIHub.Controls.SongClipControl.PausedProject(store, controller));
        var image = await controller.RunAsync(new BackgroundOperationState { Kind = ImageGenerationCatalog.BackgroundKind,
            Title = "Image fixture", Input = JsonSerializer.SerializeToElement(new { size = 1 }) }, async ct =>
        {
            var path = Path.Combine(files.Root, "control.png");
            using var pixel = new SkiaSharp.SKBitmap(1, 1);
            pixel.Erase(SkiaSharp.SKColors.Green);
            using var data = pixel.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(path, data.ToArray(), ct);
            return path;
        }, () => Task.CompletedTask, limits);
        using (var result = SkiaSharp.SKBitmap.Decode(image)) Assert.AreEqual(SkiaSharp.SKColors.Green, result.GetPixel(0, 0));
        CollectionAssert.AreEqual(expected, new[] { Hash(snapshot), Hash(scene) });
        var resumed = 0;
        controller.Register(input.Kind, (state, ct) => controller.RunAsync(state, _ =>
        {
            Assert.IsTrue(JsonElement.DeepEquals(input.Input, state.Input));
            Assert.AreEqual(2, state.Checkpoint!.Value.GetProperty("nextScene").GetInt32());
            Assert.AreEqual(Hash(scene), state.Checkpoint.Value.GetProperty("done").GetString());
            return Task.FromResult(++resumed);
        }, () => Task.CompletedTask, ct));
        // A dead lease file without an open owner must not block a verified continuation.
        File.WriteAllText(Path.Combine(files.Root, "Jobs", input.Id + ".json.lease"), "retired");
        await controller.ResumeAsync(input.Id, limits);
        Assert.AreEqual(1, resumed);
        Assert.IsEmpty(controller.StoppedOperations);
        CollectionAssert.AreEqual(expected, new[] { Hash(snapshot), Hash(scene) });
    }

    [TestMethod]
    public void ReapprovalReusesOnlyMatchingUnfinishedMovieAfterQueueReset()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var project = SongClipProject.CreateDraft();
        var prior = Approved(project.Id, 123);
        var next = Approved(project.Id, 456);
        project.PendingAttemptId = prior.Id;
        project.RecordRun(prior, "paused");
        store.EnsureAttemptSnapshot(prior);
        var path = store.Resolve(project.Id, "attempts/" + prior.Id);
        var snapshot = File.ReadAllText(Path.Combine(path, "snapshot.json"));
        SongClipAttempt Pick(SongClipAttempt input) => SongClipApprovedResume.Resolve(store, project, input);
        Assert.AreSame(next, Pick(next));
        Directory.CreateDirectory(Path.Combine(path, "montage-clips"));
        File.WriteAllText(Path.Combine(path, "montage-clips", "000001.json"), "{}");
        Assert.AreEqual(JsonSerializer.Serialize(prior), JsonSerializer.Serialize(Pick(next)));
        Assert.AreEqual(snapshot, File.ReadAllText(Path.Combine(path, "snapshot.json")));
        var edited = Approved(project.Id, 456, "Two birds leave the branch and fly away.");
        Assert.AreSame(edited, Pick(edited));
        var differentTiming = next with { ConfirmedAudioHash = "changed" };
        Assert.AreSame(differentTiming, Pick(differentTiming));
        var other = Approved(Guid.NewGuid().ToString("N"), 456);
        Assert.AreSame(other, Pick(other));
        project.Settings.Seed = 456;
        Assert.AreSame(next, Pick(next));
        project.Settings.Seed = -1;
        project.RecordRun(prior, "ready");
        Assert.AreSame(next, Pick(next));
        project.PendingAttemptId = "";
        Assert.AreSame(next, Pick(next));
    }

    [TestMethod]
    public void ScoreDraftCutsToOtherSubjectWithoutChangingTextOrAcceptingAnUnboundActor()
    {
        const string role = "The guitarist plays a short melody.";
        var actor = SongClipDirectionReference.Create("guitarist.png", role, new() { Role = "leadVocal" });
        var attempt = Draft(Guid.NewGuid().ToString("N"), 4) with { References = [actor], Reference = actor.File };
        var first = new SongClipMontageShot(1, 0, 5, "<Subject 1> plays the guitar.", [], "fresh", true, [1], "wide", "eye_level");
        const string action = "An older man catches a button and smiles at the shop window.";
        SongClipMontagePlan Parse(string prompt, bool draft) => SongClipMontageProtocol.Parse(
            JsonSerializer.Serialize(new { globalStyle = "Documentary lighting in a city shop.",
                shots = new[] { new SongClipMontageShot(2, 5, 5, prompt, [], "continue", false, [], "medium", "high_angle") } }),
            attempt, Analysis, [Analysis.Slots[1]], Model, [new(1, "performer", role)], first,
            supplyTimedAnchors: draft, scoreReview: true, englishPrompts: true);
        var shot = Parse(action, true).Shots.Single();
        Assert.AreEqual("fresh", shot.Transition);
        Assert.AreEqual(action, shot.Prompt);
        Assert.IsFalse(shot.PerformerVisible);
        Assert.IsEmpty(shot.ReferenceIndices);
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(action, false));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(action + " <Subject 1> enters.", true));
    }
}
