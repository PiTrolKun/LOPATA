using System.IO;
using System.Text.Json;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipRecoveryTests
{
    private const string Failure = "bad BUILD_CONST_KEY_MAP keys argument";
    private static BackgroundOperationState Job(string project) => new()
    {
        Kind = SongClipScreenwriter.Kind, Project = project, Title = "Writer",
        Input = JsonSerializer.SerializeToElement(new { project })
    };

    [TestMethod]
    public void OnlyAnIdentifiedInternalErrorDuringAnActiveSceneMayRestart()
    {
        var empty = JsonSerializer.SerializeToElement(new { });
        var start = JsonSerializer.SerializeToElement(new { index = 7 });
        var error = JsonSerializer.SerializeToElement(new { type = "SystemError", message = Failure });
        var trace = new H3WorkerTrace();
        trace.Observe("chunk-start", start);
        trace.Observe("error", error);
        Assert.AreEqual(7, trace.RetryScene);
        foreach (var renderer in new[] { null, SongClipDeno.Worker, SongClipUltra.Worker, SongClipUltraImprovements.Worker })
            Assert.IsTrue(trace.CanRestart(renderer, false, false, null, false));
        Assert.IsFalse(trace.CanRestart(null, true, false, null, false));
        Assert.IsFalse(trace.CanRestart(null, false, true, null, false));
        Assert.IsFalse(trace.CanRestart(null, false, false, "--cards", false));
        Assert.IsFalse(trace.CanRestart(null, false, false, null, true));
        Assert.IsFalse(trace.CanRestart(SongClipDeno.FinishWorker, false, false, null, false));
        foreach (var kind in new[] { "chunk", "cached", "stage", "complete", "verified" })
        {
            trace = new();
            trace.Observe("chunk-start", start);
            trace.Observe(kind, empty);
            trace.Observe("error", error);
            Assert.IsNull(trace.RetryScene);
        }
        foreach (var first in new[] { new { type = "SystemError", message = Failure + " in a prompt" },
            new { type = "ValueError", message = Failure }, new { type = "OutOfMemoryError", message = "CUDA out of memory" } })
        {
            trace = new();
            trace.Observe("chunk-start", start);
            trace.Observe("error", JsonSerializer.SerializeToElement(first));
            trace.Observe("error", error);
            Assert.IsNull(trace.RetryScene);
        }
        trace = new();
        trace.Observe("progress", start);
        trace.Observe("error", error);
        Assert.IsNull(trace.RetryScene);
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow(0, false)]
    [DataRow(1, true)]
    public async Task InternalFailureUsesOneDurableRestartAndKeepsThePrefix(int exitCode, bool failAgain)
    {
        var python = Environment.GetEnvironmentVariable("LOPATA_MONTAGE_STARTUP_PYTHON");
        if (python is null) { Assert.Inconclusive("Explicit installed Python path required."); return; }
        using var files = new VideoPreparationTests.TestFiles();
        var request = files.File("request.json");
        var job = Path.GetDirectoryName(request)!;
        var worker = files.File("simulation.py");
        await File.WriteAllTextAsync(request, "{}");
        await File.WriteAllTextAsync(worker, """
            import os, sys
            from pathlib import Path
            root = Path(sys.argv[1]).parent
            saved = root / 'prefix'
            print('@motion {"kind":"chunk-start","index":7,"total":49}', flush=True)
            if not saved.exists() or sys.argv[3] == 'True':
                if not saved.exists(): saved.write_text(str(os.getpid()))
                print('@motion {"kind":"error","type":"SystemError","message":"bad BUILD_CONST_KEY_MAP keys argument"}', flush=True)
                sys.exit(int(sys.argv[2]))
            assert int(saved.read_text()) != os.getpid()
            (root / 'worker-result.json').write_text('{}')
            """);
        var previous = ApplicationBackgroundOperations.Current;
        var store = new BackgroundOperationStore(files.File("operation.json"));
        var controller = new BackgroundOperationController(store);
        ApplicationBackgroundOperations.Current = controller;
        var attempts = 0;
        var releases = 0;
        var notices = new List<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var input = Job(Guid.NewGuid().ToString("N")) with { Kind = SongClipAttempt.Kind };
            var work = controller.RunAsync(input, async token =>
            {
                if (++attempts > 1)
                {
                    Assert.AreEqual(1, releases);
                    Assert.IsTrue(store.Load()!.VideoCrashRetryUsed);
                }
                await H3MusicRunner.RunWorkerOnceAsync(python, request, job, (_, message) => notices.Add(message), token, true, false, false,
                    SongClipUltraImprovements.Worker, null, [worker, request, exitCode.ToString(), failAgain.ToString()],
                    _ => { }, false);
                return true;
            }, () => { releases++; return Task.CompletedTask; }, timeout.Token);
            if (failAgain)
            {
                await Assert.ThrowsExactlyAsync<VideoGenerationWorkerCrashException>(() => work);
                Assert.AreEqual(BackgroundOperationPhase.Waiting, store.Load()!.Phase);
                Assert.IsTrue(store.Load()!.RequiresDecision);
            }
            else Assert.IsTrue(await work);
            Assert.AreEqual(2, attempts);
            Assert.AreEqual(1, notices.Count(message => message.Contains("worker-restart") && message.Contains("\"index\":7")));
            Assert.IsFalse(notices.Any(message => message.Contains(Failure)));
            var log = await File.ReadAllLinesAsync(files.File("progress.jsonl"));
            Assert.AreEqual(2, log.Count(line => line.Contains("worker-start")));
            Assert.AreEqual(failAgain ? 2 : 1, log.Count(line => line.Contains("worker-failure")));
            Assert.AreEqual(failAgain ? 0 : 1, log.Count(line => line.Contains("worker-complete")));
            Assert.IsTrue(store.Load()!.VideoCrashRetryUsed);
            Assert.IsTrue(File.Exists(files.File("prefix")));
        }
        finally { ApplicationBackgroundOperations.Current = previous; }
    }

    [TestMethod]
    public async Task PausedWriterReleasesEditorAndResumesOnlyOnRequest()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("operation.json")));
        var input = Job(Guid.NewGuid().ToString("N"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var releases = 0;
        controller.Register(input.Kind, async (saved, token) =>
        {
            Assert.AreEqual(input.Id, saved.Id);
            Assert.AreEqual(32, saved.Checkpoint!.Value.GetInt32());
            await controller.RunAsync(saved, _ => Task.FromResult(++calls), () => Task.CompletedTask, token);
        });
        var work = controller.RunAsync(input, async token =>
        {
            controller.SaveCheckpoint(32);
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return 0;
        }, () => { ++releases; return Task.CompletedTask; }, CancellationToken.None);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.PauseAsync(input.Id).WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<OperationCanceledException>(() => work);
        Assert.AreEqual(1, releases);
        Assert.AreEqual(0, calls);
        Assert.IsFalse(controller.HasLiveOperation(input.Id));
        Assert.IsTrue(controller.FindOperations(input.Kind, input.Project!).Single().UserPaused);
        await controller.ResumeAsync(input.Id, CancellationToken.None);
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task FailedWriterCanBeParkedAndFinishedWithoutTouchingOtherProjects()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("operation.json")));
        var other = Job(Guid.NewGuid().ToString("N")) with { Kind = SongClipAttempt.Kind };
        var input = Job(Guid.NewGuid().ToString("N"));
        var old = ApplicationBackgroundOperations.Current;
        ApplicationBackgroundOperations.Current = controller;
        try
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => controller.RunAsync<int>(input,
                _ => throw new InvalidDataException(SongClipMontageProtocol.InvalidReply), () => Task.CompletedTask, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ParkScreenwriterAsync(
                other.Project!, input.Id, () => Task.CompletedTask));
            Assert.IsTrue(controller.BlocksNewWork);
            await controller.ParkScreenwriterAsync(input.Project!, input.Id, () => Task.CompletedTask);
            Assert.IsFalse(controller.BlocksNewWork);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => controller.RunAsync<int>(other,
                _ => throw new InvalidDataException(), () => Task.CompletedTask, CancellationToken.None));
            var state = controller.FindOperations(input.Kind, input.Project!).Single();
            SongClipScreenwriterControl.RemoveWaiting(state);
            Assert.IsEmpty(controller.FindOperations(input.Kind, input.Project!));
            Assert.AreEqual(other.Id, controller.FindOperations(other.Kind, other.Project!).Single().Id);
        }
        finally { ApplicationBackgroundOperations.Current = old; }
    }

    [TestMethod]
    public async Task WriterReportAndTimelineOmitUntrustedTextAndDoNotEnableVideoRetries()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = Guid.NewGuid().ToString("N");
        var folder = store.Resolve(project, "screenwriter");
        var desktop = files.File("reports");
        Assert.IsFalse(VideoGenerationWorkerCrashException.SupportsRetry(SongClipScreenwriter.Kind));
        var error = new InvalidDataException(@"PRIVATE C:\people\secret");
        var issue = new SongClipReferenceIssue("UnlinkedPicture", 33, "2", "<Subject 2>") { Mentioned = [2, 4], Available = [1, 2, 3, 4] };
        error.Data[nameof(SongClipReferenceIssue)] = issue;
        using (var report = VideoFailureReport.Enter(SongClipScreenwriter.Kind, Guid.NewGuid().ToString("N"), desktop)!)
        {
            report.MarkStarted();
            VideoFailureReport.StartWriter(id => new(folder, id, Guid.NewGuid(), 1, false));
            VideoFailureReport.Writer!.Begin(false, true, 0, 32);
            VideoFailureReport.Writer.Record(SongClipWriterJournal.Action.Rejected, issue: issue);
            VideoFailureReport.Record("PRIVATE request or path");
            await report.SaveAsync(error);
        }
        var saved = Directory.GetFiles(desktop, "LOPATA-video-songclipscreenwriter-*.txt").Single();
        Assert.AreEqual(saved, error.Data[VideoFailureReport.SavedPath]);
        var log = await File.ReadAllTextAsync(saved);
        Assert.Contains("UnlinkedPicture", log);
        Assert.Contains("2, 4", log);
        Assert.Contains("32", log);
        Assert.DoesNotContain("PRIVATE", log);
        using (var report = VideoFailureReport.Enter(SongClipScreenwriter.Kind, "second", desktop)!)
        {
            report.MarkStarted();
            VideoFailureReport.RecordHandled("stage", error);
            await report.SaveAsync();
            await report.SaveAsync(new OperationCanceledException());
        }
        Assert.HasCount(1, Directory.GetFiles(desktop));
        await File.AppendAllTextAsync(Path.Combine(folder, "writer-events.jsonl"), "PRIVATE\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "script.json"), "{PRIVATE");
        await SongClipWriterJournal.ExportAsync(store, project, files.File("events.txt"), CancellationToken.None);
        var events = await File.ReadAllTextAsync(files.File("events.txt"));
        Assert.Contains("UnlinkedPicture", events);
        Assert.Contains("[gap]", events);
        Assert.Contains("Не удалось прочитать сохранённый сценарий", events);
        Assert.Contains("\"Marker\":2", events);
        Assert.DoesNotContain("PRIVATE", events);
    }
}
