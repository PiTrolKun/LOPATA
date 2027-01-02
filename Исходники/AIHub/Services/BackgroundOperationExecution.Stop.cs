using System.IO;
using AIHub.Models;

namespace AIHub.Services;

internal sealed partial class BackgroundOperationExecution
{
    private bool _stopConflict, _retiredAfterStop;
    internal bool StopCheckpointProtected
    {
        get { lock (_gate) return _retiredAfterStop && _state is { UserPaused: true } && !_running; }
    }

    // The local mail scheduler has its own durable input queue and a manual Resume
    // command. Re-arm only that exact job and only from this command.
    internal void ResumeMailSchedule()
    {
        lock (_gate)
        {
            if (_state is not { Kind: MailHub.MailHubScheduler.Kind, ManuallyStopped: true, Private: true }) return;
            Persist(_state with { Phase = BackgroundOperationPhase.Waiting, UserPaused = false, ManuallyStopped = false });
            _retiredAfterStop = false;
        }
        NotifyChanged();
    }

    // Called on a retry only. Never write a stale copy over a different instance's checkpoint.
    internal void ReconcileStopConflict()
    {
        lock (_gate)
        {
            if (!_stopConflict || _running || _state is null) return;
            using var ownership = TryOwnProcess(checkCurrent: false);
            if (ownership is null || _store.Load() is not { } latest || latest.Id != _state.Id) return;
            if (latest.UpdatedUtc != _state.UpdatedUtc)
            {
                _state = latest;
                _emergencyStopRequested = latest.ManualStopRequested;
                _retiredAfterStop = _pauseRequested = false;
            }
            _stopConflict = false;
        }
    }

    internal Task RequestEmergencyStopAsync()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            if (_state is null || IsFinal(_state.Phase)) return Task.CompletedTask;
            _emergencyStopRequested = _pauseRequested = true;
            _elapsed.Stop();
            _paused?.TrySetCanceled();
            cancellation = _runCancellation;
            // A failed intent write must not interrupt cancellation of this or adjacent jobs.
            // Recheck the stored revision under the exclusive lease at final confirmation.
            try
            {
                if (!TryPersist(_state with { Phase = BackgroundOperationPhase.Pausing, UserPaused = true,
                    ManuallyStopped = false, ManualStopRequested = true, RequiresDecision = true,
                    ElapsedSeconds = _running ? Elapsed : _state.ElapsedSeconds }))
                    _stopConflict = true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                OwnedProcessRegistry.Log("stop_intent_write_failed", _state.Kind, detail: $"{_state.Id} {error.GetType().Name}");
            }
        }
        NotifyChanged();
        try { return cancellation?.CancelAsync() ?? Task.CompletedTask; }
        catch (ObjectDisposedException) when (!IsRunning) { return Task.CompletedTask; }
    }

    internal void ConfirmEmergencyStop()
    {
        lock (_gate)
        {
            if (_running || _auxiliaryRunning) throw new InvalidOperationException("Background.Stop.NotIdle");
            if (_state is null || IsFinal(_state.Phase)) return;
            if (!_emergencyStopRequested) throw new InvalidOperationException("Background.Stop.NotIdle");
            // A stale local pause is not proof that another owner released this job.
            _retiredAfterStop = false;
            using var ownership = TryOwnProcess();
            if (ownership is null)
            {
                _stopConflict = true;
                throw new BackgroundOperationWaitingException("Tray.OperationHeldElsewhere");
            }
            _retiredAfterStop = true;
            // Retain every input even when its adapter is currently unavailable.
            var elapsed = _runCancellation is null && _elapsed.ElapsedTicks == 0 ? _state.ElapsedSeconds
                : Math.Max(Elapsed, _state.ElapsedSeconds);
            Persist(_state with { Phase = BackgroundOperationPhase.Paused, UserPaused = true, RequiresDecision = false,
                ManualStopRequested = false, ManuallyStopped = true, ElapsedSeconds = elapsed });
            if (_store.Load() is not { ManuallyStopped: true, UserPaused: true, Phase: BackgroundOperationPhase.Paused } saved ||
                saved.Id != _state.Id || saved.UpdatedUtc != _state.UpdatedUtc)
                throw new IOException("Background.Stop.CheckpointMismatch");
            _islandFailure = default;
            _stopConflict = _emergencyStopRequested = _pauseRequested = false;
        }
        NotifyChanged();
    }
}
