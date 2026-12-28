using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal sealed partial class BackgroundOperationExecution
{
    private void StartClipRepeat(SongClip.SongClipRecovery clip, CancellationToken token)
    {
        if (clip.Pending is null) return;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_pauseRequested || _emergencyStopRequested || _state is not { Phase: BackgroundOperationPhase.Running } state)
                return;
            Persist(state with { ClipRepeats = clip.Started(), Detail = "SongClip.Recovery.Auto" });
        }
        NotifyChanged();
        token.ThrowIfCancellationRequested();
    }

    private bool ReserveClipRepeat(SongClip.SongClipRecovery clip, CancellationToken token, Exception error)
    {
        lock (_gate)
        {
            if (token.IsCancellationRequested || _pauseRequested || _emergencyStopRequested
                || _state is not { Phase: BackgroundOperationPhase.Running } state)
                return false;
            var repeat = clip.Fail(error);
            // Keep the legacy flag for older readers. It never limits other scenes.
            Persist(state with { ClipRepeats = clip.Records, VideoCrashRetryUsed = true, ElapsedSeconds = Elapsed,
                Detail = repeat ? "SongClip.Recovery.Auto" : FailureDetail(error) });
            OwnedProcessRegistry.Log(repeat ? "song_clip_retry_reserved" : "song_clip_retry_failed", state.Kind,
                detail: $"operation={state.Id}; {clip.Detail}");
            return repeat;
        }
    }

    private bool ReserveVideoCrashRetry(CancellationToken token, VideoGenerationWorkerCrashException error)
    {
        lock (_gate)
        {
            if (token.IsCancellationRequested || _pauseRequested || _emergencyStopRequested
                || _state is not { Phase: BackgroundOperationPhase.Running, VideoCrashRetryUsed: false } state
                || state.Input.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                return false;

            // Persist before launching another worker, including when the app is closed on that attempt.
            Persist(state with { VideoCrashRetryUsed = true, ElapsedSeconds = Elapsed, Detail = "VideoGeneration.AutoContinuing" });
            OwnedProcessRegistry.Log("video_generation_auto_continue", state.Kind,
                detail: $"operation={state.Id}; {error.RetryDetails}");
            return true;
        }
    }
}
