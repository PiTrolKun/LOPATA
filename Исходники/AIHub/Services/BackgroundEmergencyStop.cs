using AIHub.Models;
using System.Runtime.CompilerServices;

namespace AIHub.Services;

public sealed record EmergencyStopTask(string Id, string Title, string Kind, BackgroundOperationPhase Phase);
public sealed record EmergencyStopWorker(int Pid, string Component, DateTime Started);
public sealed record EmergencyStopPlan(IReadOnlyList<EmergencyStopTask> Tasks, IReadOnlyList<EmergencyStopWorker> Workers)
{
    public bool HasAuxiliary { get; init; }
    internal long AuxiliaryVersion { get; init; }
}

/// <summary>Stops only reviewed application jobs/workers; keeps every checkpoint and result.</summary>
public static class BackgroundEmergencyStop
{
    private static readonly TimeSpan PhaseTimeout = TimeSpan.FromSeconds(15);
    private static readonly ConditionalWeakTable<BackgroundOperationController, UnsettledWork> PreviousAttempts = new();
    private sealed class UnsettledWork
    {
        private readonly object _gate = new();
        private readonly List<Task> _tasks = [];
        internal Task[] Snapshot()
        {
            lock (_gate) { _tasks.RemoveAll(task => task.IsCompleted); return _tasks.ToArray(); }
        }
        internal Task Track(Task task)
        {
            lock (_gate) { _tasks.RemoveAll(previous => previous.IsCompleted); _tasks.Add(task); }
            return task;
        }
    }

    public static EmergencyStopPlan Capture(BackgroundOperationController controller, OwnedProcessRegistry registry)
    {
        controller.ReconcileStopConflicts();
        var auxiliary = controller.AuxiliaryState;
        return new(controller.PendingOperations.Select(state => new EmergencyStopTask(state.Id, state.Title, state.Kind, state.Phase)).ToArray(),
            registry.EmergencyWorkers()) { HasAuxiliary = auxiliary.Active, AuxiliaryVersion = auxiliary.Version };
    }

    public static Task ExecuteAsync(BackgroundOperationController controller, OwnedProcessRegistry registry,
        EmergencyStopPlan plan, Func<Task> releaseModels, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(releaseModels);
        // Checkpoint I/O, native termination and model retirement must never block WPF.
        return Task.Run(() => ExecuteCoreAsync(controller, registry, plan, releaseModels, token), CancellationToken.None);
    }

    private static async Task ExecuteCoreAsync(BackgroundOperationController controller, OwnedProcessRegistry registry,
        EmergencyStopPlan plan, Func<Task> releaseModels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Freeze starts first, then validate jobs: no unreviewed work may enter between
        // confirmation and cancellation. Validation failure has no destructive effects.
        var workers = registry.FreezeForEmergencyStop(plan.Workers);
        BackgroundOperationController.EmergencyLease? jobs = null;
        Task cancellation = Task.CompletedTask;
        var unsettled = PreviousAttempts.GetValue(controller, _ => new());
        var previousWork = unsettled.Snapshot();
        var stage = "confirmation";
        var timer = System.Diagnostics.Stopwatch.StartNew();
        // Never attribute another scenario's or a private fixture's cleanup to a public job.
        var candidates = controller.PendingOperations;
        var reportState = candidates.Count == 1 && !candidates[0].Private && !plan.HasAuxiliary ? candidates[0] : null;
        try
        {
            jobs = controller.BeginEmergencyStop(plan);
            workers.MarkStopping();
            stage = "workers";
            foreach (var task in plan.Tasks)
                OwnedProcessRegistry.Log("stop_reviewed", task.Kind, detail: $"{task.Id} {task.Phase}");
            foreach (var worker in plan.Workers)
                OwnedProcessRegistry.Log("stop_reviewed", worker.Component, worker.Pid, $"started={worker.Started:O}");
            cancellation = unsettled.Track(jobs.RequestAsync());
            await BoundedAsync(unsettled.Track(workers.StopAndWaitAsync()), token).ConfigureAwait(false);
            stage = "retirement";
            // A timeout cannot cancel arbitrary backend cleanup. A retry must wait
            // for it to settle before another retirement can release the gate.
            try { await BoundedAsync(Task.WhenAll(previousWork), token).ConfigureAwait(false); }
            catch when (!token.IsCancellationRequested && previousWork.All(work => work.IsCompleted)) { }
            await BoundedAsync(unsettled.Track(Task.Run(releaseModels, CancellationToken.None)), token).ConfigureAwait(false);
            stage = "drain";
            await BoundedAsync(cancellation, token).ConfigureAwait(false);
            await BoundedAsync(unsettled.Track(jobs.IdleAsync()), token).ConfigureAwait(false);
            // A locked final checkpoint cannot leave a phantom worker admission lock.
            workers.Complete();
            stage = "checkpoint";
            jobs.Complete();
            OwnedProcessRegistry.Log("stop_completed", "Application",
                detail: $"jobs={plan.Tasks.Count} workers={plan.Workers.Count} elapsedMs={timer.ElapsedMilliseconds}");
            if (workers.Forced) ReportIssue(reportState, "STOP_CHILD", "ok");
        }
        catch (Exception error)
        {
            if (jobs is not null && !token.IsCancellationRequested)
            {
                var issue = error is BackgroundOperationWaitingException ? "STOP_LOCK" :
                    stage == "checkpoint" ? "STOP_SAVE" : stage == "workers" ? "STOP_CHILD" : "STOP_TIMEOUT";
                error.Data["Background.Stop"] = stage;
                OwnedProcessRegistry.Log("stop_unconfirmed", "Application",
                    detail: $"stage={stage} elapsedMs={timer.ElapsedMilliseconds} reason={error.GetType().Name}");
                ReportIssue(reportState, issue, "failed");
            }
            // Observe late cancellation callback faults after a bounded wait.
            _ = cancellation.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
        finally
        {
            // Keep the scheduler reset gate until the registry has released its
            // freeze; a newly admitted task must never see a half-released reset.
            workers.Dispose();
            jobs?.Dispose();
        }
    }

    private static void ReportIssue(BackgroundOperationState? state, string issue, string recovery)
    {
        if (state is null) return;
        try { AIHub.Services.Reports.ReportEvents.StopIssue(state, issue, recovery); }
        catch (Exception error) { OwnedProcessRegistry.Log("stop_report_failed", "Application", detail: error.GetType().Name); }
    }

    private static async Task BoundedAsync(Task work, CancellationToken token)
    {
        try { await work.WaitAsync(PhaseTimeout, token).ConfigureAwait(false); }
        catch
        {
            _ = work.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }
}
