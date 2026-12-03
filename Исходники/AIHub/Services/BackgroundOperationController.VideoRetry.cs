using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal sealed partial class BackgroundOperationExecution
{
    private bool ReserveVideoCrashRetry(CancellationToken token)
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
                detail: $"operation={state.Id}; exit=0x{VideoGenerationWorkerCrashException.AccessViolation:X8}");
            return true;
        }
    }
}
