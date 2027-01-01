using System.IO;
using AIHub.Services;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class StandAuxiliaryStopTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ConfirmedStopCancelsStandAndWaitsForItsCleanupAndJournal(bool brokenPipe)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var registry = new OwnedProcessRegistry();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("operation.json")));
        var prior = ApplicationBackgroundOperations.Current;
        using var window = new CancellationTokenSource();
        var started = Signal();
        var cancelled = Signal();
        var release = Signal();
        var calls = 0;
        var history = files.File("history");
        var scratch = files.File("scratch");
        var stop = Task.CompletedTask;
        ApplicationBackgroundOperations.Current = controller;
        var work = StandService.RunAtAsync("CLIP-02@1", "", 1, null, window.Token, history, scratch,
            async (run, _, token) =>
            {
                Interlocked.Increment(ref calls);
                run.Begin("prepare");
                started.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    await release.Task;
                    if (brokenPipe) throw new IOException("Worker closed its pipe during STOP");
                    throw;
                }
            });
        try
        {
            await started.Task.WaitAsync(Limit);
            var plan = BackgroundEmergencyStop.Capture(controller, registry);
            Assert.IsTrue(plan.HasAuxiliary);
            Assert.IsEmpty(plan.Tasks);
            stop = BackgroundEmergencyStop.ExecuteAsync(controller, registry, plan, () => Task.CompletedTask);
            await cancelled.Task.WaitAsync(Limit);
            Assert.IsFalse(stop.IsCompleted);
            Assert.IsTrue(controller.BlocksNewWork);
            Assert.IsFalse(controller.WaitForAllIdleAsync().IsCompleted);
            Assert.IsFalse(window.IsCancellationRequested);
            release.TrySetResult();
            await stop.WaitAsync(Limit);
            var entry = StandJournal.ReadHistory(history).Single();
            Assert.AreEqual("cancelled", entry.Status);
            Assert.AreEqual("Cancelled", entry.Reason);
            Assert.AreEqual("prepare", entry.Step);
            Assert.AreEqual(entry, await work.WaitAsync(Limit));
            Assert.AreEqual(1, calls);
            Assert.IsFalse(controller.BlocksNewWork);
            Assert.IsFalse(Directory.EnumerateFileSystemEntries(scratch).Any());
            Assert.IsTrue(controller.WaitForAllIdleAsync().IsCompleted);
            using var next = controller.BeginAuxiliary();
        }
        finally
        {
            release.TrySetResult();
            window.Cancel();
            try { await Task.WhenAll(work, stop).WaitAsync(Limit); }
            finally { ApplicationBackgroundOperations.Current = prior; }
        }
    }

    [TestMethod]
    public async Task OldConfirmationCannotCancelAReplacementOrACompletedAuxiliary()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var registry = new OwnedProcessRegistry();
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("operation.json")));
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        EmergencyStopPlan stale;
        using (controller.BeginAuxiliary("Stand.Busy", first))
            stale = BackgroundEmergencyStop.Capture(controller, registry);
        using (controller.BeginAuxiliary("Stand.Busy", second))
        {
            var failure = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                BackgroundEmergencyStop.ExecuteAsync(controller, registry, stale, () => Task.CompletedTask));
            Assert.AreEqual("Background.Stop.PlanChanged", failure.Message);
            Assert.IsTrue(controller.BlocksNewWork);
            Assert.IsFalse(second.IsCancellationRequested);
        }
        var plan = BackgroundEmergencyStop.Capture(controller, registry);
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, plan, () => Task.CompletedTask).WaitAsync(Limit);
        Assert.IsFalse(first.IsCancellationRequested);
        Assert.IsFalse(second.IsCancellationRequested);
        Assert.IsFalse(controller.BlocksNewWork);
    }
}
