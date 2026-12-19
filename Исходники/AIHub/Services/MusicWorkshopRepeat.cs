using System.IO;
using System.Text.Json;
using AIHub.Services.MusicLora;

namespace AIHub.Services;

internal static class MusicWorkshopRepeat
{
    internal static MusicGenerationJob ReadSource(MusicGenerationJobs jobs, string id, int index)
    {
        var source = jobs.Load(id);
        if ((uint)index >= (uint)source.Variants.Length || !MusicGenerationJobs.ResultVisible(source.Variants[index]))
            throw new InvalidDataException("Music.Workshop.MissingHistory");
        if (source.Wishes?.Instrumental == true)
            throw new InvalidDataException("Music.Workshop.Instrumental");
        if (source.Resing is not null || source.AudioTask is { Enabled: true, UsesGenerator: false })
            throw new InvalidDataException("Music.Workshop.EditOnly");
        // Older files may omit the two integers. A missing seed must not deserialize into a valid zero.
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(jobs.Folder(id), "job.json")));
        var saved = document.RootElement.GetProperty(nameof(source.Variants))[index];
        if (!saved.TryGetProperty(nameof(MusicGenerationVariant.LanguageSeed), out var language) ||
            !saved.TryGetProperty(nameof(MusicGenerationVariant.SoundSeed), out var sound) ||
            !language.TryGetInt32(out var lm) || lm != source.Variants[index].LanguageSeed ||
            !sound.TryGetInt32(out var seed) || seed != source.Variants[index].SoundSeed)
            throw new InvalidDataException("Music.Workshop.MissingHistory");
        return source;
    }

    internal static async Task VerifyInputsAsync(MusicGenerationJobs jobs, MusicGenerationJob source, int index, CancellationToken token)
    {
        if (source.FlashSource is { } flash) await MusicFlashTakes.ResolveAsync(jobs, flash, token);
        if (source.AudioTask is { Enabled: true } task) {
            if (task.Source is { } input) await MusicAudioTaskFiles.VerifyAsync(input, token);
            foreach (var reference in task.References) await MusicAudioTaskFiles.VerifyAsync(reference, token);
        }
        if (source.Cover is { } cover)
            await MusicOutputPublisher.MatchHashAsync(cover.Path, cover.Sha256, token);
        foreach (var adapter in source.Loras.Where(x => x.Local is not null))
            await MusicLocalLoraCatalog.VerifiedPathAsync(source.ModelsRoot, adapter, source.Variation, token);
        var take = source.Variants[index];
        if ((take.EffectivePlanFile ?? take.PlanFile) is { } path)
            await MusicOutputPublisher.MatchHashAsync(path, take.EffectivePlanHash ?? take.PlanHash!, token);
    }

    internal static async Task<MusicGenerationJob> CreateAsync(MusicGenerationJobs jobs, MusicGenerationJob source,
        int index, string outputFolder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var take = source.Variants[index];
        var expert = source.Expert.Snapshot();
        if (expert.Ftw is { } ftw && MusicFtwWorker.ReadScoreSeed(take.ExecutionReceipt) is { } actual) {
            if (actual > int.MaxValue) throw new InvalidDataException("Music.Workshop.MissingHistory");
            expert = expert with { Ftw = ftw with { ScoreSeed = (int)actual } };
        }
        var result = jobs.Create(source.ModelsRoot, outputFolder, source.Title, 1, source.DurationSeconds,
            source.Style, source.Lyrics, take, expert, source.Wishes, source.Output ?? new() { Format = MusicAudioFormat.Wav },
            source.Artist, source.Comment, source.DurationAutomatic, source.Cover, source.Loras.ToArray(),
            separateTracks: true, repeatSource: source);
        var variant = result.Variants.Single() with { ScoreVersionId = take.ScoreVersionId, AceIdea = take.AceIdea };
        // A hybrid always composes its own first stage from the frozen recipe and seeds.
        if (expert.Hybrid is null && expert.Cot != "off" && (take.EffectivePlanFile ?? take.PlanFile) is { } path) {
            var score = jobs.StagePath(result.Id, ".abc");
            await CopyAsync(path, score, token);
            var hash = take.EffectivePlanHash ?? take.PlanHash!;
            await MusicOutputPublisher.MatchHashAsync(score, hash, token);
            variant = variant with { PlanFile = score, PlanHash = hash, PlanHardware = take.PlanHardware };
        }
        var inputs = source.AudioTask;
        if (inputs is { Enabled: true }) {
            // These are already trimmed and separated. Never process a saved voice reference a second time.
            var folder = Path.Combine(jobs.Folder(result.Id), "audio-inputs");
            Directory.CreateDirectory(folder);
            async Task<MusicAudioInput> CopyInputAsync(MusicAudioInput input)
            {
                var copy = input with { Path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".wav") };
                await CopyAsync(input.Path, copy.Path, token);
                await MusicAudioTaskFiles.VerifyAsync(copy, token);
                return copy;
            }
            var references = new List<MusicAudioInput>();
            foreach (var reference in inputs.References) references.Add(await CopyInputAsync(reference));
            inputs = inputs with { Source = inputs.Source is null ? null : await CopyInputAsync(inputs.Source),
                References = references.ToArray() };
        }
        result = result with { RuntimePack = source.RuntimePack, RuntimeRevision = source.RuntimeRevision,
            WorkshopOrigin = new(source.Id, index), Variants = [variant], AudioTask = inputs,
            Melody = source.Melody?.Snapshot(), Scores = source.Scores?.Snapshot() };
        jobs.Save(result);
        return result;
    }

    private static async Task CopyAsync(string from, string to, CancellationToken token)
    {
        using var input = File.OpenRead(from);
        using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, token);
    }
}
