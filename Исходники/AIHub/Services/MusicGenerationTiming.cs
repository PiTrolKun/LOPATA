using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal static class MusicGenerationTiming
{
    internal const string LegacyWaitingDetail = "GenerationHistory.AudioTagsWaiting";

    internal static Task StampAsync(MusicGenerationJobs jobs, MusicGenerationJob job, CancellationToken token)
    {
        if (job.SeparateTracks || GenerationHistory.MeasurePublication(MusicGenerationRunner.BackgroundKind) is not { } seconds)
            return Task.CompletedTask;
        return StampAsync(jobs, job, seconds, token);
    }

    private static async Task StampAsync(MusicGenerationJobs jobs, MusicGenerationJob job, double seconds, CancellationToken token)
    {
        const string key = "LOPATA_GENERATION_SECONDS";
        var value = seconds.ToString("R", CultureInfo.InvariantCulture);
        var writer = new MusicLyricsTimingStore(jobs);
        for (var index = 0; index < job.Variants.Length; index++)
        {
            var variant = job.Variants[index];
            if (!variant.Completed) continue;
            await Stamp(index, false, variant.ResultPath);
            if (variant.AdditionalPath is { } additional) await Stamp(index, true, additional);
        }

        async Task Stamp(int index, bool additional, string path)
        {
            var before = await MusicLyricsTimingMetadata.ReadFile(path, token);
            if (MusicLyricsTimingMetadata.Tags(before).GetValueOrDefault(key) != value)
            {
                await writer.PublishMetadataCopyAsync(job.Id, index, additional, async (source, target, cancellation) =>
                {
                    var input = await MusicLyricsTimingMetadata.ReadFile(source, cancellation);
                    await MusicLyricsTimingMetadata.WriteTagsCopyAsync(input, target, new() { [key] = value }, cancellation);
                }, token);
                var delivered = await MusicLyricsTimingMetadata.ReadFile(path, token);
                if (MusicLyricsTimingMetadata.Tags(delivered).GetValueOrDefault(key) == value) return;
                if (!writer.HasPendingMetadataCopy(job.Id, index, additional))
                    throw new InvalidDataException("Generation timing tag was not saved.");
                OwnedProcessRegistry.Log("music_generation_tag_pending", MusicGenerationRunner.BackgroundKind,
                    detail: $"job={job.Id}; variant={index}; additional={additional}");
            }
        }
    }

    internal static async Task RecoverWaitingAsync(BackgroundOperationController controller, MusicGenerationJobs jobs,
        MusicProjects projects, CancellationToken token)
    {
        foreach (var state in controller.PendingOperations)
        {
            if (state is not { Kind: MusicGenerationRunner.BackgroundKind, Phase: BackgroundOperationPhase.Waiting,
                Detail: LegacyWaitingDetail, RequiresDecision: true, UserPaused: false, Project: { } id,
                GenerationHistory: not null, Checkpoint: { } checkpoint }) continue;
            try
            {
                if (!Guid.TryParseExact(id, "N", out _) || state.Input.GetProperty("JobId").GetString() != id ||
                    checkpoint.GetProperty("JobId").GetString() != id) continue;

                var job = await Task.Run(() => jobs.Load(id), token);
                var count = job.Variants.Length;
                if (job.SeparateTracks || count == 0 || !job.Variants.All(MusicGenerationJobs.ResultVisible) ||
                    checkpoint.GetProperty("Completed").GetInt32() != count ||
                    checkpoint.GetProperty("KaraokeSettled").GetInt32() != count) continue;
                for (var index = 0; index < count; index++)
                    job = await MusicOutputPublisher.VerifyCompletedAsync(jobs, id, index, token);
                await StampAsync(jobs, job, state.ElapsedSeconds, token);
                var outputs = job.Variants.SelectMany(variant => new[] { variant.ResultPath, variant.AdditionalPath });
                if (!controller.CompleteWaitingMusicTiming(state.Id, GenerationHistory.MediaPaths(outputs))) continue;
                if (job.ProjectId is { } projectId)
                    projects.SetOutcome(projectId, id, MusicProjectOutcome.Completed);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                OwnedProcessRegistry.Log("music_generation_timing_recovery_failed", MusicGenerationRunner.BackgroundKind,
                    detail: $"operation={state.Id}; {error.GetType().Name}");
            }
        }
    }
}
