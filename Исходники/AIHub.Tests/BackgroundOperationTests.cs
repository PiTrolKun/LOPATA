using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoEditor;
using Lopata.Inspector;

namespace AIHub.Tests;

[TestClass]
public sealed class BackgroundOperationTests
{
    [TestMethod]
    public async Task ExitDuringPausingSettlesWaiterAndPreservesCheckpoint()
    {
        using var lifetime = new CancellationTokenSource();
        var controller = new BackgroundOperationController(Store);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unwind = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = Input();
        var work = controller.RunAsync(input, async token =>
        {
            using var signal = token.Register(() => canceled.TrySetResult());
            controller.SaveCheckpoint(42);
            started.SetResult();
            await unwind.Task;
            token.ThrowIfCancellationRequested();
            return 0;
        }, () => Task.CompletedTask, lifetime.Token);

        var timeout = TimeSpan.FromSeconds(5);
        await started.Task.WaitAsync(timeout);
        var pause = controller.PauseAsync();
        await canceled.Task.WaitAsync(timeout);
        controller.CheckpointForExit();
        lifetime.Cancel();
        unwind.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => work.WaitAsync(timeout));
        await Assert.ThrowsAsync<OperationCanceledException>(() => pause.WaitAsync(timeout));
        await controller.WaitForAllIdleAsync().WaitAsync(timeout);
        Assert.IsFalse(controller.IsRunning);
        var recovered = new BackgroundOperationController(Store);
        recovered.Load();
        Assert.IsTrue(recovered.State!.UserPaused);
        Assert.AreEqual(42, recovered.State.Checkpoint!.Value.GetInt32());
        Assert.AreEqual(7, await controller.RunAsync(Input(), _ => Task.FromResult(7),
            () => Task.CompletedTask, CancellationToken.None));
    }

    private string _folder = null!;
    [TestInitialize] public void Initialize() => _folder = Path.Combine(Path.GetTempPath(), "lopata-background-" + Guid.NewGuid().ToString("N"));
    [TestCleanup] public void Cleanup()
    {
        var path = Path.GetFullPath(_folder);
        var temporary = Path.GetFullPath(Path.GetTempPath());
        if (!path.StartsWith(temporary, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(path).StartsWith("lopata-background-", StringComparison.Ordinal)) throw new InvalidOperationException();
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }
    private BackgroundOperationStore Store => new(Path.Combine(_folder, "operation.json"));
    private static BackgroundOperationState Input(double elapsed = 0) => new()
    { Kind = "test.queue", Title = "Queue", Input = JsonSerializer.SerializeToElement(new[] { "first", "second" }), ElapsedSeconds = elapsed };

    [TestMethod]
    [DataRow("SongClip.VisualPlanInvalid", "SongClip.VisualPlanInvalid")]
    [DataRow("private content", "InvalidDataException")]
    public async Task ScreenwriterFailureKeepsOnlyKnownPlanErrorWhileWaiting(string message, string expected)
    {
        var controller = new BackgroundOperationController(Store);
        var input = Input() with { Kind = "song.clip.screenwriter" };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => controller.RunAsync<string>(input,
            _ => Task.FromException<string>(new InvalidDataException(message)), () => Task.CompletedTask, CancellationToken.None));
        var state = controller.State!;
        Assert.AreEqual(BackgroundOperationPhase.Waiting, state.Phase);
        Assert.IsTrue(state.RequiresDecision);
        Assert.AreEqual(expected, state.Detail);
    }

    [TestMethod]
    public async Task BusyNoticeNamesTheBlockingTaskAndDistinguishesRunningFromWaitingForAChoice()
    {
        var controller = new BackgroundOperationController(Store);
        var choice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = Input() with { Kind = "video.shorts", Title = "Shorts" };
        var work = controller.RunAsync<int>(input, async _ =>
        {
            await choice.Task;
            throw new BackgroundOperationWaitingException("continue");
        }, () => Task.CompletedTask, CancellationToken.None);
        var localization = new LocalizationService();
        localization.Load("en");
        try
        {
            var running = BackgroundWorkNotice.Format(controller.BlockingState, localization.T);
            StringAssert.Contains(running, "Shorts");
            StringAssert.Contains(running, "is running");
            Assert.IsFalse(ComponentAuditFailures.IsEligible(new InvalidOperationException(BackgroundWorkNotice.Key)));
        }
        finally { choice.TrySetResult(); }
        await Assert.ThrowsExactlyAsync<BackgroundOperationWaitingException>(() => work);
        var waiting = BackgroundWorkNotice.Format(controller.BlockingState, localization.T);
        StringAssert.Contains(waiting, "Shorts");
        StringAssert.Contains(waiting, "choose Resume or Stop");
    }

    [TestMethod]
    public async Task GenerationHistoryRetainsStartAfterRestartAndExcludesAuxiliaryWork()
    {
        var controller = new BackgroundOperationController(Store);
        var output = Path.Combine(_folder, "scene.mp4");
        var input = Input() with { Kind = "video.shorts", Input = JsonSerializer.SerializeToElement(new { OutputPath = output }) };
        await Assert.ThrowsExactlyAsync<BackgroundOperationWaitingException>(() => controller.RunAsync<string>(input, async token =>
        {
            await Task.Delay(35, token);
            throw new BackgroundOperationWaitingException("continue");
        }, () => Task.CompletedTask, CancellationToken.None));
        var paused = controller.LoadGenerationHistory().Single();
        Assert.AreEqual(BackgroundOperationPhase.Waiting, paused.Phase);
        Assert.AreEqual(output, paused.GenerationHistory!.OutputPaths.Single());
        Assert.IsNotNull(paused.GenerationHistory.StartedUtc);
        Assert.IsTrue(paused.ElapsedSeconds > 0);

        var restarted = new BackgroundOperationController(Store);
        restarted.Load();
        var replay = restarted.LoadGenerationHistory().Single();
        Assert.AreEqual(paused.ElapsedSeconds, replay.ElapsedSeconds);
        Assert.AreEqual(paused.GenerationHistory.StartedUtc, replay.GenerationHistory!.StartedUtc);
        restarted.Register(input.Kind, async (state, token) => await restarted.RunAsync(state, async attempt =>
        {
            await Task.Delay(35, attempt);
            Assert.IsNotNull(GenerationHistory.ActiveSeconds);
            return output;
        }, () => Task.CompletedTask, token));
        await restarted.ResumeAsync(CancellationToken.None);
        await restarted.RunAsync(Input() with { Kind = "image_generation.prompt" }, _ => Task.FromResult(true),
            () => Task.CompletedTask, CancellationToken.None);
        var completed = restarted.LoadGenerationHistory().Single();
        Assert.AreEqual(BackgroundOperationPhase.Completed, completed.Phase);
        Assert.AreEqual(paused.GenerationHistory.StartedUtc, completed.GenerationHistory!.StartedUtc);
        Assert.AreEqual(output, completed.GenerationHistory.OutputPaths.Single());
        Assert.IsTrue(completed.ElapsedSeconds > paused.ElapsedSeconds);
    }

    [TestMethod]
    public async Task GenerationHistoryRetainsTimeWrittenInPublishedMetadata()
    {
        var controller = new BackgroundOperationController(Store);
        var input = Input() with { Kind = "video.shorts" };
        var output = Path.Combine(_folder, "scene.mp4");
        Directory.CreateDirectory(_folder);
        double? embeddedTime = null;
        await controller.RunAsync(input, async token =>
        {
            await VideoRuntime.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "color=c=red:s=64x64:r=24:d=0.25",
                "-c:v", "libopenh264", "-y", output], token);
            await GenerationVideoTiming.StampAsync(output, new OutputProvenance(), input.Kind, "LOPATA_VIDEO",
                async (args, cancellation) => { await VideoRuntime.RunAsync(false, args, cancellation); }, token);
            using var checkedMedia = await VideoRuntime.ProbeAsync(output, token);
            var tags = checkedMedia.RootElement.GetProperty("format").GetProperty("tags");
            embeddedTime = JsonSerializer.Deserialize<OutputProvenance>(tags.GetProperty("LOPATA_VIDEO").GetString()!)!.GenerationSeconds;
            Assert.AreEqual("h264", checkedMedia.RootElement.GetProperty("streams")[0].GetProperty("codec_name").GetString());
            return output;
        }, () => Task.CompletedTask, CancellationToken.None);
        Assert.IsNotNull(embeddedTime);
        Assert.AreEqual(embeddedTime.Value, controller.LoadGenerationHistory().Single().ElapsedSeconds);
    }

    [TestMethod]
    public async Task MusicHistoryRetagsExistingOutputWithoutChangingTheAudio()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "track.wav");
        await VideoRuntime.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
            "-t", "0.2", "-c:a", "pcm_s16le", path], CancellationToken.None);
        var payload = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(path, CancellationToken.None);
        var jobs = new MusicGenerationJobs(Path.Combine(_folder, "music"));
        var job = new MusicGenerationJob(Guid.NewGuid().ToString("N"), _folder, _folder, "Track", "pop", "", 1,
            DateTime.Now, [new(1, 2, path) { Completed = true, AudioHash = await MusicOutputPublisher.HashAsync(path, CancellationToken.None) }]);
        jobs.Save(job);
        var controller = new BackgroundOperationController(Store);
        await controller.RunAsync(Input() with { Kind = MusicGenerationRunner.BackgroundKind }, async token =>
        {
            await MusicGenerationTiming.StampAsync(jobs, job, token);
            return path;
        }, () => Task.CompletedTask, CancellationToken.None);
        var duration = controller.LoadGenerationHistory().Single().ElapsedSeconds;
        var tags = MusicLyricsTimingMetadata.Tags(await MusicLyricsTimingMetadata.ReadFile(path, CancellationToken.None));
        Assert.AreEqual(duration.ToString("R", System.Globalization.CultureInfo.InvariantCulture), tags["LOPATA_GENERATION_SECONDS"]);
        Assert.AreEqual(payload, await MusicLyricsTimingMetadata.AudioPayloadHashAsync(path, CancellationToken.None));
        Assert.AreEqual(await MusicOutputPublisher.HashAsync(path, CancellationToken.None), jobs.Load(job.Id).Variants[0].ResultHash);
    }

    [TestMethod]
    public async Task FinishedMusicWithLockedMp3RecoversHistoryAndProjectWithoutRegenerating()
    {
        var jobs = new MusicGenerationJobs(Path.Combine(_folder, "music"));
        var projects = new MusicProjects(Path.Combine(_folder, "projects"));
        var job = jobs.Create(_folder, Path.Combine(_folder, "audio"), "Тест", 1, 30, "rock", "",
            outputSettings: new() { Format = MusicAudioFormat.Mp3 });
        var path = job.Variants[0].ResultPath;
        var source = Path.Combine(_folder, "source.wav");
        await VideoRuntime.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo",
            "-t", "0.2", "-c:a", "pcm_s16le", source], CancellationToken.None);
        await MusicAudioEncoder.Default.EncodeAsync(source, path, MusicAudioFormat.Mp3, 160,
            new Dictionary<string, string>(), CancellationToken.None);
        var payload = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(path, CancellationToken.None);
        var hash = await MusicOutputPublisher.HashAsync(path, CancellationToken.None);
        var project = projects.AddRequest(projects.CreateDraft(), job.Id, MusicProjectSnapshot.FromJob(job));
        job = job with { ProjectId = project.Id, ProjectStep = 1, Variants =
            [job.Variants[0] with { Completed = true, ResultHash = hash, DurationSeconds = 0.2,
                KaraokeReadiness = MusicKaraokeReadiness.Ready }] };
        jobs.Save(job);
        projects.SetOutcome(project.Id, job.Id, MusicProjectOutcome.Failed, MusicGenerationTiming.LegacyWaitingDetail);
        var started = DateTimeOffset.UtcNow.AddSeconds(-52);
        var state = Input(52) with
        {
            Kind = MusicGenerationRunner.BackgroundKind, Project = job.Id,
            Input = JsonSerializer.SerializeToElement(new { JobId = job.Id }),
            Checkpoint = JsonSerializer.SerializeToElement(new { JobId = job.Id, Completed = 1, KaraokeSettled = 1 }),
            Phase = BackgroundOperationPhase.Waiting, Detail = MusicGenerationTiming.LegacyWaitingDetail, RequiresDecision = true,
            GenerationHistory = new(started, "Test", [])
        };
        var controller = new BackgroundOperationController(Store);
        Store.Save(state with { UserPaused = true });
        controller.Load();
        await MusicGenerationTiming.RecoverWaitingAsync(controller, jobs, projects, CancellationToken.None);
        Assert.IsTrue(controller.State!.UserPaused);
        Assert.AreEqual(BackgroundOperationPhase.Waiting, controller.State.Phase);

        Store.Save(state);
        controller.Load();
        using (File.OpenRead(path))
        {
            await MusicGenerationTiming.RecoverWaitingAsync(controller, jobs, projects, CancellationToken.None);
            var completed = controller.LoadGenerationHistory().Single();
            Assert.AreEqual(state.Id, completed.Id);
            Assert.AreEqual(BackgroundOperationPhase.Completed, completed.Phase);
            Assert.IsFalse(controller.HasPending);
            Assert.AreEqual(started, completed.GenerationHistory!.StartedUtc);
            Assert.AreEqual(path, completed.GenerationHistory.OutputPaths.Single());
            Assert.AreEqual(52d, completed.ElapsedSeconds);
            Assert.AreEqual(MusicProjectOutcome.Completed, projects.Load(project.Id).Steps.Single().Outcome);
            Assert.AreEqual(hash, await MusicOutputPublisher.HashAsync(path, CancellationToken.None));
            Assert.IsTrue(new MusicLyricsTimingStore(jobs).HasPendingMetadataCopy(job.Id, 0, false));
        }
        var recovered = jobs.Load(job.Id);
        var tags = MusicLyricsTimingMetadata.Tags(await MusicLyricsTimingMetadata.ReadFile(path, CancellationToken.None));
        Assert.AreEqual("52", tags["LOPATA_GENERATION_SECONDS"]);
        Assert.AreEqual(payload, await MusicLyricsTimingMetadata.AudioPayloadHashAsync(path, CancellationToken.None));
        Assert.AreEqual(MusicKaraokeReadiness.Ready, recovered.Variants[0].KaraokeReadiness);
        Assert.AreEqual(await MusicOutputPublisher.HashAsync(path, CancellationToken.None), recovered.Variants[0].ResultHash);
        Assert.IsFalse(new MusicLyricsTimingStore(jobs).HasPendingMetadataCopy(job.Id, 0, false));
    }

    [TestMethod]
    public async Task PauseWaitsForRetirementAndResumesOnlyUnfinishedStage()
    {
        var controller = new BackgroundOperationController(Store);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retiring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int first = 0, second = 0;
        var work = controller.RunAsync(Input(), async ct =>
        {
            if (controller.State?.Checkpoint is null) { first++; controller.SaveCheckpoint(1); }
            second++; started.TrySetResult();
            if (second == 1) await Task.Delay(Timeout.Infinite, ct);
            return "done";
        }, async () => { retiring.TrySetResult(); await retired.Task; }, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pause = controller.PauseAsync();
        await retiring.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(BackgroundOperationPhase.Pausing, controller.State!.Phase);
        Assert.IsFalse(pause.IsCompleted);
        retired.SetResult(); await pause.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(BackgroundOperationPhase.Paused, controller.State!.Phase);
        Assert.IsTrue(Store.Load()!.UserPaused);
        await controller.ResumeAsync(CancellationToken.None);
        Assert.AreEqual("done", await work.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.AreEqual(1, first); Assert.AreEqual(2, second);
    }

    [TestMethod]
    [DataRow("video.h3.generate")]
    [DataRow("video.vace13.generate")]
    [DataRow("video.shorts")]
    [DataRow("song.clip.h3_music_context")]
    [DataRow("song.clip.glitchframe")]
    [DataRow("song.clip.infinitetalk")]
    [DataRow("music.video")]
    [DataRow("video.external-song")]
    [DataRow("video.editor")]
    [DataRow("video-upscale")]
    [DataRow("video-upscale-partial")]
    public async Task VideoCrashRetriesOnceAndKeepsTheCompletedStage(string kind)
    {
        var controller = new BackgroundOperationController(Store);
        var completedStages = 0;
        var attempts = 0;
        var retired = 0;
        var result = await controller.RunAsync(Input() with { Kind = kind }, _ =>
        {
            if (controller.State!.Checkpoint is null)
            {
                completedStages++;
                controller.SaveCheckpoint(7);
            }
            if (++attempts == 1) throw VideoGenerationWorkerCrashException.FromExit(unchecked((int)0xC0000005), "native crash");
            Assert.AreEqual(1, retired);
            Assert.IsTrue(Store.Load()!.VideoCrashRetryUsed);
            Assert.AreEqual(7, controller.State!.Checkpoint!.Value.GetInt32());
            return Task.FromResult("done");
        }, () => { retired++; return Task.CompletedTask; }, CancellationToken.None);
        Assert.AreEqual("done", result);
        Assert.AreEqual(2, attempts);
        Assert.AreEqual(1, completedStages);
    }

    [TestMethod]
    public async Task RepeatedVideoCrashWaitsAndReloadDoesNotResetTheRetry()
    {
        var controller = new BackgroundOperationController(Store);
        var input = Input() with { Kind = "video.shorts" };
        var attempts = 0;
        Task<int> Crash(CancellationToken _)
        {
            attempts++;
            throw new VideoGenerationWorkerCrashException("native crash");
        }
        await Assert.ThrowsExactlyAsync<VideoGenerationWorkerCrashException>(() =>
            controller.RunAsync(input, Crash, () => Task.CompletedTask, CancellationToken.None));
        Assert.AreEqual(2, attempts);
        Assert.AreEqual(BackgroundOperationPhase.Waiting, Store.Load()!.Phase);
        Assert.AreEqual("VideoGeneration.WorkerCrashWaiting", Store.Load()!.Detail);
        var restarted = new BackgroundOperationController(Store);
        restarted.Load();
        restarted.Register(input.Kind, async (state, token) =>
            await restarted.RunAsync(state, Crash, () => Task.CompletedTask, token));
        await Assert.ThrowsExactlyAsync<VideoGenerationWorkerCrashException>(() => restarted.ResumeAsync(CancellationToken.None));
        Assert.AreEqual(3, attempts);
        Assert.IsTrue(Store.Load()!.VideoCrashRetryUsed);
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow(false)]
    [DataRow(true)]
    public async Task WorkspaceWorkerUsesTheSameBudgetAsTheController(bool vace)
    {
        var controller = new BackgroundOperationController(Store);
        var current = ApplicationBackgroundOperations.Current;
        ApplicationBackgroundOperations.Current = controller;
        var attempts = 0;
        var commits = 0;
        Task Commit() { commits++; return Task.CompletedTask; }
        try
        {
            var kind = vace ? "video.vace13.generate" : "video.h3.generate";
            await Assert.ThrowsAsync<VideoGenerationWorkerCrashException>(() =>
                controller.RunAsync(Input() with { Kind = kind }, async token =>
                {
                    if (vace)
                        await AIHub.Services.VideoPreparation.VideoVaceRecovery.RunAsync(new(), 5, _ =>
                        { attempts++; throw new AIHub.Services.VideoPreparation.VideoVaceWorkerCrashException("VACE"); }, Commit, _ => { }, token);
                    else
                        await AIHub.Services.VideoPreparation.VideoH3Recovery.RunAsync(new(), 5, _ =>
                        { attempts++; throw new AIHub.Services.VideoPreparation.VideoH3WorkerCrashException("H3"); }, Commit, _ => { }, token);
                    return true;
                }, () => Task.CompletedTask, CancellationToken.None));
            Assert.AreEqual(2, attempts);
            Assert.AreEqual(2, commits);
            Assert.IsTrue(Store.Load()!.VideoCrashRetryUsed);
        }
        finally { ApplicationBackgroundOperations.Current = current; }
    }

    [TestMethod]
    [DataRow("video.shorts", 1)]
    [DataRow("test.queue", unchecked((int)0xC0000005))]
    public async Task OtherFailuresDoNotUseVideoRetry(string kind, int exitCode)
    {
        var attempts = 0;
        var controller = new BackgroundOperationController(Store);
        await Assert.ThrowsAsync<IOException>(() => controller.RunAsync<int>(Input() with { Kind = kind }, _ =>
        {
            attempts++;
            throw VideoGenerationWorkerCrashException.FromExit(exitCode, "test failure");
        }, () => Task.CompletedTask, CancellationToken.None));
        Assert.AreEqual(1, attempts);
        Assert.IsFalse(Store.Load()!.VideoCrashRetryUsed);
    }

    [TestMethod]
    public void RestartRestoresWaitingWithoutOverridingExplicitPause()
    {
        Store.Save(Input() with { Phase = BackgroundOperationPhase.Running, UserPaused = true, Checkpoint = JsonSerializer.SerializeToElement(4) });
        var controller = new BackgroundOperationController(Store); controller.Load(); controller.SetCountdown(true);
        Assert.AreEqual(BackgroundOperationPhase.Waiting, controller.State!.Phase);
        Assert.IsTrue(controller.State.UserPaused); Assert.AreEqual(4, controller.State.Checkpoint!.Value.GetInt32());
    }

    [TestMethod]
    public async Task MemoryWarningParksTheQueueAndRuntimeFailureSurvivesReloadAndCpuRetry()
    {
        var operation = Input();
        var controller = new BackgroundOperationController(Store);
        var warning = InspectorDiagnostics.VideoMemoryWarning((long)(3.7 * (1L << 30)), 3L << 30, true);
        var released = false;
        async Task<int> Defer(CancellationToken token)
        {
            controller.SaveCheckpoint(7);
            await ApplicationInspector.ConfirmOrDeferAsync(new(true, warning), null, token);
            return 7;
        }
        await Assert.ThrowsAsync<InspectorDeferredException>(() => controller.RunAsync(operation, Defer,
            () => { released = true; return Task.CompletedTask; }, CancellationToken.None));
        var waiting = Store.Load()!;
        Assert.IsTrue(released);
        Assert.IsTrue(waiting.RequiresDecision);
        Assert.AreEqual(BackgroundOperationPhase.Waiting, waiting.Phase);
        Assert.AreEqual(warning, waiting.InspectorPreflightWarning);
        Assert.AreEqual(7, waiting.Checkpoint!.Value.GetInt32());

        var failure = new IOException("Local worker memory failure");
        async Task<int> Fail(CancellationToken token)
        {
            var attempt = await ApplicationInspector.BeginAttemptAsync("ACE fixture", "cuda", "cuda:1", token,
                3L << 30, 4L << 30, stage: "generating");
            await attempt.FailAsync(failure, token, InspectorOutcome.OutOfVideoMemory);
            throw failure;
        }
        await Assert.ThrowsAsync<IOException>(() => controller.RunAsync(waiting, Fail, () => Task.CompletedTask, CancellationToken.None));
        var failedAttempt = Store.Load()!.LastInspectorFailure!;
        Assert.AreEqual("cuda:1", failedAttempt.Device);
        Assert.AreEqual(InspectorOutcome.OutOfVideoMemory, failedAttempt.Outcome);
        Assert.AreEqual(operation.Id, failedAttempt.OperationId);

        var restarted = new BackgroundOperationController(Store);
        restarted.Load();
        Assert.AreEqual(failedAttempt, restarted.State!.LastInspectorFailure);
        await restarted.RunAsync(restarted.State, async token =>
        {
            var retry = await ApplicationInspector.BeginAttemptAsync("ACE fixture", "CPU", "cpu", token);
            retry.Succeed();
            return 7;
        }, () => Task.CompletedTask, CancellationToken.None);
        var completed = Store.Load()!;
        Assert.IsTrue(completed.InspectorAttempts > failedAttempt.Attempt);
        Assert.AreEqual(failedAttempt, completed.LastInspectorFailure);
        Assert.AreEqual(BackgroundOperationPhase.Completed, completed.Phase);
    }

    [TestMethod]
    public async Task AnotherControllerCannotRewriteRunningJobOrReplayItsStaleSnapshot()
    {
        var input = Input() with { Phase = BackgroundOperationPhase.Waiting };
        Store.Save(input);
        var owner = new BackgroundOperationController(Store);
        var stale = new BackgroundOperationController(Store);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool duplicate = false;
        owner.Register(input.Kind, async (state, token) =>
            await owner.RunAsync(state, async cancellation =>
            {
                entered.SetResult();
                await finish.Task.WaitAsync(cancellation);
                return 1;
            }, () => Task.CompletedTask, token));
        stale.Register(input.Kind, (_, _) => { duplicate = true; return Task.CompletedTask; });
        owner.Load();
        stale.Load();
        var running = owner.ResumeAsync(CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var fresh = new BackgroundOperationController(Store);
            fresh.Load();
            Assert.IsNull(fresh.State);
            Assert.AreEqual(BackgroundOperationPhase.Running, Store.Load()!.Phase);
            await Assert.ThrowsAsync<BackgroundOperationWaitingException>(() => stale.ResumeAsync(CancellationToken.None));
        }
        finally
        {
            finish.TrySetResult();
            await running.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await Assert.ThrowsAsync<BackgroundOperationWaitingException>(() => stale.ResumeAsync(CancellationToken.None));
        Assert.IsFalse(duplicate);
        Assert.AreEqual(BackgroundOperationPhase.Completed, Store.Load()!.Phase);
    }

    [TestMethod]
    public async Task CompletionCannotTurnIntoPhantomPausedTask()
    {
        var controller = new BackgroundOperationController(Store);
        await controller.RunAsync(Input(), _ => Task.FromResult(1), () => Task.CompletedTask, CancellationToken.None);
        await controller.PauseAsync();
        Assert.AreEqual(BackgroundOperationPhase.Completed, controller.State!.Phase);
        Assert.IsFalse(controller.HasPending);
    }

    [TestMethod]
    public async Task ResultAttentionSurvivesNewOperationAndNeedsMatchingAcknowledgement()
    {
        var controller = new BackgroundOperationController(Store); var first = Input(31);
        await controller.RunAsync(first, _ => Task.FromResult(1), () => Task.CompletedTask, CancellationToken.None);
        await controller.RunAsync(Input(), _ => Task.FromResult(2), () => Task.CompletedTask, CancellationToken.None);
        controller.Acknowledge("other"); Assert.IsTrue(controller.State!.NeedsAttention);
        controller.Acknowledge(first.Id); Assert.IsFalse(Store.Load()!.NeedsAttention);
    }

    [TestMethod]
    public void InvalidCheckpointWritePreservesPreviousFile()
    {
        var original = Input(); Store.Save(original);
        Assert.ThrowsExactly<System.IO.InvalidDataException>(() => Store.Save(original with { ElapsedSeconds = double.NaN }));
        Assert.AreEqual(original.Id, Store.Load()!.Id);
    }

    [TestMethod]
    public async Task NotificationObserverCannotInvalidateCompletedWork()
    {
        var controller = new BackgroundOperationController(Store);
        controller.Changed += () => throw new InvalidOperationException("observer");
        controller.Completed += _ => throw new InvalidOperationException("observer");
        Assert.AreEqual(42, await controller.RunAsync(Input(31), _ => Task.FromResult(42), () => Task.CompletedTask, CancellationToken.None));
        Assert.AreEqual(BackgroundOperationPhase.Completed, Store.Load()!.Phase);
    }

    [TestMethod]
    public async Task ExitKeepsCheckpointAndExplicitPauseAcrossRestart()
    {
        var controller = new BackgroundOperationController(Store);
        using var lifetime = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = controller.RunAsync(Input(31), async ct =>
        {
            controller.SaveCheckpoint("confirmed"); started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct); return 1;
        }, () => Task.CompletedTask, lifetime.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.PauseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        controller.CheckpointForExit(); lifetime.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await work);
        await controller.WaitForIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var restored = new BackgroundOperationController(Store); restored.Load();
        Assert.IsTrue(restored.State!.UserPaused); Assert.IsTrue(restored.State.ElapsedSeconds >= 31);
        Assert.AreEqual("confirmed", restored.State.Checkpoint!.Value.GetString());
        restored.CheckpointForExit(); Assert.IsTrue(Store.Load()!.ElapsedSeconds >= 31);
    }

    [TestMethod]
    public async Task TerminalExecutorFailureReleasesGateAndRetainsInputsAcrossRestart()
    {
        var controller = new BackgroundOperationController(Store); var input = Input(); var releases = 0;
        await Assert.ThrowsAsync<BackgroundOperationFailedException>(() => controller.RunAsync<int>(input, _ => {
            controller.SaveCheckpoint("first output published");
            throw new BackgroundOperationFailedException("Generation.RuntimeError");
        }, () => { releases++; return Task.CompletedTask; }, default));
        Assert.AreEqual(1, releases); Assert.IsFalse(controller.HasPending); Assert.IsFalse(controller.IsRunning);
        var restored = new BackgroundOperationController(Store); restored.Load();
        Assert.AreEqual(BackgroundOperationPhase.Failed, restored.State!.Phase); Assert.IsFalse(restored.HasPending);
        Assert.AreEqual(input.Id, restored.State.Id); Assert.IsTrue(JsonElement.DeepEquals(input.Input, restored.State.Input));
        Assert.AreEqual("first output published", restored.State.Checkpoint!.Value.GetString());
        using (restored.BeginAuxiliary()) { Assert.IsTrue(restored.IsRunning); }
        Assert.AreEqual(42, await restored.RunAsync(Input(), _ => Task.FromResult(42), () => Task.CompletedTask, default));
    }

    [TestMethod]
    public async Task PrivateTerminalFailureDoesNotPersistTheFinishedPrivateRun()
    {
        var controller = new BackgroundOperationController(Store);
        await Assert.ThrowsAsync<BackgroundOperationFailedException>(() => controller.RunAsync<int>(Input() with { Private = true },
            _ => throw new BackgroundOperationFailedException("Generation.RuntimeError"), () => Task.CompletedTask, default));
        Assert.AreEqual(BackgroundOperationPhase.Failed, controller.State!.Phase);
        Assert.IsNull(Store.Load()); Assert.IsFalse(controller.HasPending);
        Assert.IsFalse(Directory.Exists(Path.Combine(_folder, "Results")));
    }

    [TestMethod]
    public async Task UnconfirmedRetirementDoesNotReleaseTheModelGate()
    {
        var controller = new BackgroundOperationController(Store);
        await Assert.ThrowsAsync<BackgroundOperationFailedException>(() => controller.RunAsync<int>(Input(),
            _ => throw new BackgroundOperationFailedException("Generation.RuntimeError"),
            () => throw new IOException("retirement failed"), default));
        Assert.IsTrue(controller.HasPending); Assert.IsTrue(controller.State!.RequiresDecision);
    }

    [TestMethod]
    public async Task ResumeKeepsWaitingReasonForTheNextAttempt()
    {
        var input = Input() with { Phase = BackgroundOperationPhase.Waiting };
        Store.Save(input);
        var controller = new BackgroundOperationController(Store);
        controller.Load();
        controller.Register(input.Kind, (_, _) => Task.FromException(new BackgroundOperationWaitingException("resume_in_separate_process")));

        await Assert.ThrowsAsync<BackgroundOperationWaitingException>(() => controller.ResumeAsync(CancellationToken.None));

        Assert.AreEqual(BackgroundOperationPhase.Waiting, controller.State!.Phase);
        Assert.AreEqual("resume_in_separate_process", Store.Load()!.Detail);
    }

    [TestMethod]
    public async Task RefusedRequestCanBeResolvedWithoutDiscardingAnotherPendingTask()
    {
        var controller = new BackgroundOperationController(Store); var input = Input();
        await Assert.ThrowsAsync<BackgroundOperationWaitingException>(async () => await controller.RunAsync<int>(input,
            _ => throw new BackgroundOperationWaitingException("context_full"), () => Task.CompletedTask, CancellationToken.None));
        Assert.IsTrue(controller.HasPending); Assert.IsTrue(controller.State!.RequiresDecision);
        controller.DiscardPending("foreign"); Assert.IsTrue(controller.HasPending);
        controller.DiscardPending(input.Id); Assert.IsFalse(controller.HasPending);
        await controller.RunAsync(Input(), _ => Task.FromResult(42), () => Task.CompletedTask, CancellationToken.None);
        Assert.AreEqual(BackgroundOperationPhase.Completed, Store.Load()!.Phase);
    }

    [TestMethod]
    public async Task PauseCancellationCallbackMayCheckpointOnAnotherThread()
    {
        var controller = new BackgroundOperationController(Store);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var work = controller.RunAsync(Input(), async ct =>
        {
            if (++attempts > 1) return 42;
            // Captures the operation scope, but needs the controller lock from another thread.
            using var callback = ct.Register(() => Task.Run(() => controller.SaveCheckpoint("canceling")).GetAwaiter().GetResult());
            started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return 0;
        }, () => Task.CompletedTask, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.PauseAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual("canceling", Store.Load()!.Checkpoint!.Value.GetString());
        await controller.ResumeAsync(CancellationToken.None);
        Assert.AreEqual(42, await work.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [TestMethod]
    public async Task ViewingLatestResultDoesNotAcknowledgeAnOlderUnviewedResult()
    {
        var controller = new BackgroundOperationController(Store); var first = Input(31); var second = Input(31);
        await controller.RunAsync(first, _ => Task.FromResult(1), () => Task.CompletedTask, CancellationToken.None);
        await controller.RunAsync(second, _ => Task.FromResult(2), () => Task.CompletedTask, CancellationToken.None);
        controller.Acknowledge(second.Id); Assert.IsTrue(controller.State!.NeedsAttention);
        Assert.AreEqual(first.Id, controller.State.Notice!.Id);
        var restored = new BackgroundOperationController(Store); restored.Load();
        restored.Acknowledge(first.Id); Assert.IsFalse(Store.Load()!.NeedsAttention);
        Assert.HasCount(0, restored.State!.Notices);
    }
}
