using System.IO;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>One section edit. Each reusable stage is saved before the next stage starts.</summary>
internal sealed class MusicResingWork(MusicGenerationJobs jobs, IMusicStemsWorker? separation = null)
{
    internal const string Kind = "music.resing";
    private readonly MusicResingStore _store = new(jobs);

    internal (MusicGenerationJob Job, MusicGenerationVariant Variant) ReadSource(MusicResingSource source)
    {
        var job = jobs.Load(source.JobId);
        var flash = MusicFlashCatalog.IsFlash(job.Variation);
        if (source.Variant < 0 || source.Variant >= job.Variants.Length || (!flash && !MusicFtwCatalog.IsFtw(job.Variation)))
            throw new InvalidDataException("Music.Resing.NoRecipe");
        var variant = job.Variants[source.Variant];
        if (!MusicGenerationJobs.ResultVisible(variant) || !File.Exists(variant.ResultPath)
            || string.IsNullOrWhiteSpace(job.Lyrics) || (job.SeparateTracks && !File.Exists(variant.AudioFile)))
            throw new InvalidDataException("Music.Resing.NoRecipe");
        if (flash)
        {
            if (job.Wishes?.Instrumental == true || variant.FlashAssets is not { } assets ||
                variant.DurationSeconds is not (>= MusicResingSpan.MinimumSeconds))
                throw new InvalidDataException("Music.Resing.NoRecipe");
            assets.Validate();
            var path = Path.Combine(jobs.Folder(source.JobId), assets.Id);
            if (!File.Exists(path + ".replay.json") || !File.Exists(path + ".vae"))
                throw new InvalidDataException("Music.Resing.NoRecipe");
        }
        else _ = MusicResingRecipe.Load(job, variant);
        return (job, variant);
    }

    internal async Task<MusicResingDraft> RunAsync(MusicResingDraft initial, Action<string> log, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        var draft = _store.Load(initial.Source, initial.Id);
        var source = await MusicOutputPublisher.VerifyCompletedAsync(jobs, draft.Source.JobId, draft.Source.Variant, token);
        var sourceVariant = source.Variants[draft.Source.Variant];
        var renderer = await MusicResingRenderer.PrepareAsync(jobs, source, draft, log, token);
        var root = _store.Folder(draft.Source, draft.Id);
        var sourcePath = Path.Combine(root, "source.wav");

        if (draft.SourceSha256 is null)
        {
            await CaptureSourceAsync(sourceVariant, sourcePath, token);
            draft = draft with { SourceSha256 = await MusicOutputPublisher.HashAsync(sourcePath, token) };
            _store.Save(draft);
        }
        else await MusicOutputPublisher.MatchHashAsync(sourcePath, draft.SourceSha256, token);

        var duration = MusicWaveFile.ReadDuration(sourcePath).TotalSeconds;
        draft.Span.Validate(duration);
        if (Math.Abs(duration - renderer.Seconds) > 0.05)
            throw new InvalidDataException("Music.Resing.ClockMismatch");

        var useVulkan = !renderer.Tail && draft.PreferVulkan && MusicFlashCatalog.IsFlash(source.Variation);
        if (!renderer.Tail && draft.SourceStems is null)
        {
            draft = draft with { SourceStems = await Separate(sourcePath, draft.SourceSha256!, "source", token) };
            _store.Save(draft);
        }
        else if (!renderer.Tail) await VerifyStemAsync(draft.SourceStems!, root, draft.SourceSha256!, token);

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
            var render = Path.Combine(root, $"render-{index}.wav");
            if (candidate.RenderHash is null)
                SaveCandidate(await renderer.RenderAsync(draft, candidate, render, SaveCandidate, token));
            else await MusicOutputPublisher.MatchHashAsync(render, candidate.RenderHash, token);

            var mix = Path.Combine(NewStage(root, "mix"), "audio.wav");
            if (renderer.Tail)
                await Task.Run(() => MusicFlashResingRange.JoinTail(sourcePath, render, draft.Span.Start, mix, token), token);
            else
            {
                if (candidate.Stems is null)
                    SaveCandidate(candidate with { Stems = await Separate(render, candidate.RenderHash!, $"candidate-{index}", token) });
                else await VerifyStemAsync(candidate.Stems, root, candidate.RenderHash!, token);
                if (useVulkan && MusicSeparationRuntime.Matches(draft.SourceStems!) &&
                    MusicSeparationRuntime.Classic(candidate.Stems!) && draft.ClassicSourceStems is null)
                {
                    // The second separation used the fallback. Rebuild only the source voice, never the Flash take.
                    draft = draft with { ClassicSourceStems = await new MusicStemsWorker().SeparateAsync(sourcePath,
                        draft.SourceSha256!, NewStage(root, "source-onnx"), log, token) };
                    _store.Save(draft);
                }
                var matched = draft.SourceFor(candidate.Stems!)!;
                if (matched.ModelRevision != candidate.Stems!.ModelRevision || matched.ModelHash != candidate.Stems.ModelHash)
                    throw new InvalidDataException("Music.Resing.DraftIncomplete");
                if (matched == draft.ClassicSourceStems)
                    await VerifyStemAsync(matched, root, draft.SourceSha256!, token);
                await Task.Run(() => MusicResingMix.Write(sourcePath, matched, candidate.Stems, draft.Span, mix, token), token);
            }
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

        Task<MusicStemReceipt> Separate(string file, string sha, string label, CancellationToken attempt)
        {
            var fast = useVulkan && draft.ClassicSourceStems is null &&
                (draft.SourceStems is null || MusicSeparationRuntime.Matches(draft.SourceStems));
            IMusicStemsWorker worker = separation ?? (fast ? new MusicFlashStems() : new MusicStemsWorker());
            return worker.SeparateAsync(file, sha, NewStage(root, label), log, attempt);
        }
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

    internal static string NewStage(string root, string stage)
    {
        var folder = Path.Combine(root, stage + "-" + Guid.NewGuid().ToString("N"));
        SafeUpdatePath.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }
}
