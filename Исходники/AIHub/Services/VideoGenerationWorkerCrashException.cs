using System.IO;
using AIHub.Services.LyricVideo;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services;

internal class VideoGenerationWorkerCrashException(string message, string statusKey = "VideoGeneration.WorkerCrashWaiting") : IOException(message)
{
    internal const int AccessViolation = unchecked((int)0xC0000005);
    internal string RetryDetails { get; init; } = $"exit=0x{AccessViolation:X8}";
    internal Action? OnRetryReserved { get; init; }
    internal string StatusKey { get; } = statusKey;
    internal static bool IsWaitingStatus(string? status) => status is "VideoGeneration.WorkerCrashWaiting"
        or "VideoPrep.H3RetriesExhausted" or "VideoPrep.VaceRetriesExhausted";

    internal static IOException FromExit(int exitCode, string message)
    {
        VideoFailureReport.Record($"Process exit=0x{exitCode:X8}; {message}");
        return exitCode == AccessViolation ? new VideoGenerationWorkerCrashException(message) : new IOException(message);
    }

    // These operations reopen a saved request and validate already published stages on continuation.
    internal static bool SupportsRetry(string kind) => kind is VideoH3Job.Kind or VideoVaceJob.Kind or ShortsJob.Kind
        or H3MusicRunner.Kind or SongClipAttempt.Kind or InfiniteTalkRunner.Kind or ClipWork.Kind
        or VideoWork.Kind or UpscalePipeline.Kind or UpscaleAssembly.PartialKind or ExternalSongPreparation.Kind;

    // H3 and VACE also have standalone callers outside the durable controller.
    internal static bool UsesDurableRetry => ApplicationBackgroundOperations.Current?.IsInVideoRetryScope == true;
}
