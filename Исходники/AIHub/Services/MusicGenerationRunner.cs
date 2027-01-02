using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services.Reports;

namespace AIHub.Services;

public sealed class MusicGenerationRunner(MusicGenerationJobs jobs, IMusicYueWorker worker, IMusicAudioEncoder? encoder = null,
    Func<MusicGenerationJob, int, CancellationToken, Task>? synchronizeLyrics = null,
    IMusicStemsWorker? stemsWorker = null, Action<string>? log = null, IMusicCoverScoreWorker? coverScoreWorker = null, IMusicLayerFitter? layerFitter = null)
{
    public const string BackgroundKind = "music.generate";
    public event Action<MusicGenerationStage>? Stage;
    public event Action<MusicTrack>? TrackReady;
    internal event Action<int>? Synthesizing;
    internal int? FailedPublicationIndex { get; private set; }
    public async Task RunAsync(string id, CancellationToken token)
    {
        FailedPublicationIndex = null;
        var job = jobs.Load(id);
        string Artifact(string key) => MusicModelVariants.Artifact(job.ModelsRoot, job.Variation, key);
        for (var i = 0; i < job.Variants.Length; i++)
        {
            token.ThrowIfCancellationRequested(); var variant = job.Variants[i];
            if (!variant.Completed)
            {
                if (variant.KaraokeReadiness != MusicKaraokeReadiness.Pending) {
                    variant = variant with { KaraokeReadiness = MusicKaraokeReadiness.Pending }; Save(variant);
                }
                var elapsed = Stopwatch.StartNew();
                var previousSeconds = variant.GenerationSeconds ?? 0;
                try {
                var request = BuildRequest(job, variant);
                var transform = new MusicAudioTaskPipeline(coverScoreWorker, stemsWorker, log, layerFitter);
                if (job.Melody is { Enabled: true }) {
                    request = await MusicMidi.MusicMelodyPipeline.PrepareAsync(jobs, job, variant, request, Save, token);
                    variant = jobs.Load(id).Variants[i];
                }
                if (job.AudioTask is { Enabled: true }) {
                    request = await transform.PrepareAsync(job, variant, request, Save, token);
                    variant = jobs.Load(id).Variants[i];
                }
                var restoration = job.AudioTask is { Enabled: true, Mode: MusicAudioTaskMode.Restore };
                var ftw = worker as MusicFtwWorker;
                // Flash writes its optional score together with the song unless an existing score is selected.
                var flash = MusicFlashCatalog.IsFlash(job.Variation);
                var hybrid = job.Expert.Hybrid is not null;
                if (hybrid != (worker is MusicHybridWorker)) throw new InvalidDataException("Music.Hybrid.InvalidSettings");
                if (!restoration && !flash && ftw is null && job.Expert.Cot != "off" && variant.PlanHash is null)
                {
                    var plan = jobs.StagePath(id, ".abc"); Stage?.Invoke(MusicGenerationStage.Loading);
                    await worker.PlanAsync(Artifact(job.Variation), request, jobs.StagePath(id, ".json"), plan, token);
                    variant = variant with { PlanFile = plan, PlanHash = await HashAsync(plan, token),
                        GenerationSeconds = previousSeconds + elapsed.Elapsed.TotalSeconds, PlanHardware = worker.LastHardware }; Save(variant);
                }
                if (!restoration && variant.PlanHash is not null) await MatchHashAsync(variant.PlanFile!, variant.PlanHash, token);
                if (variant.AudioHash is null)
                {
                    if (restoration) variant = await transform.FinishAsync(job, variant, Save, token);
                    else if (job.AudioTask is { Enabled: true } && variant.AudioTask?.RenderHash is not null)
                        variant = await transform.FinishAsync(job, variant, Save, token);
                    else {
                    var audio = jobs.StagePath(id, ".wav"); Stage?.Invoke(MusicGenerationStage.Loading);
                    if (variant.PlanFile is { } savedScore) request = request with { Abc = await File.ReadAllTextAsync(savedScore, token) };
                    if (job.FlashSource is { } source)
                        request = request with { FlashInput = await MusicFlashTakes.ResolveAsync(jobs, source, token) };
                    await MusicScore.MusicScorePipeline.CheckSchedulingAsync(request,token);
                    var model = Artifact(job.Variation);
                    var decoder = job.Expert.Ftw is { } nativeSettings ? MusicFtwDecoders.PathFor(job.ModelsRoot, nativeSettings.Decoder)
                        : Artifact(MusicModelVariants.Decoder(job.Variation));
                    var requestPath = hybrid ? jobs.HybridRequestPath(id, i) : jobs.StagePath(id, ".json");
                    if (flash || hybrid) Synthesizing?.Invoke(i);
                    if (ftw is null) await worker.SynthesizeAsync(model, decoder, request, requestPath, audio, token);
                    else
                    {
                        var score = job.Expert.Cot == "off" ? null : jobs.StagePath(id, ".abc");
                        await ftw.SynthesizeWithScoreAsync(model, decoder, request, requestPath, audio, score, token);
                        if (score is not null) variant = variant with { PlanFile = score, PlanHash = await HashAsync(score, token), PlanHardware = worker.LastHardware };
                    }
                    var receipt = worker.LastRequestReceipt;
                    MusicAceIdeas.MusicAceIdeaPipeline.Confirm(variant.AceIdea, receipt, variant.SoundSeed);
                    variant = await MusicScore.MusicScorePipeline.SaveEffectiveAsync(jobs, job, variant, receipt, token);
                    var duration = MusicWaveFile.ReadDuration(audio).TotalSeconds;
                    var durationResult = MusicDurationResult.FromReceipt(receipt);
                    variant = variant with { Hardware = worker.LastHardware, UsedRuntimePack = worker.LastRuntimePack,
                        ExecutionReceipt = receipt, EffectiveDurationLimitSeconds = durationResult.EffectiveLimitSeconds,
                        DurationStopReason = durationResult.StopReason };
                    var audioHash = await HashAsync(audio, token);
                    if (flash)
                        variant = variant with { FlashAssets = await MusicFlashTakes.CaptureAsync(jobs, id, audio, token) };
                    if (job.AudioTask is { Enabled: true }) {
                        variant = variant with { AudioTask = new() { RenderPath = audio, RenderHash = audioHash } };
                        // Flash retains the rendered WAV itself. Commit the WAV hash and replay assets together.
                        if (!flash) Save(variant);
                        variant = await transform.FinishAsync(job, variant, Save, token);
                    } else {
                        variant = variant with { AudioFile = audio, AudioHash = audioHash,
                            DurationSeconds = duration, GenerationSeconds = previousSeconds + elapsed.Elapsed.TotalSeconds };
                        Save(variant);
                    }
                    }
                }
                }
                finally {
                    variant = jobs.Load(id).Variants[i] with { GenerationSeconds = previousSeconds + elapsed.Elapsed.TotalSeconds }; Save(variant);
                }
                // AudioHash is durable before publishing. Recovery can recognise the completed move.
                using var publication = MusicPublicationTrace.Begin(job, variant, i);
                try
                {
                    Stage?.Invoke(MusicGenerationStage.Encoding);
                    if (job.SeparateTracks)
                        variant = await new MusicStemPublisher(stemsWorker ?? new MusicStemsWorker(), encoder ?? MusicAudioEncoder.Default, log)
                            .PublishAudioAsync(job, variant, i, Save, token);
                    else if (job.Output is not null)
                        variant = await new MusicOutputPublisher(encoder ?? MusicAudioEncoder.Default).PublishAsync(job, variant, i, Save, token);
                    else if (File.Exists(variant.ResultPath)) await MatchHashAsync(variant.ResultPath, variant.AudioHash!, token);
                    else
                    {
                        MusicPublicationTrace.Step("copy_legacy");
                        await MatchHashAsync(variant.AudioFile!, variant.AudioHash!, token);
                        var temporary = variant.ResultPath + "." + Guid.NewGuid().ToString("N") + ".partial";
                        try
                        {
                            using (var source = File.OpenRead(variant.AudioFile!))
                            using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            { await source.CopyToAsync(target, token); target.Flush(flushToDisk: true); }
                            await MatchHashAsync(temporary, variant.AudioHash!, token); _ = MusicWaveFile.ReadDuration(temporary);
                            MusicPublicationTrace.Step("move_legacy");
                            File.Move(temporary, variant.ResultPath, false);
                        }
                        finally { if (File.Exists(temporary)) File.Delete(temporary); }
                    }
                    // A primary file can disappear or be replaced while the second format is being
                    // written. Check the entire durable set before marking it complete or removing PCM.
                    MusicPublicationTrace.Step("verify_files");
                    job = await MusicOutputPublisher.VerifyBeforeCommitAsync(jobs, id, i, token);
                    token.ThrowIfCancellationRequested();
                    MusicPublicationTrace.Step("commit");
                    variant = job.Variants[i] with { Completed = true }; Save(variant);
                    if (!job.SeparateTracks && !MusicFtwCatalog.IsFtw(job.Variation)
                        && job.Output is not null && variant.AudioFile is { } nativeAudio && File.Exists(nativeAudio))
                    {
                        MusicPublicationTrace.Step("cleanup");
                        try { File.Delete(nativeAudio); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        { OwnedProcessRegistry.Log("music_pcm_cleanup_deferred", "Music.Audio", detail: error.GetType().Name); }
                    }
                    MusicPublicationTrace.Step("committed");
                }
                catch (Exception error)
                {
                    if (error is not OperationCanceledException) FailedPublicationIndex = i;
                    MusicPublicationTrace.Failed(error);
                    throw;
                }
            }
            else job = await MusicOutputPublisher.VerifyCompletedAsync(jobs, id, i, token);
            variant = job.Variants[i];
            void Save(MusicGenerationVariant updated)
            {
                MusicGenerationVariant[] variants;
                lock (MusicLyricsTimingStore.Gate(jobs.Folder(id))) {
                    var latest = jobs.Load(id); variants = latest.Variants.ToArray(); variants[i] = updated;
                    job = latest with { Variants = variants }; jobs.Save(job);
                }
                if (ApplicationBackgroundOperations.Current is { IsInOperationScope: true } controller)
                    controller.SaveCheckpoint(new { JobId = id, Completed = variants.Count(v => v.Completed) });
            }
        }
        // The player can hold the published file open, so finish the shared timing tag before exposing its tracks.
        var stampBeforeDelivery = !job.SeparateTracks && GenerationHistory.CurrentMeasure?.Kind == BackgroundKind;
        for (var i = 0; i < job.Variants.Length; i++) {
            token.ThrowIfCancellationRequested(); job = jobs.Load(id);
            if (job.Variants[i].KaraokeReadiness is null or MusicKaraokeReadiness.Pending) {
                Stage?.Invoke(MusicGenerationStage.Synchronizing);
                try {
                    if (job.Wishes?.Instrumental == true || string.IsNullOrWhiteSpace(job.Lyrics))
                        job = jobs.SetKaraokeReadiness(id, i, MusicKaraokeReadiness.Ready);
                    else if (synchronizeLyrics is not null) await synchronizeLyrics(job, i, token);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) {
                    OwnedProcessRegistry.Log("music_karaoke_preparation_failed", "Music.LyricsAlignment", detail: error.GetType().Name);
                    job = jobs.SetKaraokeReadiness(id, i, MusicKaraokeReadiness.Unavailable);
                }
                job = jobs.Load(id);
                if (job.Variants[i].KaraokeReadiness == MusicKaraokeReadiness.Pending)
                    job = jobs.SetKaraokeReadiness(id, i, MusicKaraokeReadiness.Unavailable);
            }
            token.ThrowIfCancellationRequested();
            if (job.SeparateTracks) {
                try { await MusicStemPublisher.FinalizeAsync(jobs, id, i, token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { throw new MusicStemsException(error); }
            }
            job = await MusicOutputPublisher.VerifyCompletedAsync(jobs, id, i, token);
            if (!stampBeforeDelivery && MusicGenerationJobs.ResultVisible(job.Variants[i]))
                TrackReady?.Invoke(MusicGenerationJobs.Track(job, job.Variants[i], i));
            if (job.SeparateTracks && job.Variants[i].Stems?.Published == true) MusicStemCleanup.Run(jobs, job, i, log);
            if (ApplicationBackgroundOperations.Current is { IsInOperationScope: true } controller)
                controller.SaveCheckpoint(new { JobId = id, Completed = job.Variants.Count(v => v.Completed),
                    KaraokeSettled = job.Variants.Count(MusicGenerationJobs.ResultVisible) });
        }
        if (stampBeforeDelivery)
        {
            await MusicGenerationTiming.StampAsync(jobs, jobs.Load(id), token);
            foreach (var track in jobs.Tracks(id)) TrackReady?.Invoke(track);
        }
    }
    // Keep a GPU-to-CPU fallback and a transient retry within the same two-call limit.
    private static readonly AsyncLocal<bool> LyricsRetry = new();
    internal static bool IsLyricsRetry => LyricsRetry.Value;

    // The local worker can fail after producing its evidence. Only a verified playback
    // cache counts as ready; a stray alignment.json is not tied to the published song.
    internal static async Task<bool> PrepareKaraokeAsync(MusicGenerationJobs jobs, IMusicLyricsSynchronization sync,
        MusicGenerationJob job, int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (job.Wishes?.Instrumental == true || string.IsNullOrWhiteSpace(job.Lyrics)) {
            jobs.SetKaraokeReadiness(job.Id, index, MusicKaraokeReadiness.Ready);
            return true;
        }
        using var scope = ReportEvents.EnterLyricsSync(index);
        bool? ready = null;
        try {
            MusicTimedLyrics? timing;
            try { timing = await sync.SynchronizeFreshOutputAsync(job.Id, index, token); }
            catch (MusicLyricsWorkerException error) when (error.CanRetry && !IsLyricsRetry) {
                token.ThrowIfCancellationRequested();
                ReportEvents.LyricsSyncFailed(index, error);
                var fresh = jobs.Load(job.Id);
                await MusicLyricsSynchronization.VerifyTrackAsync(fresh, index, fresh.Variants[index].ResultPath, token);
                timing = await sync.ReadAsync(fresh, index, token);
                if (timing?.HasPlaybackTiming != true) {
                    // This is the only retry. Device fallback already consumes it.
                    token.ThrowIfCancellationRequested();
                    OwnedProcessRegistry.Log("music_lyrics_sync_retry", "Music.LyricsAlignment", detail: error.GetType().Name);
                    LyricsRetry.Value = true;
                    try { timing = await sync.SynchronizeFreshOutputAsync(job.Id, index, token); }
                    finally { LyricsRetry.Value = false; }
                }
            }
            token.ThrowIfCancellationRequested();
            timing?.Validate();
            if (timing is not null && (timing.JobId != job.Id || timing.Variant != index ||
                timing.SourceLyrics != MusicTimedLyrics.Normalize(job.Lyrics) || timing.ProjectId != job.ProjectId || timing.ProjectStep != job.ProjectStep))
                throw new InvalidDataException("Karaoke preparation returned an unrelated lyric snapshot.");
            var available = timing?.HasPlaybackTiming == true;
            if (!available) ReportEvents.LyricsSyncFailed(index);
            jobs.SetKaraokeReadiness(job.Id, index, available ? MusicKaraokeReadiness.Ready : MusicKaraokeReadiness.Unavailable);
            ready = available;
            return available;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) {
            token.ThrowIfCancellationRequested();
            ReportEvents.LyricsSyncFailed(index, error);
            ready = false;
            throw;
        }
        finally { ReportEvents.LyricsSyncFinished(index, ready); }
    }

    internal static MusicYueRequest BuildRequest(MusicGenerationJob job, MusicGenerationVariant variant)
    {
        var prompt = MusicFtwCatalog.IsFtw(job.Variation) ? job.FtwPrompt : null;
        return new(prompt?.Style ?? job.Style, prompt?.Lyrics ?? job.Lyrics,
            variant.LanguageSeed, variant.SoundSeed, job.DurationSeconds)
        {
            Expert = job.Expert.Snapshot(), Wishes = job.Wishes?.Snapshot(), DurationAutomatic = job.DurationAutomatic,
            UseNativeDurationPolicy = job.UseNativeDurationPolicy, Loras = job.Loras.ToArray(),
            StudioRuntimeRevision = job.Variation == MusicStudioRuntime.Variation ? job.RuntimeRevision : null,
            StudioRuntimePack = job.Variation == MusicStudioRuntime.Variation ? job.RuntimePack : null,
            FollowScoreSections = job.Scores?.FollowSections == true, ScoreLyricTiming = job.Scores?.LyricTiming == true,
            AceIdea = variant.AceIdea
        };
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    { using var input = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(input, token)); }
    private static async Task MatchHashAsync(string path, string expected, CancellationToken token)
    { if (!string.Equals(await HashAsync(path, token), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Music stage checksum mismatch."); }
}
