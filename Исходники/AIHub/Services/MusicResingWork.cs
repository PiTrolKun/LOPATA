using System.IO;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>One section edit. Each reusable stage is saved before the next stage starts.</summary>
internal sealed class MusicResingWork(MusicGenerationJobs jobs, IMusicStemsWorker? separation = null)
{
    internal const string Kind = "music.resing";
    private readonly MusicResingStore _store = new(jobs);
    private readonly IMusicStemsWorker _separation = separation ?? new MusicStemsWorker();

    internal (MusicGenerationJob Job, MusicGenerationVariant Variant) ReadSource(MusicResingSource source)
    {
        var job = jobs.Load(source.JobId);
        if (source.Variant < 0 || source.Variant >= job.Variants.Length || !MusicFtwCatalog.IsFtw(job.Variation))
            throw new InvalidDataException("Music.Resing.NoRecipe");
        var variant = job.Variants[source.Variant];
        if (!MusicGenerationJobs.ResultVisible(variant) || !File.Exists(variant.ResultPath)
            || string.IsNullOrWhiteSpace(job.Lyrics) || (job.SeparateTracks && !File.Exists(variant.AudioFile)))
            throw new InvalidDataException("Music.Resing.NoRecipe");
        _ = MusicResingRecipe.Load(job, variant);
        return (job, variant);
    }

    internal async Task<MusicResingDraft> RunAsync(MusicResingDraft initial, Action<string> log, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        var draft = _store.Load(initial.Source, initial.Id);
        var source = await MusicOutputPublisher.VerifyCompletedAsync(jobs, draft.Source.JobId, draft.Source.Variant, token);
        var sourceVariant = source.Variants[draft.Source.Variant];
        var recipe = MusicResingRecipe.Load(source, sourceVariant);
        var root = _store.Folder(draft.Source, draft.Id);
        var sourcePath = Path.Combine(root, "source.wav");
        var decoderProfile = source.Expert.Ftw!.Decoder;
        var worker = new MusicFtwWorker(source.ModelsRoot, source.Variation, source.RuntimeRevision, decoderProfile);
        worker.Log += log;
        await MusicFtwWorker.VerifyAsync(source.ModelsRoot, source.Variation, token, source.RuntimeRevision, decoderProfile);
        var model = MusicModelVariants.Artifact(source.ModelsRoot, source.Variation, source.Variation);
        var decoder = MusicFtwDecoders.PathFor(source.ModelsRoot, decoderProfile);

        if (draft.SourceSha256 is null)
        {
            await CaptureSourceAsync(sourceVariant, sourcePath, token);
            draft = draft with { SourceSha256 = await MusicOutputPublisher.HashAsync(sourcePath, token) };
            _store.Save(draft);
        }
        else await MusicOutputPublisher.MatchHashAsync(sourcePath, draft.SourceSha256, token);

        var duration = MusicWaveFile.ReadDuration(sourcePath).TotalSeconds;
        draft.Span.Validate(duration);
        if (Math.Abs(duration - recipe.Seconds) > 0.05)
            throw new InvalidDataException("Music.Resing.ClockMismatch");

        if (draft.SourceStems is null)
        {
            draft = draft with { SourceStems = await Separate(sourcePath, draft.SourceSha256!, "source", token) };
            _store.Save(draft);
        }
        else await VerifyStemAsync(draft.SourceStems, root, draft.SourceSha256!, token);

        for (var index = 0; index < draft.Candidates.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var candidate = draft.Candidates[index];
            var preview = _store.CandidateAudio(draft, index);
            if (candidate.AudioHash is { } audioHash)
            {
                await MusicOutputPublisher.MatchHashAsync(preview, audioHash, token);
                continue;
            }

            log($"[Re-sing] Candidate {index + 1}/{draft.Candidates.Length}.");
            if (candidate.DraftReceipt is null)
            {
                var body = recipe.Draft(draft.Span, draft.Prompt, candidate.Seed, draft.Guidance);
                var scratch = NewStage(root, "draft");
                await worker.RenderPreparedAsync(model, decoder, body, Path.Combine(scratch, "request.json"),
                    Path.Combine(scratch, "audio.wav"), null, draft.Guidance is not null, token, source.Loras);
                var receipt = worker.LastRequestReceipt ?? throw new InvalidDataException("Music.Resing.DraftIncomplete");
                _ = recipe.Replay(draft.Span, draft.Prompt, candidate.Seed, draft.Guidance, receipt);
                SaveCandidate(candidate with { DraftReceipt = receipt });
            }

            var render = Path.Combine(root, $"render-{index}.wav");
            if (candidate.RenderHash is null)
            {
                var replay = recipe.Replay(draft.Span, draft.Prompt, candidate.Seed, draft.Guidance, candidate.DraftReceipt!);
                var scratch = NewStage(root, "render");
                var generated = Path.Combine(scratch, "audio.wav");
                await worker.RenderPreparedAsync(model, decoder, replay, Path.Combine(scratch, "request.json"),
                    generated, null, draft.Guidance is not null, token, source.Loras);
                token.ThrowIfCancellationRequested();
                File.Move(generated, render, overwrite: true);
                SaveCandidate(candidate with
                {
                    RenderHash = await MusicOutputPublisher.HashAsync(render, token),
                    RenderReceipt = worker.LastRequestReceipt,
                    Hardware = worker.LastHardware,
                    RuntimePack = worker.LastRuntimePack
                });
            }
            else await MusicOutputPublisher.MatchHashAsync(render, candidate.RenderHash, token);

            if (candidate.Stems is null)
                SaveCandidate(candidate with { Stems = await Separate(render, candidate.RenderHash!, $"candidate-{index}", token) });
            else await VerifyStemAsync(candidate.Stems, root, candidate.RenderHash!, token);

            var mix = Path.Combine(NewStage(root, "mix"), "audio.wav");
            await Task.Run(() => MusicResingMix.Write(sourcePath, draft.SourceStems!, candidate.Stems!, draft.Span, mix, token), token);
            var savedHash = await MusicOutputPublisher.HashAsync(mix, token);
            File.Move(mix, preview, overwrite: true);
            SaveCandidate(candidate with { AudioHash = savedHash });

            void SaveCandidate(MusicResingCandidate updated)
            {
                var candidates = draft.Candidates.ToArray();
                candidates[index] = candidate = updated;
                draft = draft with { Candidates = candidates };
                _store.Save(draft);
                if (ApplicationBackgroundOperations.Current is { IsInOperationScope: true } controller)
                    controller.SaveCheckpoint(new { draft.Id, Ready = candidates.Count(item => item.AudioHash is not null) });
            }
        }

        return draft;

        Task<MusicStemReceipt> Separate(string file, string sha, string label, CancellationToken attempt) =>
            _separation.SeparateAsync(file, sha, NewStage(root, label), log, attempt);
    }

    private static async Task CaptureSourceAsync(MusicGenerationVariant variant, string path, CancellationToken token)
    {
        var stage = Path.Combine(NewStage(Path.GetDirectoryName(path)!, "master"), "audio.wav");
        if (variant.AudioFile is { } master && variant.AudioHash is { } sha && File.Exists(master))
        {
            await MusicOutputPublisher.MatchHashAsync(master, sha, token);
            await using var source = File.OpenRead(master);
            await using var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await source.CopyToAsync(output, token);
            output.Flush(flushToDisk: true);
        }
        else
        {
            if (variant.Stems is not null) throw new InvalidDataException("Music.Resing.NoRecipe");
            var audio = MusicAudioRuntime.Default;
            await audio.PrepareAsync(token);
            await audio.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-i", variant.ResultPath, "-map", "0:a:0",
                "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", "-f", "wav", stage], token);
        }
        _ = MusicWaveFile.ReadDuration(stage);
        File.Move(stage, path, overwrite: true);
    }

    private static async Task VerifyStemAsync(MusicStemReceipt stem, string root, string sourceHash, CancellationToken token)
    {
        var voice = Path.GetFullPath(stem.VoicePcm);
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!string.Equals(stem.SourceHash, sourceHash, StringComparison.OrdinalIgnoreCase) ||
            !voice.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        SafeUpdatePath.RejectLinks(voice);
        await MusicOutputPublisher.MatchHashAsync(voice, stem.VoiceHash, token);
    }

    private static string NewStage(string root, string stage)
    {
        var folder = Path.Combine(root, stage + "-" + Guid.NewGuid().ToString("N"));
        SafeUpdatePath.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }
}
