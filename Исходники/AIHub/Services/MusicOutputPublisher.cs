using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services;

/// <summary>Every encoding starts from native PCM. Hashes are checkpointed before publishing either file.</summary>
public sealed class MusicOutputPublisher(IMusicAudioEncoder encoder)
{
    internal static async Task<bool> HasRecoverableWaveAsync(MusicGenerationJobs jobs, string id, int index, CancellationToken token)
    {
        try {
            var job = jobs.Load(id);
            if ((uint)index >= (uint)job.Variants.Length || job.Variants[index] is not
                { Completed: false, AudioFile: { } path, AudioHash: { } hash }) return false;
            await MatchHashAsync(path, hash, token);
            return MusicWaveFile.ReadDuration(path) > TimeSpan.Zero;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Text.Json.JsonException or OperationCanceledException or ArgumentException or OverflowException)
        { return false; }
    }

    public static Task ApplyTimedLyricsAsync(MusicGenerationJobs jobs, string jobId, int variant,
        AIHub.Models.MusicTimedLyrics timing, CancellationToken token) => new MusicLyricsTimingStore(jobs).PublishAsync(jobId, variant, timing, token);
    public static Task<MusicGenerationJob> VerifyCompletedAsync(MusicGenerationJobs jobs, string jobId, int index, CancellationToken token)
        => VerifyFilesAsync(jobs, jobId, index, completed: true, token);

    internal static Task<MusicGenerationJob> VerifyBeforeCommitAsync(MusicGenerationJobs jobs, string jobId, int index, CancellationToken token)
        => VerifyFilesAsync(jobs, jobId, index, completed: false, token);

    private static Task<MusicGenerationJob> VerifyFilesAsync(MusicGenerationJobs jobs, string jobId, int index, bool completed, CancellationToken token)
        => Task.Run(() => {
            lock (MusicLyricsTimingStore.Gate(jobs.Folder(jobId))) {
                token.ThrowIfCancellationRequested(); var current = jobs.Load(jobId);
                if (index < 0 || index >= current.Variants.Length || current.Variants[index].Completed != completed)
                    throw new InvalidDataException(completed ? "Music variant is not completed." : "Music variant changed during publication.");
                var variant = current.Variants[index];
                Match(variant.ResultPath, variant.ResultHash ?? (current.Output is null ? variant.AudioHash : null));
                if (variant.WorkshopMixHash is { } mixHash) Match(MusicStemPublisher.MixPath(variant), mixHash);
                if (variant.AdditionalPath is { } additional) Match(additional, variant.AdditionalHash);
                if (variant.Stems is { } stems) {
                    Match(MusicStemBundle.MusicPath(variant), stems.MusicHash);
                    if (variant.AdditionalPath is not null) Match(MusicStemBundle.MusicPath(variant, true), stems.AdditionalMusicHash);
                    if (stems.Published) Match(MusicStemBundle.TextPath(variant), stems.TextHash);
                }
                return current;
                void Match(string path, string? expected) {
                    token.ThrowIfCancellationRequested(); using var stream = File.OpenRead(path);
                    var actual = Convert.ToHexString(SHA256.HashData(stream));
                    if (expected is null || !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Music stage checksum mismatch.");
                }
            }
        }, token);
    public async Task<MusicGenerationVariant> PublishAsync(MusicGenerationJob job, MusicGenerationVariant variant, int index,
        Action<MusicGenerationVariant> save, CancellationToken token)
    {
        var output = job.Output!;
        var metadata = MusicSongMetadata.Create(job, variant, index);
        var operation = job.Resing is null ? "music/generate" : MusicResingWork.Kind;
        await Publish(variant.ResultPath, output.Format, output.Bitrate, false);
        if (output.AdditionalFormat is { } extra) await Publish(variant.AdditionalPath!, extra, output.AdditionalBitrate, true);
        return variant;
        async Task Publish(string destination, MusicAudioFormat format, int bitrate, bool additional)
        {
            MusicPublicationTrace.Step(additional ? "additional" : "primary");
            var knownHash = additional ? variant.AdditionalHash : variant.ResultHash;
            if (File.Exists(destination)) {
                if (knownHash is null) throw new InvalidDataException("An unrelated audio file occupies the result path.");
                await MatchHashAsync(destination, knownHash, token);
                CollectionExportJournal.Record(destination, operation);
                return;
            }
            await MatchHashAsync(variant.AudioFile!, variant.AudioHash!, token);
            var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
            try {
                await encoder.EncodeAsync(variant.AudioFile!, temporary, format, bitrate, metadata, job.Cover, token);
                MusicPublicationTrace.Step("checkpoint_hash");
                var hash = await HashAsync(temporary, token);
                variant = additional ? variant with { AdditionalHash = hash } : variant with { ResultHash = hash };
                save(variant); token.ThrowIfCancellationRequested();
                MusicPublicationTrace.Step("move");
                File.Move(temporary, destination, false);
                MusicPublicationTrace.Step("register");
                CollectionExportJournal.Record(destination, operation);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    public static async Task<string> HashAsync(string path, CancellationToken token)
    { using var input = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(input, token)); }
    public static async Task MatchHashAsync(string path, string expected, CancellationToken token)
    { if (!string.Equals(await HashAsync(path, token), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Music stage checksum mismatch."); }
}
