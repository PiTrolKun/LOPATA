using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

public interface IMusicLyricsSynchronization
{
    event Action<string>? Log;
    Task<MusicTimedLyrics?> ReadAsync(MusicGenerationJob job, int index, CancellationToken token);
    Task<MusicTimedLyrics?> ReadAdditionalAsync(MusicGenerationJob job, int index, CancellationToken token) => Task.FromResult<MusicTimedLyrics?>(null);
    Task<MusicTimedLyrics?> SynchronizeAsync(string jobId, int index, CancellationToken token);
    Task<MusicTimedLyrics?> SynchronizeFreshOutputAsync(string jobId, int index, CancellationToken token)
        => SynchronizeAsync(jobId, index, token);
}

/// <summary>One automatic post-generation step; audio completion and timing availability are independent.</summary>
public sealed class MusicLyricsSynchronization : IMusicLyricsSynchronization
{
    public const string BackgroundKind = "music.lyrics-sync";
    private readonly MusicGenerationJobs _jobs;
    private readonly MusicLyricsTimingStore _store;
    private readonly MusicLyricsAlignmentService _alignment;
    private sealed record Unavailable(string LyricsHash, string PayloadHash, string MatcherVersion, string SpeechLanguage, string Reason);
    public event Action<string>? Log;

    public MusicLyricsSynchronization(MusicGenerationJobs jobs, MusicLyricsAlignmentService? alignment = null)
    {
        _jobs = jobs; _store = new(jobs); _alignment = alignment ?? new();
        _alignment.Log += message => { if (message.StartsWith("[Lyrics", StringComparison.Ordinal)) Log?.Invoke(message); };
    }

    public Task<MusicTimedLyrics?> ReadAsync(MusicGenerationJob job, int index, CancellationToken token)
        => _store.ReadAsync(job, index, token);

    public static bool NeedsUpgrade(MusicTimedLyrics timing) =>
        timing.Provider is MusicLyricsAlignmentService.LegacyProvider or MusicLyricsAlignmentService.RetiredCtcProvider ||
        timing.Provider == MusicLyricsAlignmentService.Provider && timing.ProviderVersion != MusicLyricsAlignmentService.ProviderVersion &&
        // Manually accepted words and vocal events can have no machine word intervals.
        timing.Performance?.Entries.Any(line => line.Kind == MusicPerformedLine.VocalEvent ||
            line.Kind == MusicPerformedLine.Addition && line.Words.Length == 0) != true;
    public async Task<MusicTimedLyrics?> ReadAdditionalAsync(MusicGenerationJob job, int index, CancellationToken token)
    {
        var timing = await _store.ReadAdditionalAsync(job, index, token);
        if (timing?.Clock is not { } clock) return null;
        var primary = await _store.ReadAsync(job, index, token);
        if (primary?.Performance is { } performance && primary.AudioPayloadHash.Equals(clock.SourcePayloadHash, StringComparison.OrdinalIgnoreCase))
            return timing with { Performance = performance.Shift(clock.OffsetSeconds, timing.DurationSeconds) };
        return timing;
    }

    public Task<MusicTimedLyrics?> SynchronizeAsync(string jobId, int index, CancellationToken token)
        => SynchronizeAsync(jobId, index, false, token);

    public Task<MusicTimedLyrics?> SynchronizeFreshOutputAsync(string jobId, int index, CancellationToken token)
        => SynchronizeAsync(jobId, index, true, token);

    private async Task<MusicTimedLyrics?> SynchronizeAsync(string jobId, int index, bool embed, CancellationToken token)
    {
        var job = _jobs.Load(jobId);
        if (index < 0 || index >= job.Variants.Length) throw new InvalidDataException("Unknown music variant.");
        var variant = job.Variants[index];
        if (!variant.Completed || job.Wishes?.Instrumental == true || string.IsNullOrWhiteSpace(job.Lyrics)) return null;
        var cached = await _store.ReadAsync(job, index, token);
        if (cached is not null && !NeedsUpgrade(cached)) {
            if (embed) await SaveAsync(cached, jobId, index, additional: false, embed: true, token);
            await SynchronizeAdditionalAsync(_jobs.Load(jobId), index, cached, embed, token);
            if (cached.HasPlaybackTiming && variant.KaraokeReadiness == MusicKaraokeReadiness.Unavailable)
                _jobs.SetKaraokeReadiness(jobId, index, MusicKaraokeReadiness.Ready);
            if (variant.Stems?.Published == true) await MusicStemPublisher.FinalizeAsync(_jobs, jobId, index, token);
            return cached;
        }
        await VerifyTrackAsync(job, index, variant.ResultPath, token);
        var payload = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(variant.ResultPath, token);
        var lyricsHash = MusicTimedLyrics.HashLyrics(job.Lyrics);
        var language = MusicLyricsSpeechLanguage.Resolve(job);
        var unavailablePath = Path.Combine(_jobs.Folder(jobId), "lyrics-unavailable-" + index + ".json");
        if (File.Exists(unavailablePath)) {
            try {
                var previous = JsonSerializer.Deserialize<Unavailable>(await File.ReadAllTextAsync(unavailablePath, token));
                if (previous is not null && previous.LyricsHash == lyricsHash && previous.PayloadHash == payload &&
                    previous.MatcherVersion == MusicLyricsAlignmentService.MatcherVersion && previous.SpeechLanguage == language) return cached;
            }
            catch (Exception error) when (error is IOException or JsonException) { /* A damaged negative cache is not an audio failure. */ }
        }
        await ApplicationBackgroundOperations.RetireModelsAsync();
        var analysisSource = variant.ResultPath;
        string? verifiedVoice = null;
        if (job.SeparateTracks && variant.AudioFile is { } native && File.Exists(native)) {
            await MusicOutputPublisher.MatchHashAsync(native, variant.AudioHash!, token); analysisSource = native;
            if (variant.Stems?.Receipt is { } receipt && receipt.SourceHash == variant.AudioHash)
            {
                try
                {
                    await MusicOutputPublisher.MatchHashAsync(receipt.VoicePcm, receipt.VoiceHash, token);
                    if (Math.Abs(MusicWaveFile.ReadDuration(native).TotalSeconds -
                        MusicWaveFile.ReadDuration(receipt.VoicePcm).TotalSeconds) <= 1d / 48000)
                        verifiedVoice = receipt.VoicePcm;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                { Log?.Invoke("[Lyrics] Isolated vocal receipt could not be verified; use the original mix."); }
            }
        }
        var directory = Path.Combine(_jobs.Folder(jobId), "lyrics-alignment-" + index);
        var result = job.Variation == MusicFlashCatalog.Variation
            ? await _alignment.AlignFlashAsync(analysisSource, job.Lyrics, directory, token, language, verifiedVoice)
            : await _alignment.AlignAsync(analysisSource, job.Lyrics, directory, token, language, verifiedVoice);
        Log?.Invoke("[Lyrics] " + result.Diagnostics);
        token.ThrowIfCancellationRequested();
        // Recognition ran on a copy; confirm that the submitted performance has not changed meanwhile.
        await VerifyTrackAsync(_jobs.Load(jobId), index, variant.ResultPath, token);
        if (result.Performance?.Entries.Length is null or 0 ||
            result.State == "unavailable" && cached?.HasPlaybackTiming == true &&
            cached.Provider != MusicLyricsAlignmentService.Provider) {
            var temporary = unavailablePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new Unavailable(lyricsHash, payload,
                    MusicLyricsAlignmentService.MatcherVersion, language, result.State)), token);
                File.Move(temporary, unavailablePath, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return cached;
        }
        var timing = new MusicTimedLyrics {
            JobId = job.Id, Variant = index, ProjectId = job.ProjectId, ProjectStep = job.ProjectStep,
            SourceLyrics = MusicTimedLyrics.Normalize(job.Lyrics), LyricsHash = lyricsHash, AudioPayloadHash = payload,
            DurationSeconds = result.DurationSeconds, Provider = result.Provider, ProviderVersion = result.ProviderVersion,
            Accuracy = "approximate", Lines = result.Lines, Performance = result.Performance
        };
        if (analysisSource != variant.ResultPath) {
            timing = timing with { AudioPayloadHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(analysisSource, token) };
            timing.Validate();
            await MusicStemPublisher.SaveSourceTimingAsync(_jobs, jobId, index, timing, token);
            var mapped = await MusicLyricsStemClock.MapAsync(job, variant, timing, _jobs.Folder(jobId), token);
            if (mapped is null) { Log?.Invoke("[Lyrics] Original mix timing saved; separated voice clock could not be verified."); return cached; }
            timing = mapped;
        }
        timing.Validate(); await SaveAsync(timing, jobId, index, additional: false, embed, token);
        await SynchronizeAdditionalAsync(_jobs.Load(jobId), index, timing, embed, token);
        _jobs.SetKaraokeReadiness(jobId, index, timing.HasPlaybackTiming ? MusicKaraokeReadiness.Ready : MusicKaraokeReadiness.Unavailable);
        if (variant.Stems?.Published == true) await MusicStemPublisher.FinalizeAsync(_jobs, jobId, index, token);
        return timing;
    }

    private async Task SynchronizeAdditionalAsync(MusicGenerationJob job, int index, MusicTimedLyrics timing, bool embed, CancellationToken token)
    {
        if (job.Variants[index].AdditionalPath is not { } additional) return;
        if (await _store.ReadAdditionalAsync(job, index, token) is { Clock: { } clock } previous &&
            previous.ProviderVersion == timing.ProviderVersion &&
            JsonSerializer.Serialize(previous.Performance) == JsonSerializer.Serialize(timing.Performance?.Shift(clock.OffsetSeconds, previous.DurationSeconds)))
        {
            if (embed) await SaveAsync(previous, job.Id, index, additional: true, embed: true, token);
            return;
        }
        await VerifyTrackAsync(job, index, additional, token);
        await ApplicationBackgroundOperations.RetireModelsAsync();
        var mapped = await new MusicLyricsTimingClock(MusicAudioRuntime.Default).MapAsync(
            job.Variants[index].ResultPath, additional, timing, _jobs.Folder(job.Id), token);
        if (mapped is not null) await SaveAsync(mapped, job.Id, index, additional: true, embed, token);
        else Log?.Invoke("[Lyrics] Additional format has no verified playback clock; keep normal playback.");
    }

    private async Task SaveAsync(MusicTimedLyrics timing, string jobId, int index, bool additional, bool embed, CancellationToken token)
    {
        if (!embed) { await _store.SaveAnalysisAsync(jobId, index, timing, additional, token); return; }
        var variant = _jobs.Load(jobId).Variants[index];
        var path = additional ? variant.AdditionalPath! : variant.ResultPath;
        var embedded = await MusicLyricsTimingMetadata.ReadAsync(path, token);
        if (embedded is not null && JsonSerializer.Serialize(embedded) == JsonSerializer.Serialize(timing.Portable())) return;
        if (additional) await _store.PublishAdditionalAsync(jobId, index, timing, token);
        else await _store.PublishAsync(jobId, index, timing, token);
    }

    public static async Task VerifyTrackAsync(MusicGenerationJob job, int index, string path, CancellationToken token)
    {
        if (index < 0 || index >= job.Variants.Length) throw new InvalidDataException("Unknown music variant.");
        var variant = job.Variants[index];
        var primary = string.Equals(Path.GetFullPath(path), Path.GetFullPath(variant.ResultPath), StringComparison.OrdinalIgnoreCase);
        var additional = variant.AdditionalPath is { } extra && string.Equals(Path.GetFullPath(path), Path.GetFullPath(extra), StringComparison.OrdinalIgnoreCase);
        var expected = primary ? variant.ResultHash ?? (job.Output is null ? variant.AudioHash : null) : additional ? variant.AdditionalHash : null;
        if (!variant.Completed || expected is null) throw new InvalidDataException("Unlinked music playback file.");
        using var file = File.OpenRead(path);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        if (!string.Equals(hash, expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Music playback checksum mismatch.");
    }
}
