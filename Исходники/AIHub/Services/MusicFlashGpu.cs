using AIHub.Models;

namespace AIHub.Services;

/// <summary>Device admission failures are retryable and must keep the original job.</summary>
internal static class MusicFlashGpu
{
    internal const string NoGpu = "Music.Flash.NoGpu";
    internal const string SongMemory = "Music.Flash.SongMemory";
    internal const string ScoreMemory = "Music.Flash.ScoreMemory";
    internal const string Update = "Music.Flash.UpdateRuntime";

    internal static bool IsStatusKey(string? key) => key is NoGpu or SongMemory or ScoreMemory or Update;

    // Exit codes in tools/lopata-placement.h. Older binaries reject --require-gpu
    // while parsing arguments, before they can select a CPU backend.
    internal static BackgroundOperationWaitingException? Rejection(int code, bool scoreOnly, bool usage) => code switch
    {
        70 => new(NoGpu),
        71 => new(scoreOnly ? ScoreMemory : SongMemory),
        1 when usage => new(Update),
        _ => null
    };
}
