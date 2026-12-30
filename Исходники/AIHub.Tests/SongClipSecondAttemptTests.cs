using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipSecondAttemptTests
{
    private static BackgroundOperationState Job() => new()
    {
        Kind = H3MusicRunner.Kind, Title = "Second attempt", VideoCrashRetryUsed = true,
        Input = JsonSerializer.SerializeToElement(new { profile = "RV91" })
    };

    [TestMethod]
    public async Task EveryStageAndSceneGetsItsOwnAttemptEvenOnLegacyJobs()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new BackgroundOperationStore(files.File("operation.json"));
        var controller = new BackgroundOperationController(store);
        var steps = new (string Stage, int Index, int Tile)[]
            { ("prepare", 0, 0), ("render", 7, 0), ("restore", 7, 2), ("restore", 14, 14),
              ("restore", 15, 5), ("restore", 17, 13), ("restore", 32, 12), ("assembly", 0, 0), ("publish", 0, 0) };
        var calls = 0;
        var retired = 0;
        await controller.RunAsync(Job(), _ =>
        {
            var n = calls++;
            Assert.AreEqual(n, retired);
            if (n > 0) Assert.AreEqual("running", store.Operation(controller.State!.Id).Load()!.ClipRepeats![^1].Status);
            if (n == steps.Length) return Task.FromResult(true);
            var (stage, index, tile) = steps[n];
            SongClipRecovery.Current!.Work(stage, index, 49, tile, 15);
            throw n switch
            {
                0 => new FileNotFoundException(),
                1 => new InvalidDataException(),
                2 => new JsonException(),
                4 => new IOException(),
                5 => new OutOfMemoryException(),
                6 => new UnauthorizedAccessException(),
                _ => new Exception("unknown")
            };
        }, () =>
        {
            Assert.AreEqual("pending", store.Operation(controller.State!.Id).Load()!.ClipRepeats![^1].Status);
            ++retired;
            return Task.CompletedTask;
        }, CancellationToken.None);
        Assert.AreEqual(steps.Length + 1, calls);
        Assert.AreEqual(steps.Length, retired);
        Assert.IsNull(controller.State!.Detail);
        Assert.IsTrue(controller.State!.ClipRepeats!.All(r => r.Status == "recovered"));
    }

    [TestMethod]
    public async Task OnlyRenderMemoryFailureTightensTheNextGpuPass()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        var calls = 0;
        await controller.RunAsync(Job(), _ =>
        {
            var active = SongClipRecovery.Current!;
            Assert.AreEqual(calls == 1, active.RetryWithSmallerRows);
            if (++calls == 1)
            {
                active.Work("render", 1, 50);
                active.Fault("OutOfMemoryError");
                throw new IOException("SongClip.CudaOutOfMemoryError");
            }
            return Task.FromResult(true);
        }, () => Task.CompletedTask, CancellationToken.None);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task PendingSurvivesProcessRestartAndDoesNotGrantThirdAttempt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var state = Job() with { ClipRepeats = [new("restore", 17, 49, 13, 15, "Memory", "pending", Saved: 16)] };
        var store = new BackgroundOperationStore(files.File("operation.json"));
        store.Save(state);
        var controller = new BackgroundOperationController(store);
        var calls = 0;
        controller.Load();
        var error = await Assert.ThrowsExactlyAsync<IOException>(() => controller.RunAsync<bool>(controller.State!, _ =>
        {
            ++calls;
            Assert.IsFalse(SongClipRecovery.Current!.RetryWithSmallerRows);
            Assert.AreEqual("running", store.Operation(controller.State!.Id).Load()!.ClipRepeats![^1].Status);
            SongClipRecovery.Current!.Work("restore", 17, 49, 1, 15);
            throw new IOException("different failure");
        }, () => Task.CompletedTask, CancellationToken.None));
        Assert.AreEqual(1, calls);
        Assert.AreEqual(BackgroundOperationPhase.Waiting, store.Load()!.Phase);
        var status = SongClipRecovery.Failure(error, key => key);
        Assert.Contains("Memory", status!);
        Assert.Contains("Unknown", status!);
    }

    [TestMethod]
    [DataRow("reference", "PromptReference")]
    [DataRow("framing", "PromptFraming")]
    [DataRow("voice", "PromptVoice")]
    [DataRow("action", "PromptAction")]
    public void PromptRejectionPreservesTheExactSceneAndOneExplanation(string reason, string expected)
    {
        using var recovery = SongClipRecovery.Open(H3MusicRunner.Kind, null)!;
        var error = new IOException();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            recovery.Work("render");
            var trace = new H3WorkerTrace();
            trace.Observe("prompt-invalid", JsonSerializer.SerializeToElement(new { index = 28, total = 78, reason }));
            trace.Observe("error", JsonSerializer.SerializeToElement(new { type = "ValueError", message = "private content" }));
            recovery.WorkerFailure(trace.Failure(1, 1, false));
            recovery.Fault(trace.PromptIssue ?? trace.ErrorType);
            Assert.AreEqual(attempt == 0, recovery.Fail(attempt == 0 ? new IOException() : error));
            if (attempt == 0) recovery.Started();
        }
        var last = recovery.Records.Single();
        Assert.AreEqual(("prompt", 28, 78, expected), (last.Stage, last.Scene, last.Total, last.Reason));
        Assert.DoesNotContain("private content", recovery.Detail);
        var display = SongClipRecovery.Failure(error, key => key == "SongClip.Recovery.Scene" ? "Scene {0}" : key);
        Assert.AreEqual($"SongClip.Recovery.prompt · Scene 28/78. SongClip.Recovery.{expected} SongClip.Recovery.Second", display);
    }

    [TestMethod]
    public async Task BoardRepairStopsAtOneCellAndReportsTheSavedPlan()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        var sizes = new List<int>();
        var error = await Assert.ThrowsExactlyAsync<VideoStructuredContextException>(() => controller.RunAsync(
            Job() with { Kind = SongClipScreenwriter.Kind }, token =>
            {
                SongClipRecovery.Current!.Work("plan", 25, 71, saved: 24);
                return SongClipPlannerRecovery.BatchAsync<int>(24, (count, _, guidance) =>
                {
                    sizes.Add(count);
                    if (guidance is null) throw new InvalidDataException("VideoPrep.AiIncomplete");
                    throw new VideoStructuredContextException(16384, 608, 16384);
                }, (_, _) => { }, token, allowSmallerRepair: true);
            }, () => Task.CompletedTask, CancellationToken.None));
        CollectionAssert.AreEqual(new[] { 24, 12, 6, 3, 1 }, sizes);
        Assert.AreEqual(24, SongClipRecovery.SavedPlanCells(error));
        var display = SongClipRecovery.Failure(error, key => key);
        Assert.Contains("SongClip.Recovery.Incomplete", display!);
        Assert.Contains("SongClip.Recovery.ContextLimit", display!);
        Assert.DoesNotContain("SongClip.Recovery.Unknown", display!);
        var journal = new SongClipWriterJournal(files.File("report"), Guid.NewGuid(), Guid.NewGuid(), 2, false);
        journal.Begin(true, true, 0, 0);
        var report = journal.Failure(error);
        Assert.Contains("Продолжение с отрезка 25.", report);
        Assert.DoesNotContain("Продолжение со сцены 1.", report);
    }

    [TestMethod]
    public async Task WriterRepairDoesNotTriggerAnotherRetry()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        var calls = 0;
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => controller.RunAsync(Job() with { Kind = SongClipScreenwriter.Kind },
            token => SongClipPlannerRecovery.BatchAsync<int>(1, (_, _, _) =>
            {
                ++calls;
                throw new InvalidDataException(SongClipMontageProtocol.InvalidReply);
            }, (_, _) => { }, token), () => Task.CompletedTask, CancellationToken.None));
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    [DataRow(14, 14)]
    [DataRow(17, 13)]
    [DataRow(32, 12)]
    public void ChildFailureSurvivesOuterSuccessAndStaleH3Scene(int index, int tile)
    {
        var trace = new H3WorkerTrace();
        void Send(string kind, object data) => trace.Observe(kind, JsonSerializer.SerializeToElement(data));
        Send("chunk-start", new { index = 49, total = 49 });
        Send("stage", new { stage = "ultra-restore", index, total = 49 });
        Send("vovr", new { phase = "tile-start", index, tile, tiles = 15, childPid = 100 });
        Send("vovr", new { phase = "failed", type = "OutOfMemoryError", requested = "1.00 GiB", free = 100L });
        Send("vovr", new { phase = "exit", childExit = 1 });
        Send("error", new { type = "RuntimeError", message = "VOVR V1 failed (1)" });
        using var failure = JsonDocument.Parse(trace.Failure(200, 0, false));
        var row = failure.RootElement;
        Assert.AreEqual(index, row.GetProperty("scene").GetInt32());
        Assert.AreEqual(index - 1, row.GetProperty("saved").GetInt32());
        Assert.AreEqual(tile, row.GetProperty("tile").GetInt32());
        Assert.AreEqual(1, row.GetProperty("childExit").GetInt32());
        Assert.AreEqual(0, row.GetProperty("exitCode").GetInt32());
        Assert.AreEqual("OutOfMemoryError", trace.ErrorType);
        Assert.IsTrue(trace.InnerFailed);
    }

    [TestMethod]
    public void VisibilityReviewIsLimitedToKnownUnlinkedPicturesAndNeverBindsThem()
    {
        const string answer = """
            {"shots":[{"index":8,"performerVisible":false,"referenceIndices":[1],"transition":"fresh",
            "prompt":{"phase1":"<Subject 1> and <Subject 3> appear.","phase2":"<Subject 77> leaves."}}]}
            """;
        SongClipReferenceRole[] roles = [new(1, "object", "A key."), new(3, "performer", "A singer.")];
        var repair = new SongClipDraftRepair();
        var schema = SongClipMontageProtocol.Schema(1, 3);
        Assert.AreSame(schema, repair.Review("", schema, 3, roles).Format);
        repair.Remember(answer);
        var request = repair.Review("fix", schema, 3, roles);
        var fields = JsonSerializer.SerializeToElement(request.Format)
            .GetProperty("json_schema").GetProperty("schema").GetProperty("properties");
        var review = fields.GetProperty("visibilityReview").GetProperty("properties");
        Assert.AreEqual(1, review.EnumerateObject().Count());
        Assert.AreEqual("visible_phase3", review.GetProperty("picture3").GetProperty("enum")[2].GetString());
        var reply = answer.Insert(1, "\"visibilityReview\":{\"picture3\":\"visible_phase1\"},");
        var raw = repair.WithoutReview(reply);
        Assert.DoesNotContain("visibilityReview", raw);
        Assert.IsTrue(SongClipDraftRepair.Conflicts(raw, roles).Any(c => c.Picture == 3 && c.Problem == "UnlinkedPicture"));
        Assert.IsTrue(SongClipDraftRepair.Conflicts(raw, roles).Any(c => c.Picture == 77 && c.Problem == "UnknownPicture"));
        Assert.AreEqual("{", repair.WithoutReview("{"));
    }

    [TestMethod]
    public void UncertainOrContradictorySecondAnswerNeverSilentlyChangesBindings()
    {
        SongClipReferenceRole[] roles = [new(2, "performer", "A singer."), new(4, "object", "A lamp.")];
        var first = new SongClipMontageShot(33, 100, 4, "A dimly lit stage.", [], "fresh", false, [], "wide", "eye_level");
        var repair = new SongClipDraftRepair();
        repair.Remember("""{"prompt":{"phase1":"<Subject 2> holds <Subject 4>."}}""");
        repair.Review("fix", SongClipMontageProtocol.Schema(1, 4), 2, roles);
        const string review = """{"visibilityReview":{"picture2":"uncertain","picture4":"visible_phase1"}}""";
        var error = Assert.ThrowsExactly<InvalidDataException>(() => repair.CheckReview(review, first, roles));
        var issue = (SongClipReferenceIssue)error.Data[nameof(SongClipReferenceIssue)]!;
        Assert.AreEqual("UnresolvedVisibility", issue.Key);
        Assert.AreEqual(33, issue.Scene);
        Assert.AreEqual("2, 4", issue.Pictures);
        var revised = first with { ReferenceIndices = [4], Prompt = "The lamp casts a soft shadow." };
        repair.CheckReview(review.Replace("uncertain", "hidden_throughout"), revised, roles);
        Assert.ThrowsExactly<InvalidDataException>(() => repair.CheckReview(
            review.Replace("uncertain", "hidden_throughout"), revised with { Prompt = "<Subject 2> on stage." }, roles));
        repair.CheckReview("""{"shots":[]}""", revised, roles); // Earlier stored format.
        Assert.IsEmpty(first.ReferenceIndices);
    }

    [TestMethod]
    public void ManualEditUsesTheActualLockedSelectionEvenWhenReplyOnlyContainsProse()
    {
        var shot = new SongClipMontageShot(4, 12, 3, "The singer waves.", [], "fresh", true, [1], "wide", "eye_level");
        SongClipReferenceRole[] roles = [new(1, "performer", "The singer."), new(3, "object", "A key.")];
        var repair = new SongClipDraftRepair(shot);
        repair.Remember("""{"index":4,"prompt":{"phase1":"<Subject 1> drops <Subject 3>."}}""");
        using var request = JsonDocument.Parse(repair.Input("{}", true, roles));
        var context = request.RootElement.GetProperty("repair");
        Assert.AreEqual(1, context.GetProperty("conflicts").GetArrayLength());
        Assert.AreEqual(3, context.GetProperty("conflicts")[0].GetProperty("picture").GetInt32());
        Assert.AreEqual(1, context.GetProperty("bindingChoices").GetProperty("fixedPictures")[0].GetInt32());
        var schema = repair.Review("", SongClipMontageProtocol.Schema(1, 3), 1, roles).Format;
        var questions = JsonSerializer.SerializeToElement(schema).GetProperty("json_schema").GetProperty("schema")
            .GetProperty("properties").GetProperty("visibilityReview").GetProperty("properties");
        Assert.IsTrue(questions.TryGetProperty("picture3", out _));
        Assert.IsFalse(questions.TryGetProperty("picture1", out _));
        CollectionAssert.AreEqual(new[] { 1 }, shot.ReferenceIndices);
    }

    [TestMethod]
    public void ASelectedPerformerIncorrectlyDeclaredHiddenNeedsTheSameDecision()
    {
        SongClipReferenceRole[] roles = [new(2, "performer", "A singer.")];
        var repair = new SongClipDraftRepair();
        repair.Remember("""{"referenceIndices":[2],"performerVisible":false,"prompt":{"phase1":"<Subject 2> fades away."}}""");
        var schema = repair.Review("", SongClipMontageProtocol.Schema(1, 2), 1, roles).Format;
        var questions = JsonSerializer.SerializeToElement(schema).GetProperty("json_schema").GetProperty("schema")
            .GetProperty("properties").GetProperty("visibilityReview").GetProperty("properties");
        Assert.IsTrue(questions.TryGetProperty("picture2", out _));
    }

    [TestMethod]
    public void LastAcceptedFrameWinsAtTechnicalCutWithoutEditingThePlanOrForcingAReplay()
    {
        const string move = "The gate closes completely.";
        var score = new SongClipScoreContext([], [new(0, move, "The gate is shut.", 1, true, true),
            new(45, "A train arrives at the platform.", "", 2, false, false) { PendingPictureChange = true }])
            { Prior = new("The gate is ajar.", 1, 8) };
        const string body = """
            {"acceptedPreviousShots":[{"index":1,"prompt":"We see an open gate. At 2.500 seconds into this shot, The gate is shut."}],
             "slots":[{"index":2,"approvedScene":{"action":["The gate closes completely.","A train arrives at the platform."]}}]}
            """;
        var writer = new SongClipScoreWriter(score);
        using var request = JsonDocument.Parse(writer.Input(body));
        var projected = request.RootElement.GetProperty("score");
        Assert.IsFalse(projected.TryGetProperty("prior", out _));
        var first = projected.GetProperty("phases")[0];
        Assert.AreEqual("The gate is shut.", first.GetProperty("startFrom").GetString());
        Assert.IsFalse(projected.GetProperty("phases")[1].TryGetProperty("startFrom", out _));
        Assert.Contains("startFrom", first.GetProperty("action").GetString()!);
        Assert.Contains("startFrom", projected.GetProperty("entry").GetProperty("rule").GetString()!);
        Assert.AreEqual(move, projected.GetProperty("motionAcrossCut").GetString());
        Assert.AreNotEqual(move, first.GetProperty("action").GetString());
        Assert.AreEqual(first.GetProperty("action").GetString(), request.RootElement.GetProperty("slots")[0]
            .GetProperty("approvedScene").GetProperty("action")[0].GetString());
        Assert.Contains("still in progress", projected.GetProperty("phases")[1].GetProperty("action").GetString()!);
        Assert.AreEqual(move, writer.Score.Phases[0].Action);
        Assert.AreEqual("The gate is ajar.", writer.Score.Prior!.Result);
        Assert.Contains("still open", writer.Input(body.Replace("The gate is shut.", "The gate is still open.")));
        var repeat = new SongClipScoreWriter(score with { Phases = [score.Phases[0] with { Continuation = false }, score.Phases[1]] });
        using var flashback = JsonDocument.Parse(repeat.Input(body));
        Assert.AreEqual(move, flashback.RootElement.GetProperty("score").GetProperty("phases")[0].GetProperty("action").GetString());
    }

    [TestMethod]
    public void RepairContainsTheExactDraftAndAllPhasesButNoNewBinding()
    {
        const string answer = """
            {"shots":[{"index":33,"performerVisible":false,"referenceIndices":[],"transition":"fresh",
            "prompt":{"phase1":"A hand of <Subject 2> remains visible.","phase2":"Mist has fully concealed <Subject 4>."}}]}
            """;
        var repair = new SongClipDraftRepair();
        repair.Remember(answer);
        const string body = """{"acceptedPreviousShots":[{"index":32}]}""";
        Assert.AreEqual(body, repair.Input(body, false));
        using var corrected = JsonDocument.Parse(repair.Input(body, true));
        var request = corrected.RootElement.GetProperty("repair");
        Assert.AreEqual(answer, request.GetProperty("rejectedAnswer").GetString());
        var conflicts = request.GetProperty("conflicts");
        Assert.AreEqual(2, conflicts.GetArrayLength());
        Assert.AreEqual("phase1", conflicts[0].GetProperty("field").GetString());
        Assert.AreEqual(2, conflicts[0].GetProperty("picture").GetInt32());
        Assert.AreEqual("phase2", conflicts[1].GetProperty("field").GetString());
        Assert.AreEqual(4, conflicts[1].GetProperty("picture").GetInt32());
        Assert.AreEqual(32, corrected.RootElement.GetProperty("acceptedPreviousShots")[0].GetProperty("index").GetInt32());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task StopOrPauseWinsIfWorkerReportsBrokenPipe(bool pause)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(10);
        var calls = 0;
        var work = controller.RunAsync(Job(), async token =>
        {
            if (++calls > 1) return true;
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { throw new IOException("broken pipe"); }
            return false;
        }, () => Task.CompletedTask, stop.Token);
        await started.Task.WaitAsync(timeout);
        if (pause)
        {
            await controller.PauseAsync().WaitAsync(timeout);
            Assert.AreEqual(BackgroundOperationPhase.Paused, controller.State!.Phase);
            Assert.AreEqual(1, calls);
            await controller.ResumeAsync(CancellationToken.None);
            Assert.IsTrue(await work.WaitAsync(timeout));
        }
        else
        {
            stop.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => work.WaitAsync(timeout));
        }
        Assert.AreEqual(pause ? 2 : 1, calls);
        Assert.IsTrue(controller.State!.ClipRepeats is null or []);
    }

    [TestMethod]
    public async Task PauseBetweenWorkersDefersThePendingRetry()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var n = 0;
        var timeout = TimeSpan.FromSeconds(10);
        var work = controller.RunAsync(Job(), _ =>
        {
            if (++n == 1) throw new IOException();
            return Task.FromResult(true);
        }, async () =>
        {
            released.TrySetResult();
            await unblock.Task.WaitAsync(timeout);
        }, CancellationToken.None);
        await released.Task.WaitAsync(timeout);
        var pause = controller.PauseAsync();
        unblock.TrySetResult();
        await pause.WaitAsync(timeout);
        Assert.AreEqual(1, n);
        Assert.AreEqual("pending", controller.State!.ClipRepeats!.Single().Status);
        await controller.ResumeAsync(CancellationToken.None);
        Assert.IsTrue(await work.WaitAsync(timeout));
        Assert.AreEqual(2, n);
    }

    [TestMethod]
    public async Task CancellationWhileRetiringWorkerWinsEvenIfUiAlreadyClosed()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var stop = new CancellationTokenSource();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        var calls = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() => controller.RunAsync<bool>(Job(), _ =>
        {
            calls++;
            SongClipRecovery.Current!.Listen((_, _) => throw new ObjectDisposedException("view"));
            throw new InvalidDataException();
        }, () => { stop.Cancel(); return Task.CompletedTask; }, stop.Token));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task PreserveOriginalDiagnosticsAcrossLongLogsAndIgnoreStaleEvents()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var report = VideoFailureReport.Enter(H3MusicRunner.Kind, "test", files.Root)!;
        report.MarkStarted();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        Task? stale = null;
        var unblock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var error = await Assert.ThrowsExactlyAsync<IOException>(() => controller.RunAsync<bool>(Job(), async _ =>
        {
            var active = SongClipRecovery.Current!;
            active.Work("restore", 14, 49, 14, 15, 13);
            if (++calls == 1)
            {
                stale = Task.Run(async () =>
                {
                    await unblock.Task;
                    Assert.IsNull(SongClipRecovery.Current);
                    active.Work("restore", 32);
                });
                active.WorkerFailure("{\"childPid\":14721}");
                active.Fault("OutOfMemoryError");
                throw new IOException();
            }
            unblock.SetResult();
            await stale!;
            for (int i = 0; i < 80; ++i) VideoFailureReport.Record("more " + i);
            throw new IOException();
        }, () => Task.CompletedTask, CancellationToken.None));
        await report.SaveAsync(error);
        var text = File.ReadAllText(Directory.GetFiles(files.Root, "LOPATA-video-*.txt").Single());
        Assert.Contains("14721", text);
        Assert.Contains("second attempt", text);
        Assert.Contains("repeat exhausted", text);
        Assert.AreEqual(2, calls);
    }
}
