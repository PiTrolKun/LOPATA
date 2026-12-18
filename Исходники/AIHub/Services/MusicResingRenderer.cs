using System.IO;
using System.Text.Json.Nodes;
using Lopata.Updates;

namespace AIHub.Services;

// Only the model-specific passes differ. Recovery, separation, previews and
// publication are shared with the original FTW editor.
internal abstract class MusicResingRenderer
{
    internal abstract double Seconds { get; }
    internal virtual bool Tail => false;
    internal abstract Task<MusicResingCandidate> RenderAsync(MusicResingDraft draft, MusicResingCandidate candidate,
        string render, Action<MusicResingCandidate> checkpoint, CancellationToken token);

    internal static async Task<MusicResingRenderer> PrepareAsync(MusicGenerationJobs jobs, MusicGenerationJob source,
        MusicResingDraft draft, Action<string> log, CancellationToken token)
    {
        var variant = source.Variants[draft.Source.Variant];
        if (MusicFlashCatalog.IsFlash(source.Variation))
        {
            if (variant.DurationSeconds is not { } duration || draft.Guidance is not null ||
                draft.Prompt.Lyrics != draft.Lyrics || source.Wishes?.Instrumental == true)
                throw new InvalidDataException("Music.Resing.NoRecipe");
            MusicFlashResingRange.Validate(draft.Span, duration);
            var flash = await MusicFlashResingRecipe.LoadAsync(jobs, draft.Source, source, token);
            var worker = new MusicFlashWorker(source.ModelsRoot);
            worker.Log += log;
            return new Flash(flash, worker, MusicFlashResingRange.IsTail(draft.Span));
        }

        var recipe = MusicResingRecipe.Load(source, variant);
        var profile = source.Expert.Ftw!.Decoder;
        var ftw = new MusicFtwWorker(source.ModelsRoot, source.Variation, source.RuntimeRevision, profile);
        ftw.Log += log;
        await MusicFtwWorker.VerifyAsync(source.ModelsRoot, source.Variation, token, source.RuntimeRevision, profile);
        return new Ftw(recipe, ftw, source);
    }

    private sealed class Ftw(MusicResingRecipe recipe, MusicFtwWorker worker, MusicGenerationJob source) : MusicResingRenderer
    {
        internal override double Seconds => recipe.Seconds;
        internal override async Task<MusicResingCandidate> RenderAsync(MusicResingDraft draft, MusicResingCandidate candidate,
            string render, Action<MusicResingCandidate> checkpoint, CancellationToken token)
        {
            var model = MusicModelVariants.Artifact(source.ModelsRoot, source.Variation, source.Variation);
            var decoder = MusicFtwDecoders.PathFor(source.ModelsRoot, source.Expert.Ftw!.Decoder);
            var root = Path.GetDirectoryName(render)!;
            async Task<string> Run(JsonObject body, string stage)
            {
                var scratch = MusicResingWork.NewStage(root, stage);
                var output = Path.Combine(scratch, "audio.wav");
                await worker.RenderPreparedAsync(model, decoder, body, Path.Combine(scratch, "request.json"),
                    output, null, draft.Guidance is not null, token, source.Loras);
                return output;
            }

            if (candidate.DraftReceipt is null)
            {
                await Run(recipe.Draft(draft.Span, draft.Prompt, candidate.Seed, draft.Guidance), "draft");
                var receipt = worker.LastRequestReceipt ?? throw new InvalidDataException("Music.Resing.DraftIncomplete");
                _ = recipe.Replay(draft.Span, draft.Prompt, candidate.Seed, draft.Guidance, receipt);
                checkpoint(candidate = candidate with { DraftReceipt = receipt });
            }
            var replay = recipe.Replay(draft.Span, draft.Prompt, candidate.Seed, draft.Guidance, candidate.DraftReceipt!);
            var generated = await Run(replay, "render");
            token.ThrowIfCancellationRequested();
            File.Move(generated, render, overwrite: true);
            return candidate with { RenderHash = await MusicOutputPublisher.HashAsync(render, token),
                RenderReceipt = worker.LastRequestReceipt, Hardware = worker.LastHardware, RuntimePack = worker.LastRuntimePack };
        }
    }

    private sealed class Flash(MusicFlashResingRecipe recipe, MusicFlashWorker worker, bool tail) : MusicResingRenderer
    {
        internal override double Seconds => recipe.Seconds;
        internal override bool Tail => tail;
        internal override async Task<MusicResingCandidate> RenderAsync(MusicResingDraft draft, MusicResingCandidate candidate,
            string render, Action<MusicResingCandidate> checkpoint, CancellationToken token)
        {
            var root = Path.GetDirectoryName(render)!;
            async Task<(string Audio, string Receipt)> Run(JsonObject request, string stage, string? prefix)
            {
                var scratch = MusicResingWork.NewStage(root, stage);
                var output = Path.Combine(scratch, "audio.wav");
                await worker.RenderPreparedAsync(request, Path.Combine(scratch, "request.json"), output, prefix, token);
                return (output, await File.ReadAllTextAsync(Path.ChangeExtension(output, ".replay.json"), token));
            }

            var span = draft.Span;
            var prompt = draft.Prompt;
            var seed = candidate.Seed;
            var prefix = recipe.SourcePath(span);
            if (!tail && candidate.DraftReceipt is null)
            {
                var (audio, receipt) = await Run(recipe.Draft(span, prompt, seed, false), "draft", prefix);
                _ = recipe.Replay(span, prompt, seed, receipt);
                checkpoint(candidate = candidate with { DraftReceipt = receipt });
                // The second pass uses only the draft codes.
                File.Delete(audio);
                File.Delete(Path.ChangeExtension(audio, ".vae"));
            }
            var body = tail ? recipe.Draft(span, prompt, seed, true) : recipe.Replay(span, prompt, seed, candidate.DraftReceipt!);
            var (generated, full) = await Run(body, "render", tail ? prefix : null);
            recipe.ValidateRendered(body, full);
            var assets = await MusicFlashTakes.CaptureAsync(root, generated, token);
            token.ThrowIfCancellationRequested();
            File.Move(generated, render, overwrite: true);
            return candidate with { RenderHash = await MusicOutputPublisher.HashAsync(render, token), FlashAssets = assets,
                RenderReceipt = worker.LastRequestReceipt, Hardware = worker.LastHardware, RuntimePack = worker.LastRuntimePack };
        }
    }
}
