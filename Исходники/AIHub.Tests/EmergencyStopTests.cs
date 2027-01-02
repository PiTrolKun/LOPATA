using System.Diagnostics;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class EmergencyStopTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static BackgroundOperationState Input(string title) => new() {
        Kind = "emergency.test", Title = title, Project = "test-project",
        Input = JsonSerializer.SerializeToElement(new { Source = title, Seed = 2048 }),
        Checkpoint = JsonSerializer.SerializeToElement(new { Completed = new[] { "part-1", "part-2" } })
    };

    [TestMethod]
    public async Task StopParksTasksWithoutRestoreHandlersAndPreservesCheckpointsResultsAndArtifacts()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var completed = Input("Already completed") with { Phase = BackgroundOperationPhase.Completed };
        fixture.Store.Save(completed);
        var resultPath = Path.Combine(fixture.Root, "Results", completed.Id + ".json");
        var resultBefore = File.ReadAllBytes(resultPath);
        var paused = Input("Paused") with { Phase = BackgroundOperationPhase.Paused, UserPaused = true };
        var waiting = Input("Waiting") with { Phase = BackgroundOperationPhase.Waiting, UserPaused = true };
        fixture.Store.Operation(paused.Id).Save(paused); fixture.Store.Operation(waiting.Id).Save(waiting);
        fixture.Store.Save(waiting); var controller = new BackgroundOperationController(fixture.Store); controller.Load();
        var active = Input("Running"); var started = Signal();
        using var lifetime = new CancellationTokenSource();
        var work = controller.RunAsync(active, async token => {
            controller.SaveCheckpoint(new { Completed = new[] { "part-1", "part-2" } }); started.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token); return 1;
        }, () => Task.CompletedTask, lifetime.Token);
        try {
            await started.Task.WaitAsync(Timeout);
            var plan = BackgroundEmergencyStop.Capture(controller, registry);
            Assert.HasCount(3, plan.Tasks);
            await BackgroundEmergencyStop.ExecuteAsync(controller, registry, plan, () => Task.CompletedTask).WaitAsync(Timeout);
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await work.WaitAsync(Timeout));
            foreach (var state in new[] { paused, waiting, active }) AssertStopped(fixture, state);
            Assert.HasCount(3, controller.StoppedOperations);
            await Assert.ThrowsAsync<BackgroundOperationWaitingException>(() => controller.ResumeAsync(active.Id, default));
            AssertStopped(fixture, active);
            Assert.IsFalse(controller.HasPending); Assert.IsFalse(controller.BlocksNewWork); Assert.IsFalse(controller.IsRunning);
            CollectionAssert.AreEqual(resultBefore, File.ReadAllBytes(resultPath)); fixture.AssertArtifactUnchanged();
            Assert.AreEqual(42, await controller.RunAsync(Input("New request"), _ => Task.FromResult(42), () => Task.CompletedTask, default));
        }
        finally { lifetime.Cancel(); await ObserveAsync(work); }
    }

    [TestMethod]
    public async Task NewOperationAfterConfirmationRejectsStalePlanBeforeCancelingAnything()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var controller = new BackgroundOperationController(fixture.Store); controller.Load();
        var oldPlan = BackgroundEmergencyStop.Capture(controller, registry); var input = Input("Started after review");
        var started = Signal(); var canceled = false; var releases = 0;
        using var lifetime = new CancellationTokenSource();
        var work = controller.RunAsync(input, async token => {
            using var registration = token.Register(() => canceled = true); started.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token); return 1;
        }, () => Task.CompletedTask, lifetime.Token);
        try {
            await started.Task.WaitAsync(Timeout); var before = File.ReadAllBytes(fixture.CheckpointPath);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => BackgroundEmergencyStop.ExecuteAsync(
                controller, registry, oldPlan, () => { releases++; return Task.CompletedTask; }));
            Assert.AreEqual("Background.Stop.PlanChanged", error.Message);
            Assert.IsFalse(canceled); Assert.AreEqual(0, releases); Assert.IsFalse(work.IsCompleted);
            Assert.AreEqual(BackgroundOperationPhase.Running, controller.State!.Phase);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.CheckpointPath)); fixture.AssertArtifactUnchanged();
        }
        finally { lifetime.Cancel(); await ObserveAsync(work); }
    }

    [TestMethod]
    public async Task ReplacedAuxiliaryWindowRequiresFreshConfirmation()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var controller = new BackgroundOperationController(fixture.Store); controller.Load();
        EmergencyStopPlan oldPlan;
        using (controller.BeginAuxiliary()) oldPlan = BackgroundEmergencyStop.Capture(controller, registry);
        using (controller.BeginAuxiliary()) {
            var releases = 0;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => BackgroundEmergencyStop.ExecuteAsync(
                controller, registry, oldPlan, () => { releases++; return Task.CompletedTask; }));
            Assert.AreEqual("Background.Stop.PlanChanged", error.Message); Assert.AreEqual(0, releases);
            Assert.IsTrue(controller.BlocksNewWork);
        }
        Assert.IsFalse(controller.BlocksNewWork);
    }

    [TestMethod]
    public async Task GateRemainsClosedUntilModelCleanupIsConfirmed()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Needs attention") with { Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true };
        var controller = fixture.Load(input); var entered = Signal(); var release = Signal();
        var stop = BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            async () => { entered.SetResult(); await release.Task; });
        try {
            await entered.Task.WaitAsync(Timeout);
            Assert.IsTrue(controller.BlocksNewWork); Assert.IsFalse(stop.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => controller.BeginAuxiliary());
            await Assert.ThrowsAsync<InvalidOperationException>(() => controller.RunAsync<int>(Input("Forbidden"),
                _ => throw new AssertFailedException("Executor entered while cleanup was pending"), () => Task.CompletedTask, default));
            Assert.Throws<InvalidOperationException>(() => registry.Start(MissingCommand(), "test.blocked"));
        }
        finally { release.TrySetResult(); await stop.WaitAsync(Timeout); }
        Assert.IsFalse(controller.BlocksNewWork); AssertStopped(fixture, input); fixture.AssertArtifactUnchanged();
    }

    [TestMethod]
    public async Task FailedCleanupKeepsBothGatesBlockedUntilSuccessfulEmergencyRetry()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Failed backend") with { Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true };
        var controller = fixture.Load(input);
        await Assert.ThrowsAsync<IOException>(() => BackgroundEmergencyStop.ExecuteAsync(controller, registry,
            BackgroundEmergencyStop.Capture(controller, registry), () => throw new IOException("Cleanup was not confirmed")));
        Assert.IsTrue(controller.BlocksNewWork); Assert.IsTrue(controller.State!.RequiresDecision);
        Assert.IsTrue(JsonElement.DeepEquals(input.Checkpoint!.Value, controller.State.Checkpoint!.Value));
        Assert.Throws<InvalidOperationException>(() => controller.BeginAuxiliary());
        Assert.Throws<InvalidOperationException>(() => registry.Start(MissingCommand(), "test.blocked"));
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        Assert.IsFalse(controller.BlocksNewWork); AssertStopped(fixture, input); fixture.AssertArtifactUnchanged();
    }

    [TestMethod]
    public async Task RetryCannotReleaseGateWhileCanceledAttemptsCleanupIsStillRunning()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Outstanding cleanup") with { Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true };
        var controller = fixture.Load(input); var oldCleanupEntered = Signal(); var finishOldCleanup = Signal();
        using var cancellation = new CancellationTokenSource();
        var firstStop = BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            async () => { oldCleanupEntered.SetResult(); await finishOldCleanup.Task; }, cancellation.Token);
        Task? retry = null;
        try {
            await oldCleanupEntered.Task.WaitAsync(Timeout); cancellation.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await firstStop.WaitAsync(Timeout));
            Assert.IsTrue(controller.BlocksNewWork); Assert.IsFalse(finishOldCleanup.Task.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => registry.Start(MissingCommand(), "test.blocked"));

            var freshCleanupCalls = 0; var retryEntered = Signal();
            controller.Changed += () => { if (controller.IsRunning) retryEntered.TrySetResult(); };
            retry = BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
                () => { Interlocked.Increment(ref freshCleanupCalls); return Task.CompletedTask; });
            await retryEntered.Task.WaitAsync(Timeout);
            var observation = Task.Delay(100);
            Assert.AreSame(observation, await Task.WhenAny(retry, observation), "Retry must wait for the old cleanup callback.");
            Assert.AreEqual(0, freshCleanupCalls); Assert.IsTrue(controller.BlocksNewWork);
            Assert.Throws<InvalidOperationException>(() => controller.BeginAuxiliary()); fixture.AssertArtifactUnchanged();

            finishOldCleanup.SetResult(); await retry.WaitAsync(Timeout);
            Assert.AreEqual(1, freshCleanupCalls); Assert.IsFalse(controller.BlocksNewWork);
            AssertStopped(fixture, input); fixture.AssertArtifactUnchanged();
        }
        finally {
            cancellation.Cancel(); finishOldCleanup.TrySetResult(); await ObserveAsync(firstStop);
            if (retry is not null) await ObserveAsync(retry);
        }
    }

    [TestMethod]
    public async Task LateExecutorUnwindCannotReopenGateOrResurrectCanceledCheckpoint()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var controller = new BackgroundOperationController(fixture.Store); var input = Input("Slow unwind");
        var started = Signal(); var cancellationObserved = Signal(); var allowUnwind = Signal(); var cleanup = Signal();
        using var lifetime = new CancellationTokenSource();
        var work = controller.RunAsync<int>(input, async token => {
            controller.SaveCheckpoint(new { Completed = new[] { "part-1", "part-2" } });
            using var registration = token.Register(() => cancellationObserved.TrySetResult()); started.SetResult();
            await allowUnwind.Task;
            throw new InvalidOperationException("Late backend unwind after cancellation");
        }, () => Task.CompletedTask, lifetime.Token);
        Task? stop = null;
        try {
            await started.Task.WaitAsync(Timeout);
            stop = BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
                () => { cleanup.TrySetResult(); return Task.CompletedTask; });
            await cancellationObserved.Task.WaitAsync(Timeout); await cleanup.Task.WaitAsync(Timeout);
            Assert.IsFalse(stop.IsCompleted); Assert.IsTrue(controller.BlocksNewWork);
            Assert.Throws<InvalidOperationException>(() => controller.BeginAuxiliary());
            fixture.AssertArtifactUnchanged();
            allowUnwind.SetResult();
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await work.WaitAsync(Timeout));
            await stop.WaitAsync(Timeout); await controller.WaitForAllIdleAsync().WaitAsync(Timeout);
            AssertStopped(fixture, input); Assert.IsFalse(controller.BlocksNewWork); fixture.AssertArtifactUnchanged();
            await Assert.ThrowsAsync<OperationCanceledException>(() => controller.RunAsync<int>(input,
                _ => throw new AssertFailedException("A canceled execution was resurrected"), () => Task.CompletedTask, default));
            AssertStopped(fixture, input);
        }
        finally {
            allowUnwind.TrySetResult(); lifetime.Cancel(); await ObserveAsync(work);
            if (stop is not null) await ObserveAsync(stop);
        }
    }

    [TestMethod]
    public async Task LockedResumeMirrorDoesNotLeavePhantomWorkBlockingStopOrRetry()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Resume") with { Phase = BackgroundOperationPhase.Paused, UserPaused = true };
        var controller = fixture.Load(input); var attempts = 0;
        controller.Register(input.Kind, (state, token) => controller.RunAsync(state,
            _ => Task.FromResult(++attempts), () => Task.CompletedTask, token));
        using (File.Open(fixture.CheckpointPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { await controller.ResumeAsync(input.Id, default); Assert.Fail("Locked checkpoint was overwritten."); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        Assert.AreEqual(0, attempts);
        Assert.IsFalse(controller.BlocksNewWork);
        await controller.WaitForAllIdleAsync().WaitAsync(Timeout);
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        AssertPaused(fixture, input);
        await controller.ResumeAsync(input.Id, default).WaitAsync(Timeout);
        Assert.AreEqual(1, attempts);
        Assert.IsEmpty(controller.PendingOperations);
    }

    [TestMethod]
    public async Task ExitWaitsForPreparationToFinishAfterCancellationBeforeRetiringModels()
    {
        using var fixture = new Fixture(); using var lifetime = new CancellationTokenSource();
        var input = Input("Restoring") with { Phase = BackgroundOperationPhase.Paused, UserPaused = true };
        var controller = fixture.Load(input);
        var started = Signal(); var cleaning = Signal(); var release = Signal();
        controller.Register(input.Kind, async (_, token) => {
            started.SetResult();
            try { await Task.Delay(System.Threading.Timeout.Infinite, token); }
            finally { cleaning.SetResult(); await release.Task.WaitAsync(Timeout); }
        });
        var resume = controller.ResumeAsync(input.Id, lifetime.Token);
        await started.Task.WaitAsync(Timeout);
        controller.CheckpointForExit(); lifetime.Cancel();
        await cleaning.Task.WaitAsync(Timeout);
        var idle = controller.WaitForAllIdleAsync();
        try { Assert.IsFalse(idle.IsCompleted); }
        finally { release.TrySetResult(); }
        await idle.WaitAsync(Timeout);
        await Assert.ThrowsAsync<OperationCanceledException>(() => resume);
        controller.Load();
        Assert.AreEqual(input.Id, controller.PausedOperations.Single().Id);
        Assert.IsFalse(controller.BlocksNewWork);
    }

    [TestMethod]
    public async Task FourSongClipPausesSurviveRepeatedStopRestartAndIndependentActions()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        string[] kinds = ["song.clip.lightpro", "song.clip.screenwriter", "song.clip.h3_music_context", "song.clip.direction.reference"];
        var inputs = kinds.Select(kind => Input(kind) with
            { Kind = kind, UserPaused = true, Phase = BackgroundOperationPhase.Paused }).ToArray();
        foreach (var input in inputs) fixture.Store.Operation(input.Id).Save(input);
        var resumed = new List<string>();
        BackgroundOperationController Reload()
        {
            var value = new BackgroundOperationController(fixture.Store);
            foreach (var kind in kinds)
                value.Register(kind, (state, token) => value.RunAsync(state, _ => {
                    resumed.Add(state.Id); return Task.FromResult(1);
                }, () => Task.CompletedTask, token));
            value.Load();
            return value;
        }
        var controller = Reload();
        for (var pass = 0; pass < 2; pass++)
        {
            var plan = BackgroundEmergencyStop.Capture(controller, registry);
            Assert.HasCount(pass == 0 ? 4 : 0, plan.Tasks); Assert.IsEmpty(plan.Workers);
            await BackgroundEmergencyStop.ExecuteAsync(controller, registry, plan, () => Task.CompletedTask).WaitAsync(Timeout);
            Assert.IsFalse(controller.BlocksNewWork);
            foreach (var input in inputs) AssertStopped(fixture, input);
            Assert.IsEmpty(controller.PendingOperations);
            Assert.IsEmpty(controller.PausedOperations);
            Assert.IsNull(controller.State);
            Assert.IsFalse(controller.CanRestore);
            Assert.IsFalse(controller.CanResumeFromIsland(inputs[2].Id));
            Assert.IsNull(controller.FindIslandOperation(inputs[2].Id));
        }
        controller.CheckpointForExit();
        controller = Reload();
        Assert.IsEmpty(controller.PausedOperations);
        Assert.HasCount(4, controller.StoppedOperations);
        var countdown = new BackgroundResumeCountdown();
        var beforeSleep = DateTimeOffset.UtcNow;
        countdown.Start(beforeSleep);
        controller.SetCountdown(true);
        Assert.AreEqual(0, countdown.Remaining(beforeSleep.AddSeconds(61)));
        await controller.ResumeAsync(default);
        Assert.IsEmpty(controller.PendingOperations);
        Assert.AreEqual(42, await controller.RunAsync(Input("New"), _ => Task.FromResult(42), () => Task.CompletedTask, default));
        Assert.IsEmpty(resumed);
        await controller.ResumeAsync(inputs[2].Id, default).WaitAsync(Timeout);
        Assert.HasCount(3, controller.StoppedOperations);
        controller.DiscardPending(inputs[0].Id, explicitAction: false);
        AssertStopped(fixture, inputs[0]);
        controller.DiscardPending(inputs[0].Id);
        controller = Reload();
        Assert.AreEqual(inputs[2].Id, resumed.Single());
        CollectionAssert.AreEquivalent(new[] { inputs[1].Id, inputs[3].Id }, controller.StoppedOperations.Select(item => item.Id).ToArray());
        Assert.IsFalse(controller.BlocksNewWork);
        fixture.AssertArtifactUnchanged();
    }

    [TestMethod]
    public async Task StopDuringLockedCheckpointStillCancelsWorkerAndUnblocksOtherJobsWhenIntentIsSafe()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Last valid step") with { Phase = BackgroundOperationPhase.Waiting };
        var controller = fixture.Load(input);
        var path = Path.Combine(fixture.Root, "Jobs", input.Id + ".json");
        FileStream? blocked = null;
        using var worker = registry.Start(IdleCommand(), "test.model");
        try
        {
            try
            {
                await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
                    () => { blocked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read); return Task.CompletedTask; }).WaitAsync(Timeout);
                Assert.Fail("Locked checkpoint was incorrectly confirmed.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            Assert.IsTrue(worker.HasExited);
            Assert.IsEmpty(registry.EmergencyWorkers());
            Assert.IsFalse(controller.BlocksNewWork);
            Assert.IsTrue(fixture.Store.Operation(input.Id).Load()!.ManualStopRequested);
            Assert.HasCount(1, BackgroundEmergencyStop.Capture(controller, registry).Tasks);
            Assert.AreEqual(42, await controller.RunAsync(Input("New request"), _ => Task.FromResult(42), () => Task.CompletedTask, default));
        }
        finally { blocked?.Dispose(); }
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        AssertStopped(fixture, input);
    }

    [TestMethod]
    public async Task HeldOperationDoesNotReceiveAFalseStopOrPreventNeighborCancellation()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var held = Input("Held") with { Phase = BackgroundOperationPhase.Paused, UserPaused = true };
        var controller = fixture.Load(held);
        var started = Signal();
        var active = Input("Neighbor");
        var work = controller.RunAsync(active, async token =>
        {
            started.TrySetResult(); await Task.Delay(System.Threading.Timeout.Infinite, token); return 1;
        }, () => Task.CompletedTask, default);
        await started.Task.WaitAsync(Timeout);
        using (var lease = fixture.Store.Operation(held.Id).TryOwnOperation())
        {
            Assert.IsNotNull(lease);
            await Assert.ThrowsAsync<BackgroundOperationWaitingException>(() => BackgroundEmergencyStop.ExecuteAsync(controller,
                registry, BackgroundEmergencyStop.Capture(controller, registry), () => Task.CompletedTask).WaitAsync(Timeout));
            await Assert.ThrowsAsync<OperationCanceledException>(async () => await work.WaitAsync(Timeout));
            AssertStopped(fixture, active);
            Assert.IsFalse(fixture.Store.Operation(held.Id).Load()!.ManuallyStopped);
            Assert.IsTrue(controller.BlocksNewWork);
            Assert.Throws<InvalidOperationException>(() => controller.BeginAuxiliary());
            Assert.AreEqual(held.Id, BackgroundEmergencyStop.Capture(controller, registry).Tasks.Single().Id);
        }
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        AssertStopped(fixture, held);
        Assert.IsFalse(controller.BlocksNewWork);
    }

    [TestMethod]
    public async Task DelayedActorCannotSpawnWorkOrOverwriteSameJobAfterExplicitResume()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var controller = new BackgroundOperationController(fixture.Store);
        var input = Input("Delayed callback");
        var ready = Signal(); var resumed = Signal(); var finish = Signal();
        Task stale = Task.CompletedTask;
        controller.Register(input.Kind, (state, ct) => controller.RunAsync(state, async _ =>
        {
            resumed.SetResult();
            await finish.Task.WaitAsync(Timeout);
            return 7;
        }, () => Task.CompletedTask, ct));
        controller.Load();
        var first = controller.RunAsync(input, async token =>
        {
            stale = Task.Run(async () =>
            {
                await resumed.Task.WaitAsync(Timeout);
                Assert.Throws<InvalidOperationException>(() => controller.SaveCheckpoint(new { Lost = true }));
                Assert.Throws<OperationCanceledException>(() => registry.Start(MissingCommand(), "stale"));
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    controller.RunAsync(Input("late retry"), _ => Task.FromResult(1), () => Task.CompletedTask, default));
                controller.DiscardPending(input.Id, explicitAction: false);
            });
            ready.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token);
            return 0;
        }, () => Task.CompletedTask, default);
        await ready.Task.WaitAsync(Timeout);
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await first);
        AssertStopped(fixture, input);
        var second = controller.ResumeAsync(input.Id, default);
        try { await stale.WaitAsync(Timeout); }
        finally { finish.TrySetResult(); await second.WaitAsync(Timeout); }
        var result = fixture.Store.Operation(input.Id).Load()!;
        Assert.AreEqual(BackgroundOperationPhase.Completed, result.Phase);
        Assert.IsTrue(JsonElement.DeepEquals(input.Checkpoint!.Value, result.Checkpoint!.Value));
        Assert.IsEmpty(controller.PendingOperations);
    }

    [TestMethod]
    public async Task StopCancelsOnlyTheCurrentAuxiliaryActionAndNeverItsEditorLifetime()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        using var editor = new CancellationTokenSource();
        var controller = new BackgroundOperationController(fixture.Store);
        using var lifetime = new CancellationTokenSource(Timeout);
        var ready = Signal();
        async Task AuxiliaryAsync(CancellationToken token)
        {
            using var lease = controller.BeginAuxiliary(ref token);
            ready.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token);
        }
        var work = AuxiliaryAsync(editor.Token);
        await ready.Task.WaitAsync(Timeout);
        var plan = BackgroundEmergencyStop.Capture(controller, registry);
        Assert.IsTrue(plan.HasAuxiliary);
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, plan, () => Task.CompletedTask, lifetime.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await work);
        Assert.IsFalse(editor.IsCancellationRequested);
        Assert.IsFalse(controller.BlocksNewWork);
        Assert.IsFalse(BackgroundEmergencyStop.Capture(controller, registry).HasAuxiliary);
        var next = editor.Token;
        using var lease = controller.BeginAuxiliary(ref next);
        next.ThrowIfCancellationRequested();
    }

    [TestMethod]
    public async Task InterruptedStopNeverAutostartsAndMustBeReconfirmed()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Interrupted") with { Phase = BackgroundOperationPhase.Pausing,
            ManualStopRequested = true, UserPaused = true, RequiresDecision = true };
        var controller = fixture.Load(input);
        var resumes = 0;
        controller.Register(input.Kind, (state, token) => controller.RunAsync(state,
            _ => Task.FromResult(++resumes), () => Task.CompletedTask, token));
        controller.SetCountdown(true);
        Assert.AreEqual(BackgroundOperationPhase.Waiting, controller.State!.Phase);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ResumeAsync(input.Id, default));
        Assert.AreEqual(0, resumes);
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        AssertStopped(fixture, input);
        await controller.ResumeAsync(input.Id, default);
        Assert.AreEqual(1, resumes);
    }

    [TestMethod]
    public async Task StopCancelsRestorerPreparingBeforeItsExecutorStarts()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Preparing restoration") with { Phase = BackgroundOperationPhase.Waiting, UserPaused = true };
        var controller = fixture.Load(input); var entered = Signal(); var canceled = Signal();
        controller.Register(input.Kind, async (_, token) => {
            using var registration = token.Register(() => canceled.TrySetResult()); entered.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token);
        });
        var resume = controller.ResumeAsync(input.Id, default);
        await entered.Task.WaitAsync(Timeout);
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        await canceled.Task.WaitAsync(Timeout); await Assert.ThrowsAsync<OperationCanceledException>(async () => await resume.WaitAsync(Timeout));
        AssertPaused(fixture, input); Assert.IsFalse(controller.BlocksNewWork); fixture.AssertArtifactUnchanged();
    }

    [TestMethod]
    public async Task RegistryStopsOnlyReviewedOwnedWorkersAndLeavesDictationAndUnregisteredProcessAlive()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        using var external = Process.Start(IdleCommand())!;
        using var worker = registry.Start(IdleCommand(), "test.model");
        using var voice = registry.Start(IdleCommand(), "VoiceInput.Test");
        var controller = new BackgroundOperationController(fixture.Store); controller.Load();
        var plan = BackgroundEmergencyStop.Capture(controller, registry);
        Assert.HasCount(1, plan.Workers); Assert.AreEqual(worker.Id, plan.Workers.Single().Pid);
        try {
            await BackgroundEmergencyStop.ExecuteAsync(controller, registry, plan, () => Task.CompletedTask).WaitAsync(Timeout);
            await worker.WaitForExitAsync().WaitAsync(Timeout);
            Assert.IsFalse(voice.HasExited); Assert.IsFalse(external.HasExited);
            Assert.IsTrue(registry.GetSnapshot().Any(snapshot => snapshot.Pid == voice.Id));
            Assert.IsFalse(registry.GetSnapshot().Any(snapshot => snapshot.Pid == worker.Id));
        }
        finally { registry.Dispose(); await StopOwnProbeAsync(external); }
    }

    [TestMethod]
    public async Task NewWorkerAfterReviewRejectsPlanBeforeCancelingOldWorkerOrTask()
    {
        using var fixture = new Fixture(); using var registry = new OwnedProcessRegistry();
        var input = Input("Waiting review") with { Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true };
        var controller = fixture.Load(input);
        using var first = registry.Start(IdleCommand(), "test.first");
        var plan = BackgroundEmergencyStop.Capture(controller, registry);
        using var added = registry.Start(IdleCommand(), "test.added"); var before = File.ReadAllBytes(fixture.CheckpointPath);
        var releases = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => BackgroundEmergencyStop.ExecuteAsync(controller, registry,
            plan, () => { releases++; return Task.CompletedTask; }));
        Assert.AreEqual("Background.Stop.PlanChanged", error.Message); Assert.AreEqual(0, releases);
        Assert.IsFalse(first.HasExited); Assert.IsFalse(added.HasExited);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(fixture.CheckpointPath)); fixture.AssertArtifactUnchanged();
    }

    [TestMethod]
    [DataRow("VoiceInput.GigaAm", true)]
    [DataRow("VoiceInput.Whisper", true)]
    [DataRow("VoiceInput", false)]
    [DataRow("test.VoiceInput.GigaAm", false)]
    [DataRow("voiceinput.GigaAm", false)]
    public void DictationExemptionIsAnExactComponentNamespace(string component, bool exempt) =>
        Assert.AreEqual(exempt, OwnedProcessRegistry.IsEmergencyExempt(component));

    private static void AssertPaused(Fixture fixture, BackgroundOperationState original)
    {
        var saved = fixture.Store.Operation(original.Id).Load()!;
        Assert.AreEqual(BackgroundOperationPhase.Paused, saved.Phase);
        Assert.IsTrue(saved.UserPaused);
        Assert.IsFalse(saved.RequiresDecision);
        Assert.AreEqual(original.Id, saved.Id);
        Assert.IsTrue(JsonElement.DeepEquals(original.Input, saved.Input));
        Assert.IsTrue(JsonElement.DeepEquals(original.Checkpoint!.Value, saved.Checkpoint!.Value));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GlobalStopHidesRegisteredWorkAndIdlePausesUntilManualResume(bool pauseFirst)
    {
        using var fixture = new Fixture();
        using var registry = new OwnedProcessRegistry();
        var parked = Input("Already paused") with { Phase = BackgroundOperationPhase.Paused, UserPaused = true };
        var controller = fixture.Load(parked);
        var active = Input("New render");
        var started = Signal();
        var resumes = new List<string>();
        Task Restore(BackgroundOperationState state, CancellationToken token)
        {
            resumes.Add(state.Id);
            return controller.RunAsync(state, _ => Task.FromResult(42), () => Task.CompletedTask, token);
        }
        controller.Register(active.Kind, Restore);
        var work = controller.RunAsync(active, async token =>
        {
            controller.SaveCheckpoint(new { Completed = new[] { "part-1", "part-2" } });
            started.SetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, token);
            return 0;
        }, () => Task.CompletedTask, default);
        await started.Task.WaitAsync(Timeout);
        Assert.HasCount(1, controller.PausedOperations);
        if (pauseFirst)
        {
            await controller.PauseAsync(active.Id).WaitAsync(Timeout);
            Assert.IsTrue(controller.HasLiveOperation(active.Id));
            AssertPaused(fixture, active);
        }
        Task Stop() => BackgroundEmergencyStop.ExecuteAsync(controller, registry,
            BackgroundEmergencyStop.Capture(controller, registry), () => Task.CompletedTask).WaitAsync(Timeout);
        await Stop();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await work.WaitAsync(Timeout));
        AssertPaused(fixture, active);
        AssertPaused(fixture, parked);
        Assert.IsFalse(controller.IsRunning);
        Assert.IsFalse(controller.BlocksNewWork);
        var prior = controller.StoppedOperations.Single(x => x.Id == parked.Id).UpdatedUtc;
        await Stop();
        Assert.AreEqual(prior, controller.StoppedOperations.Single(x => x.Id == parked.Id).UpdatedUtc);
        Assert.IsEmpty(controller.PausedOperations);
        Assert.HasCount(2, controller.StoppedOperations);
        Assert.IsEmpty(resumes);
        await controller.ResumeAsync(active.Id, default).WaitAsync(Timeout);
        Assert.AreEqual(active.Id, resumes.Single());
        Assert.AreEqual(BackgroundOperationPhase.Completed, fixture.Store.Operation(active.Id).Load()!.Phase);
        controller = new BackgroundOperationController(fixture.Store);
        controller.Register(parked.Kind, Restore);
        controller.Load();
        Assert.AreEqual(parked.Id, controller.StoppedOperations.Single().Id);
        controller.SetCountdown(true);
        AssertPaused(fixture, parked);
        await controller.ResumeAsync(parked.Id, default).WaitAsync(Timeout);
        CollectionAssert.AreEqual(new[] { active.Id, parked.Id }, resumes);
        Assert.IsEmpty(controller.PendingOperations);
        fixture.AssertArtifactUnchanged();
    }

    [TestMethod]
    public async Task FailedRetirementBlocksResumeUntilStopSucceedsAndLocalCancelStillDiscards()
    {
        using var fixture = new Fixture();
        using var registry = new OwnedProcessRegistry();
        var input = Input("Awaiting a decision") with { Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true };
        var controller = fixture.Load(input);
        controller.Register(input.Kind, (_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<IOException>(() => BackgroundEmergencyStop.ExecuteAsync(controller, registry,
            BackgroundEmergencyStop.Capture(controller, registry), () => throw new IOException("model still in use")));
        Assert.IsTrue(controller.BlocksNewWork);
        Assert.IsEmpty(controller.PausedOperations);
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, BackgroundEmergencyStop.Capture(controller, registry),
            () => Task.CompletedTask).WaitAsync(Timeout);
        AssertPaused(fixture, input);
        Assert.IsFalse(controller.BlocksNewWork);
        controller.DiscardPending(input.Id);
        Assert.AreEqual(BackgroundOperationPhase.Canceled, fixture.Store.Operation(input.Id).Load()!.Phase);
        Assert.IsEmpty(controller.PendingOperations);
    }

    private static void AssertStopped(Fixture fixture, BackgroundOperationState original)
    {
        AssertPaused(fixture, original);
        var saved = fixture.Store.Operation(original.Id).Load()!;
        Assert.IsTrue(saved.ManuallyStopped);
        Assert.IsFalse(saved.ManualStopRequested);
        Assert.AreEqual(original.Project, saved.Project);
    }
    private static ProcessStartInfo IdleCommand() => new("cmd.exe") {
        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
        ArgumentList = { "/d", "/c", "ping -n 60 127.0.0.1 >nul" }
    };
    private static ProcessStartInfo MissingCommand() => new("missing-emergency-test-" + Guid.NewGuid().ToString("N") + ".exe") { UseShellExecute = false };
    private static async Task StopOwnProbeAsync(Process process)
    { if (!process.HasExited) process.Kill(entireProcessTree: true); await process.WaitForExitAsync().WaitAsync(Timeout); }
    private static async Task ObserveAsync(Task task)
    { try { await task.WaitAsync(Timeout); } catch (OperationCanceledException) { } catch (InvalidOperationException) { } }

    private sealed class Fixture : IDisposable
    {
        private readonly MusicProjectTests.Files _files = new();
        private readonly byte[] _artifact = [1, 3, 5, 7, 9];
        public string Root => _files.Root;
        public string CheckpointPath => Path.Combine(Root, "operation.json");
        public BackgroundOperationStore Store => new(CheckpointPath);
        public Fixture() { Directory.CreateDirectory(Root); File.WriteAllBytes(Path.Combine(Root, "completed-part.mp4"), _artifact); }
        public BackgroundOperationController Load(BackgroundOperationState state)
        { Store.Save(state); var controller = new BackgroundOperationController(Store); controller.Load(); return controller; }
        public void AssertArtifactUnchanged() => CollectionAssert.AreEqual(_artifact, File.ReadAllBytes(Path.Combine(Root, "completed-part.mp4")));
        public void Dispose() => _files.Dispose();
    }
}
