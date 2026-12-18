using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services;

// Only opaque job-local names are stored. Resolve and verify them again after resume.
public sealed record MusicFlashAssets(string Id, string ReplayHash, string LatentHash, string GgmlRevision, string Adapter)
{
    internal void Validate()
    {
        static bool Hash(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
        if (!Guid.TryParseExact(Id, "N", out _) || !Hash(ReplayHash) || !Hash(LatentHash) ||
            GgmlRevision is not { Length: 40 } || !GgmlRevision.All(Uri.IsHexDigit) ||
            Adapter is not { Length: > 0 and <= 64 } || Adapter.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '.')))
            throw new InvalidDataException("Invalid Flash track data.");
    }
}

public sealed record MusicFlashSource(string JobId, int Variant, MusicFlashAssets Assets,
    double? RequestedSeconds, double? CutSeconds);

internal sealed record MusicFlashInput(string ReplayPath, string LatentPath, double? CutSeconds);

internal static class MusicFlashTakes
{
    // The native cut must fall on an even 25 Hz frame. Allow one ULP for an exact decimal boundary.
    internal static double Cut(double seconds) => Math.Floor(Math.BitIncrement(seconds * 12.5)) / 12.5;

    internal static void ValidateSource(MusicGenerationJob job)
    {
        var source = job.FlashSource!;
        if (!MusicFlashCatalog.IsFlash(job.Variation) || job.Variants.Length != 1 ||
            !Guid.TryParseExact(source.JobId, "N", out _) || source.JobId == job.Id || source.Variant is < 0 or > 7 ||
            source.Assets is null || source.RequestedSeconds.HasValue != source.CutSeconds.HasValue ||
            source.RequestedSeconds is { } time && (!double.IsFinite(time) || time <= 0 ||
                time > MusicDurationPolicy.MaximumManualSeconds(job.Variation) || Cut(time) <= 0 || source.CutSeconds != Cut(time)))
            throw new InvalidDataException("Invalid Flash source or cut position.");
        source.Assets.Validate();
    }

    internal static bool CanRenderSound(MusicGenerationJobs jobs, MusicGenerationJob job, int variantIndex)
    {
        if (!MusicFlashCatalog.IsFlash(job.Variation) || job.Output is null || job.AudioTask is { Enabled: true, UsesGenerator: false } ||
            (uint)variantIndex >= (uint)job.Variants.Length ||
            job.Variants[variantIndex] is not { Completed: true, FlashAssets: { } assets, DurationSeconds: > 0 } ||
            assets.GgmlRevision != MusicFlashRuntime.Ggml || assets.Adapter != MusicFlashRuntime.Adapter)
            return false;
        // Keep playback refresh cheap. On click and on resume ResolveAsync verifies both hashes.
        var prefix = Path.Combine(jobs.Folder(job.Id), assets.Id);
        return File.Exists(prefix + ".replay.json") && File.Exists(prefix + ".vae");
    }

    // A null cut re-renders the original composition with a new sound seed.
    // The caller records the returned job in the project and starts the normal music operation.
    internal static async Task<MusicGenerationJob> CreateAsync(MusicGenerationJobs jobs, string jobId, int variantIndex,
        double? cutSeconds, CancellationToken token, string? outputFolder = null, bool? separateTracks = null)
    {
        var original = await MusicOutputPublisher.VerifyCompletedAsync(jobs, jobId, variantIndex, token);
        var take = original.Variants[variantIndex];
        if (!MusicFlashCatalog.IsFlash(original.Variation) || take.FlashAssets is not { } assets ||
            take.DurationSeconds is not { } duration || original.Output is null)
            throw new InvalidDataException("Missing Flash source data.");
        if (cutSeconds is null && !CanRenderSound(jobs, original, variantIndex))
            throw new InvalidDataException("Music.Flash.SoundMissing");
        if (cutSeconds is { } seconds && (!double.IsFinite(seconds) || Cut(seconds) <= 0 || seconds >= duration))
            throw new ArgumentOutOfRangeException(nameof(cutSeconds), "Choose a cut within the original song.");
        var source = new MusicFlashSource(jobId, variantIndex, assets, cutSeconds, cutSeconds is { } t ? Cut(t) : null);
        var input = await ResolveAsync(jobs, source, token);
        if (cutSeconds is null)
        {
            var saved = await MusicFlashRequest.ReadReplayAsync(input.ReplayPath, token);
            if (saved["seed"]?.GetValue<int>() != take.SoundSeed ||
                saved["lm_seed"]?.GetValue<int>() != take.LanguageSeed ||
                original.Expert.Cot != "off" && original.AudioTask is not { Enabled: true, Mode: MusicAudioTaskMode.StyleAndVoice }
                    && string.IsNullOrWhiteSpace(saved["score"]?.GetValue<string>()))
                throw new InvalidDataException("Music.Flash.SoundMissing");
        }
        var settings = original.Expert.Snapshot();
        if (original.AudioTask is { Enabled: true, Mode: MusicAudioTaskMode.StyleAndVoice }) settings.Values["abc"] = 0;
        settings.Values["lm_seed"] = cutSeconds is null ? take.LanguageSeed : -1;
        settings.Values["seed"] = -1;
        token.ThrowIfCancellationRequested();
        var next = jobs.Create(original.ModelsRoot, outputFolder ?? original.OutputFolder, original.Title, 1, original.DurationSeconds,
            original.Style, original.Lyrics, expert: settings, wishes: original.Wishes, outputSettings: original.Output,
            artist: original.Artist, comment: original.Comment, cover: original.Cover, repeatSource: original,
            separateTracks: separateTracks ?? (cutSeconds is null && original.SeparateTracks));
        next = next with { FlashSource = source };
        if (cutSeconds is null)
        {
            var variant = next.Variants.Single();
            while (variant.SoundSeed == take.SoundSeed)
                variant = variant with { SoundSeed = RandomNumberGenerator.GetInt32(1, int.MaxValue) };
            // The score itself is restored from the verified replay and saved by SaveEffectiveAsync.
            next = next with { Scores = original.Scores?.Snapshot(),
                Variants = [variant with { ScoreVersionId = take.ScoreVersionId, PlanHardware = take.PlanHardware }] };
        }
        jobs.Save(next);
        return next;
    }

    internal static async Task<MusicFlashInput> ResolveAsync(MusicGenerationJobs jobs, MusicFlashSource source,
        CancellationToken token)
    {
        var original = jobs.Load(source.JobId);
        if (!MusicFlashCatalog.IsFlash(original.Variation) || (uint)source.Variant >= (uint)original.Variants.Length ||
            original.Variants[source.Variant] is not { Completed: true, DurationSeconds: { } duration } track ||
            track.FlashAssets != source.Assets || source.RequestedSeconds >= duration ||
            source.Assets.GgmlRevision != MusicFlashRuntime.Ggml || source.Assets.Adapter != MusicFlashRuntime.Adapter)
            throw new InvalidDataException("Flash source no longer matches the original track.");
        source.Assets.Validate();
        Lopata.Updates.SafeUpdatePath.RejectLinks(jobs.Folder(source.JobId));
        var path = Path.Combine(jobs.Folder(source.JobId), source.Assets.Id);
        var replay = path + ".replay.json";
        var latent = path + ".vae";
        if (await HashAsync(replay, token) != source.Assets.ReplayHash || await HashAsync(latent, token) != source.Assets.LatentHash)
            throw new InvalidDataException("Flash source files changed.");
        return new(replay, latent, source.CutSeconds);
    }

    internal static Task<MusicFlashAssets> CaptureAsync(MusicGenerationJobs jobs, string jobId, string audio,
        CancellationToken token) => CaptureAsync(jobs.Folder(jobId), audio, token);

    internal static async Task<MusicFlashAssets> CaptureAsync(string root, string audio, CancellationToken token)
    {
        var id = Guid.NewGuid().ToString("N");
        var prefix = Path.Combine(root, id);
        var replay = Path.ChangeExtension(audio, ".replay.json");
        var latent = Path.ChangeExtension(audio, ".vae");
        var assets = new MusicFlashAssets(id, await HashAsync(replay, token), await HashAsync(latent, token),
            MusicFlashRuntime.Ggml, MusicFlashRuntime.Adapter);
        File.Move(replay, prefix + ".replay.json");
        File.Move(latent, prefix + ".vae");
        return assets;
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length == 0 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Missing or invalid Flash source file.");
        await using var stream = file.OpenRead();
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }
}
