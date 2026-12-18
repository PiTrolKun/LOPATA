using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services;

internal static class MusicHybridTakes
{
    // Only the third row is editable for this command. The first two come from the selected recording.
    internal static async Task<MusicGenerationJob> RenderAgainAsync(MusicGenerationJobs jobs,
        MusicGenerationJob source, int index, MusicExpertSettings panel, string output,
        bool separateTracks, CancellationToken token)
    {
        panel.Validate();
        if (source.Expert.Hybrid is not { } recipe || panel.Hybrid is not { } sound ||
            (uint)index >= (uint)source.Variants.Length || !MusicGenerationJobs.ResultVisible(source.Variants[index]) ||
            !MusicHybridWorker.HasCheckpoints(jobs.HybridRequestPath(source.Id, index)))
            throw new InvalidDataException("Music.Hybrid.CheckpointMismatch");

        var expert = source.Expert.Snapshot() with { Hybrid = recipe with {
            SoundFtw = sound.SoundFtw, StudioDecoder = sound.StudioDecoder, FlashSteps = sound.FlashSteps
        } };
        expert.Values["preview"] = panel.Integer("preview");
        var take = source.Variants[index];
        int seed;
        do seed = RandomNumberGenerator.GetInt32(1, int.MaxValue); while (seed == take.SoundSeed);
        expert.Values["seed"] = seed;
        var job = jobs.Create(source.ModelsRoot, output, source.Title, 1, source.DurationSeconds,
            source.Style, source.Lyrics, take with { SoundSeed = seed }, expert, source.Wishes, source.Output,
            source.Artist, source.Comment, source.DurationAutomatic, source.Cover, separateTracks: separateTracks,
            repeatSource: source);
        await MusicHybridWorker.CopyCheckpointsAsync(jobs.HybridRequestPath(source.Id, index),
            jobs.HybridRequestPath(job.Id, 0), token);
        return job;
    }
}
