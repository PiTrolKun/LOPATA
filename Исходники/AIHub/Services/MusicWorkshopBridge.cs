using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Links published audio only. Private generation stages can be removed after delivery.</summary>
internal static class MusicWorkshopBridge
{
    internal static event Action<string, int, MusicTrack>? CopyAdded;
    private static string Pending => Path.Combine(AppDataPaths.BaseDirectory, "Music", "WorkshopPending");

    internal static async Task<SoundWorkshopSource> SourceAsync(MusicGenerationJobs jobs, MusicGenerationJob job,
        int index, double position, CancellationToken token)
    {
        if ((uint)index >= (uint)job.Variants.Length || !MusicGenerationJobs.ResultVisible(job.Variants[index]))
            throw new InvalidDataException("Music.Workshop.MissingHistory");
        var take = job.Variants[index];
        var mix = take.Stems is null ? take.ResultPath : take.WorkshopMixHash is null ? "" : MusicStemPublisher.MixPath(take);
        string? voice = null, music = null;
        if (take.Stems is { Published: true } stems) {
            try {
                await MusicOutputPublisher.MatchHashAsync(take.ResultPath, take.ResultHash!, token);
                await MusicOutputPublisher.MatchHashAsync(MusicStemBundle.MusicPath(take), stems.MusicHash!, token);
                voice = take.ResultPath;
                music = MusicStemBundle.MusicPath(take);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) {
                if (mix.Length == 0) throw new InvalidDataException("Music.Workshop.MissingPair", ex);
            }
        }
        if (mix.Length > 0) {
            try {
                await MusicOutputPublisher.MatchHashAsync(mix, take.WorkshopMixHash ?? take.ResultHash ?? take.AudioHash!, token);
            }
            catch (Exception ex) when (voice is not null && ex is IOException or InvalidDataException or UnauthorizedAccessException) {
                mix = "";
            }
        }
        MusicTimedLyrics? timing = null;
        try {
            timing = await new MusicLyricsTimingStore(jobs).ReadForEditingAsync(job, index, token);
            if (timing is null && take.Stems?.SourceTimingHash is { } hash) {
                var path = MusicStemPublisher.SourceTimingPath(jobs, job.Id, index);
                await MusicOutputPublisher.MatchHashAsync(path, hash, token);
                var original = JsonSerializer.Deserialize<MusicTimedLyrics>(await File.ReadAllTextAsync(path, token));
                original?.Validate();
                if (original?.JobId == job.Id && original.Variant == index) timing = original;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) {
            // Missing optional alignment cannot invalidate a verified recording.
        }
        var cues = timing?.Performance is { } performance
            ? performance.Entries.Where(x => x.IsConfirmed && x.StartSeconds.HasValue && x.EndSeconds.HasValue)
                .Select(x => new SoundWorkshopCue(x.StartSeconds!.Value, x.EndSeconds!.Value, x.Text)).ToArray()
            : timing?.Lines.Select(x => new SoundWorkshopCue(x.StartSeconds, x.EndSeconds,
                timing.SourceLyrics.Substring(x.SourceStart, x.SourceLength))).ToArray();
        var title = string.IsNullOrWhiteSpace(job.ResultTitle) ? Path.GetFileNameWithoutExtension(take.ResultPath) : job.ResultTitle;
        return new(Identity(job.Id, index), title, mix, voice, music, position, job.Id, index, job.Artist, job.Lyrics,
            job.Variation, take.LanguageSeed, take.SoundSeed, job.WorkshopOrigin?.JobId, job.WorkshopOrigin?.Variant,
            job.CreatedAt, job.ModelRevision, cues, MusicFtwWorker.ReadScoreSeed(take.ExecutionReceipt) ?? job.Expert.Ftw?.ScoreSeed);
    }

    private static string Identity(string id, int index) => index == 0 ? id
        : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}/{index}"))[..16]);

    internal static async Task RegisterAsync(MusicGenerationJobs jobs, string id, Action<SoundWorkshopSource> register,
        string? pendingFolder = null)
    {
        var job = jobs.Load(id);
        if (job.WorkshopOrigin is null || !job.Variants.All(MusicGenerationJobs.ResultVisible)) return;
        var source = await SourceAsync(jobs, job, 0, 0, CancellationToken.None);
        if (string.IsNullOrEmpty(source.MixPath) || source.VoicePath is null || source.MusicPath is null)
            throw new InvalidDataException("Music.Workshop.MissingPair");
        // Persist before the database transaction. A second delivery of the same job has the same project ID.
        var marker = Path.Combine(pendingFolder ?? Pending, id + ".json");
        Save(marker, source);
        register(source);
        File.Delete(marker);
    }

    internal static void RetryPending() => RetryPending(Pending, SoundWorkshopStore.Register);

    internal static void RetryPending(string folder, Action<SoundWorkshopSource> register)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var marker in Directory.EnumerateFiles(folder, "*.json")) {
            try {
                var id = Path.GetFileNameWithoutExtension(marker);
                if (!Guid.TryParseExact(id, "N", out _)) continue;
                var source = JsonSerializer.Deserialize<SoundWorkshopSource>(File.ReadAllText(marker));
                if (source is null || source.Id != id || source.JobId != id || source.Variant != 0 ||
                    !File.Exists(source.MixPath) || !File.Exists(source.VoicePath) || !File.Exists(source.MusicPath)) continue;
                register(source);
                File.Delete(marker);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) {
                OwnedProcessRegistry.Log("music_workshop_retry_failed", "Music.Workshop", detail: ex.GetType().Name);
            }
        }
    }

    private sealed record EditedCopy(string Path, double Duration, DateTime Created);
    internal static void AddCopy(SoundWorkshopSource source, string path, double? durationSeconds = null)
    {
        if (source.JobId is not { } id) return;
        var jobs = MusicGenerationJobs.Default;
        var job = jobs.Load(id);
        if ((uint)source.Variant >= (uint)job.Variants.Length || source.Id != Identity(id, source.Variant) || !File.Exists(path))
            throw new InvalidDataException("Music.Workshop.MissingHistory");
        var audio = new FileInfo(path);
        var copy = new EditedCopy(audio.FullName, durationSeconds ?? job.Variants[source.Variant].DurationSeconds ?? 0, audio.LastWriteTime);
        var track = ToTrack(copy);
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(audio.FullName.ToUpperInvariant()))[..16]);
        Save(Path.Combine(jobs.Folder(id), $"workshop-{source.Variant}-{key}.json"), copy);
        CopyAdded?.Invoke(id, source.Variant, track);
    }

    private static MusicTrack ToTrack(EditedCopy copy) =>
        new(copy.Path, Path.GetFileName(copy.Path), TimeSpan.FromSeconds(copy.Duration), copy.Created);

    internal static IEnumerable<MusicTrack> Copies(MusicGenerationJobs jobs, string id, int index)
    {
        var copies = new List<MusicTrack>();
        foreach (var file in Directory.EnumerateFiles(jobs.Folder(id), $"workshop-{index}-*.json")) {
            try {
                var copy = JsonSerializer.Deserialize<EditedCopy>(File.ReadAllText(file));
                if (copy is { Duration: >= 0 and <= 86400, Path.Length: > 0 } && Path.IsPathFullyQualified(copy.Path) && File.Exists(copy.Path))
                    copies.Add(ToTrack(copy));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
                OwnedProcessRegistry.Log("music_workshop_copy_failed", "Music.Workshop", detail: ex.GetType().Name);
            }
        }
        return copies.OrderBy(t => t.CreatedAt);
    }

    private static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
