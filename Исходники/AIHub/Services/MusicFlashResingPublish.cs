using System.IO;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>Bind the chosen Flash take to its own editable source files before publishing audio.</summary>
internal static class MusicFlashResingPublish
{
    internal static async Task ValidateAsync(MusicGenerationJobs jobs, MusicResingDraft draft,
        MusicGenerationVariant previous, MusicResingCandidate candidate, string preview, bool tail, CancellationToken token)
    {
        if (previous.DurationSeconds is not { } duration || previous.FlashAssets is not { } original ||
            candidate.FlashAssets is not { } assets || draft.Guidance is not null || draft.Prompt.Lyrics != draft.Lyrics ||
            (tail ? candidate.Stems is not null : !MatchingSeparation(draft, candidate)))
            throw new InvalidDataException("Music.Resing.DraftIncomplete");

        MusicFlashResingRange.Validate(draft.Span, duration);
        var seconds = MusicWaveFile.ReadDuration(preview).TotalSeconds;
        if (seconds <= draft.Span.Start || !tail && Math.Abs(seconds - duration) > .05)
            throw new InvalidDataException("Music.Resing.ClockMismatch");

        var source = draft.Source;
        await MusicOutputPublisher.VerifyCompletedAsync(jobs, source.JobId, source.Variant, token);
        await MusicFlashTakes.ResolveAsync(jobs, new(source.JobId, source.Variant, original, null, null), token);
        assets.Validate();
        var folder = new MusicResingStore(jobs).Folder(source, draft.Id);
        var prefix = Path.Combine(folder, assets.Id);
        SafeUpdatePath.RejectLinks(prefix + ".replay.json");
        SafeUpdatePath.RejectLinks(prefix + ".vae");
        await MusicOutputPublisher.MatchHashAsync(prefix + ".replay.json", assets.ReplayHash, token);
        await MusicOutputPublisher.MatchHashAsync(prefix + ".vae", assets.LatentHash, token);
    }

    internal static bool MatchingSeparation(MusicResingDraft draft, MusicResingCandidate candidate)
    {
        if (candidate.Stems is not { } stems || !double.IsFinite(stems.Gain) || stems.Gain is <= 0 or > 1)
            return false;
        var source = draft.SourceFor(stems);
        // Existing ONNX previews can be published after their private intermediate data was removed.
        if (MusicSeparationRuntime.Classic(stems) && source is null && !draft.PreferVulkan) return true;
        if (source is null || !double.IsFinite(source.Gain) || source.Gain is <= 0 or > 1 ||
            source.SourceHash != draft.SourceSha256 || stems.SourceHash != candidate.RenderHash) return false;
        if (MusicSeparationRuntime.Classic(stems)) return MusicSeparationRuntime.Classic(source);
        return draft.PreferVulkan && MusicSeparationRuntime.Matches(stems) && MusicSeparationRuntime.Matches(source);
    }

    internal static async Task<MusicGenerationVariant> AttachAsync(MusicGenerationJobs jobs, string draftFolder,
        MusicGenerationJob job, MusicGenerationVariant variant, MusicResingCandidate candidate, CancellationToken token)
    {
        var assets = candidate.FlashAssets!;
        if (variant.LanguageSeed != candidate.Seed || variant.AudioHash is not null && variant.FlashAssets != assets)
            throw new InvalidDataException("Music.Resing.DraftIncomplete");

        // A retry can find one or both verified copies already in the result folder.
        // Never move the only copy out of a recoverable draft.
        var source = Path.Combine(draftFolder, assets.Id);
        var destination = Path.Combine(jobs.Folder(job.Id), assets.Id);
        await MusicResingPublish.CopyVerifiedAsync(source + ".replay.json", destination + ".replay.json", assets.ReplayHash, token);
        await MusicResingPublish.CopyVerifiedAsync(source + ".vae", destination + ".vae", assets.LatentHash, token);
        if (variant.AudioHash is not null) return variant;

        var saved = await MusicScore.MusicScorePipeline.SaveEffectiveAsync(jobs, job, variant, candidate.RenderReceipt, token);
        return saved with { FlashAssets = assets };
    }
}
