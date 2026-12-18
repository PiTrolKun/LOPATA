using System.IO;
using System.Text.Json.Serialization;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

public sealed record MusicResingProvenance(string SourceJobId, int SourceVariant, double Start, double End,
    string? SeparatorRevision, string? SeparatorProvider, double? LyricsGuidance)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TitleSuffix { get; init; }

    // Keep the chosen mode in history, independent of future changes to the Flash selection limit.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RecreateTail { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SourceCutSeconds { get; init; }

    // Older resinging jobs persisted the localized result label in the song title.
    internal static string WithoutLegacyTitleSuffix(string title)
    {
        const string russian = " (перепевка)";
        const string english = " (re-sung)";
        if (title.EndsWith(russian, StringComparison.Ordinal)) return title[..^russian.Length].TrimEnd();
        if (title.EndsWith(english, StringComparison.Ordinal)) return title[..^english.Length].TrimEnd();
        return title;
    }
}

internal sealed class MusicResingPublish(MusicGenerationJobs jobs, IMusicAudioEncoder? encoder = null)
{
    internal async Task<MusicGenerationJob> FinishAsync(MusicResingDraft selected, int index, string titleSuffix,
        Func<MusicGenerationJob, Task<MusicGenerationJob>>? associate,
        Func<MusicGenerationJob, int, CancellationToken, Task>? synchronize, CancellationToken token)
    {
        var store = new MusicResingStore(jobs);
        var draft = store.Load(selected.Source, selected.Id);
        if (index < 0 || index >= draft.Candidates.Length || draft.Candidates[index] is not { AudioHash: { } sha, RenderReceipt: { } receipt } candidate)
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        if (draft.ChosenCandidate is { } chosen && chosen != index)
            throw new InvalidDataException("Music.Resing.AlreadyChosen");

        var preview = store.CandidateAudio(draft, index);
        SafeUpdatePath.RejectLinks(preview);
        await MusicOutputPublisher.MatchHashAsync(preview, sha, token);
        var (source, previous) = new MusicResingWork(jobs).ReadSource(draft.Source);
        var flash = MusicFlashCatalog.IsFlash(source.Variation);
        var tail = flash && MusicFlashResingRange.IsTail(draft.Span);
        if (flash)
            await MusicFlashResingPublish.ValidateAsync(jobs, draft, previous, candidate, preview, tail, token);
        var jobId = draft.ResultJobId ?? Guid.NewGuid().ToString("N");
        if (draft.ResultJobId is null)
        {
            draft = draft with { ResultJobId = jobId, ChosenCandidate = index };
            store.Save(draft);
        }

        var edit = new MusicResingProvenance(source.Id, draft.Source.Variant, draft.Span.Start, draft.Span.End,
            tail ? null : candidate.Stems?.ModelRevision ?? MusicStemsCatalog.ModelRevision, candidate.Stems?.Provider, draft.Guidance)
        {
            TitleSuffix = titleSuffix.Trim(),
            RecreateTail = flash ? tail : null,
            SourceCutSeconds = flash ? MusicFlashTakes.Cut(draft.Span.Start) : null
        };
        var job = File.Exists(Path.Combine(jobs.Folder(jobId), "job.json")) ? jobs.Load(jobId)
            : CreateResult(source, previous, draft, candidate, jobId, edit);
        if (job.Resing != (edit with { TitleSuffix = job.Resing?.TitleSuffix }) || job.Variants.Length != 1 ||
            job.Variation != source.Variation || job.Variants[0].AudioHash is { } recorded && recorded != sha)
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        var variant = job.Variants[0];
        if (flash)
            variant = await MusicFlashResingPublish.AttachAsync(jobs, store.Folder(draft.Source, draft.Id),
                job, variant, candidate, token);
        if (!variant.Completed)
        {
            var master = Path.Combine(jobs.Folder(job.Id), "resing-master.wav");
            await CopyVerifiedAsync(preview, master, sha, token);
            variant = variant with
            {
                AudioFile = master,
                AudioHash = sha,
                ExecutionReceipt = receipt,
                Hardware = candidate.Hardware,
                UsedRuntimePack = candidate.RuntimePack,
                DurationSeconds = MusicWaveFile.ReadDuration(master).TotalSeconds,
                KaraokeReadiness = MusicKaraokeReadiness.Pending
            };
            Save(variant);
            variant = await new MusicOutputPublisher(encoder ?? MusicAudioEncoder.Default)
                .PublishAsync(job, variant, 0, Save, token);
            Save(variant with { Completed = true });
        }
        job = await MusicOutputPublisher.VerifyCompletedAsync(jobs, job.Id, 0, token);
        if (associate is not null && job.ProjectId is null) job = await associate(job);
        if (job.Variants[0].KaraokeReadiness == MusicKaraokeReadiness.Pending)
        {
            if (synchronize is not null)
            {
                try { await synchronize(job, 0, token); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    OwnedProcessRegistry.Log("music_resing_karaoke_failed", MusicResingWork.Kind, detail: ex.GetType().Name);
                }
            }
            job = jobs.Load(job.Id);
            try { await MusicResingTiming.PreserveOutsideAsync(jobs, source, draft.Source.Variant, job, draft.Span, token); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            { OwnedProcessRegistry.Log("music_resing_timing_transfer_failed", MusicResingWork.Kind, detail: ex.GetType().Name); }
            job = jobs.Load(job.Id);
            if (job.Variants[0].KaraokeReadiness == MusicKaraokeReadiness.Pending)
                job = jobs.SetKaraokeReadiness(job.Id, 0, MusicKaraokeReadiness.Unavailable);
        }
        return job;

        void Save(MusicGenerationVariant updated)
        {
            job = job with { Variants = [updated] };
            jobs.Save(job);
        }
    }

    private MusicGenerationJob CreateResult(MusicGenerationJob source, MusicGenerationVariant previous,
        MusicResingDraft draft, MusicResingCandidate candidate, string jobId, MusicResingProvenance edit)
    {
        var snapshot = source.Expert.Snapshot();
        // Flash creates the new ending without the original ABC score.
        if (edit.RecreateTail == true) snapshot.Values["abc"] = 0;
        if (draft.Guidance is { } guidance && snapshot.Ftw is { } ftw)
            snapshot = snapshot with { Ftw = ftw with { SeparateLyricsGuidance = true, LyricsGuidance = guidance } };
        return jobs.Create(source.ModelsRoot, source.OutputFolder, source.EditorTitle, 1, source.DurationSeconds,
            source.Style, draft.Lyrics, repeat: previous with { LanguageSeed = candidate.Seed },
            expert: snapshot, wishes: source.Wishes, outputSettings: source.Output ?? new() { Format = MusicAudioFormat.Wav },
            artist: source.Artist, comment: source.Comment, cover: source.Cover, loras: source.Loras, repeatSource: source,
            requestedJobId: jobId, resing: edit, ftwPrompt: draft.Prompt);
    }

    internal static async Task CopyVerifiedAsync(string preview, string master, string sha, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(preview);
        SafeUpdatePath.RejectLinks(master);
        if (File.Exists(master))
        {
            await MusicOutputPublisher.MatchHashAsync(master, sha, token);
            return;
        }

        var temporary = master + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var source = File.OpenRead(preview))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await source.CopyToAsync(output, token);
                output.Flush(flushToDisk: true);
            }
            await MusicOutputPublisher.MatchHashAsync(temporary, sha, token);
            File.Move(temporary, master);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
