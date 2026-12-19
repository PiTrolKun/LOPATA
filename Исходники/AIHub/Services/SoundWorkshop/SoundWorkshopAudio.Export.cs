using System.IO;
using System.Text;

namespace AIHub.Services;

internal static partial class SoundWorkshopAudio
{
    private const string ExportScenario = "sound-workshop/export";

    public static async Task ExportAsync(string path, float[] stereo, string sourcePath, string title,
        string operations, CancellationToken token)
    {
        await ExportCoreAsync(path, stereo, sourcePath, title, operations, token);
        CollectionExportJournal.Record(path, ExportScenario);
    }

    public static async Task ExportPairAsync(string path, float[] stereo, string sourcePath, string title,
        string operations, string backing, float[]? music, string musicPath, string musicOperations,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = AudioPath(path);
        backing = AudioPath(backing);
        musicPath = AudioPath(musicPath);
        var folder = Path.GetDirectoryName(path);
        if (!string.Equals(folder, Path.GetDirectoryName(backing), StringComparison.OrdinalIgnoreCase) ||
            path.Equals(backing, StringComparison.OrdinalIgnoreCase) || File.Exists(path) || File.Exists(backing) ||
            Directory.Exists(path) || Directory.Exists(backing))
            throw new IOException("SoundWorkshop.Audio.Exists");
        using var operation = ComponentAudit.CaptureOperation();
        using var stage = new Scratch(folder);
        var first = stage.FilePath("voice" + Path.GetExtension(path));
        var second = stage.FilePath("music" + Path.GetExtension(backing));
        await ExportCoreAsync(first, stereo, sourcePath, title, operations, token);
        if (music is null)
        {
            if (!Path.GetExtension(musicPath).Equals(Path.GetExtension(backing), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SoundWorkshop.Audio.Invalid");
            using var source = File.OpenRead(musicPath);
            using (var copy = new FileStream(second, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await source.CopyToAsync(copy, token).ConfigureAwait(false);
                copy.Flush(true);
            }
            await MusicOutputPublisher.MatchHashAsync(second, await MusicAudioTaskFiles.HashAsync(musicPath, token), token);
        }
        else await ExportCoreAsync(second, music, musicPath, title, musicOperations, token);
        // Both files are complete. No cancellation point between publishing the siblings.
        token.ThrowIfCancellationRequested();
        File.Move(first, path, overwrite: false);
        try { File.Move(second, backing, overwrite: false); }
        catch { File.Move(path, first, overwrite: false); throw; }
        CollectionExportJournal.Record(path, ExportScenario);
        CollectionExportJournal.Record(backing, ExportScenario);
    }

    private static async Task ExportCoreAsync(string path, float[] stereo, string sourcePath, string title,
        string operations, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var operation = ComponentAudit.CaptureOperation();
        path = AudioPath(path);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("SoundWorkshop.Audio.Exists");
        var format = Enum.GetValues<MusicAudioFormat>().Single(f =>
            MusicOutputSettings.Extension(f).Equals(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase));
        sourcePath = AudioPath(sourcePath);
        using var source = File.OpenRead(sourcePath);
        await Runtime.PrepareAsync(token);
        using var scratch = new Scratch(Path.GetDirectoryName(path));
        var pcm = scratch.FilePath("out.wav");
        var result = scratch.FilePath("out" + MusicOutputSettings.Extension(format));
        try
        {
            var input = await InspectAsync(sourcePath, token).ConfigureAwait(false);
            var tags = OutputTags(input, title, operations);
            await Task.Run(() => WriteSamples(pcm, stereo, token), token).ConfigureAwait(false);
            if (format != MusicAudioFormat.Wav)
                await EncodeAsync(pcm, result, format, tags, input.Covers, token);
            await AudioMetadataWriter.AttachAsync(result, format, tags, input.Covers, token);
            await VerifyAsync(result, pcm, format, stereo.Length / 2, tags, input.Covers, scratch, token);
            using (var output = new FileStream(result, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                output.Flush(true);
            token.ThrowIfCancellationRequested();
            File.Move(result, path, overwrite: false);
        }
        catch (InvalidDataException ex) when (!ex.Message.StartsWith("SoundWorkshop.Audio.", StringComparison.Ordinal))
        {
            throw new InvalidDataException("SoundWorkshop.Audio.Validation", ex);
        }
    }

    private static async Task EncodeAsync(string pcm, string result, MusicAudioFormat format,
        Dictionary<string, string> tags, IReadOnlyList<AudioCover> covers, CancellationToken token)
    {
        var args = new List<string> { "-nostdin", "-v", "error", "-xerror", "-n", "-i", pcm };
        var comments = format is MusicAudioFormat.Opus or MusicAudioFormat.Flac;
        if (comments)
        {
            var metadata = result + ".ffmetadata";
            await File.WriteAllTextAsync(metadata, AudioConversionMetadata.Ffmetadata(tags,
                format == MusicAudioFormat.Opus ? covers.Take(1) : []), new UTF8Encoding(false), token);
            args.AddRange(["-f", "ffmetadata", "-i", metadata]);
        }
        args.AddRange(["-map", "0:a:0", "-map_metadata", comments ? "1" : "-1"]);
        args.AddRange(format switch
        {
            MusicAudioFormat.Opus => ["-c:a", "libopus", "-b:a", "320k", "-vbr", "on", "-ar", "48000", "-f", "opus"],
            MusicAudioFormat.Mp3 => ["-c:a", "libmp3lame", "-b:a", "320k", "-id3v2_version", "0", "-write_id3v1", "0", "-f", "mp3"],
            MusicAudioFormat.Flac => ["-c:a", "flac", "-compression_level", "8", "-f", "flac"],
            _ => throw new InvalidDataException("SoundWorkshop.Audio.Invalid")
        });
        args.Add(result);
        await Runtime.RunAsync(false, args, token);
    }

    private static async Task VerifyAsync(string path, string pcm, MusicAudioFormat format, int frames,
        Dictionary<string, string> tags, IReadOnlyList<AudioCover> covers, Scratch scratch, CancellationToken token)
    {
        var output = await AudioConversionMetadata.ReadAsync(Runtime, path, token);
        var expectedCodec = format == MusicAudioFormat.Wav ? "pcm_s16le" : format.ToString().ToLowerInvariant();
        var rate = format == MusicAudioFormat.Opus ? 48000 : Rate;
        if (output.Codec != expectedCodec || output.Channels != 2 || output.SampleRate != rate ||
            !double.IsFinite(output.Duration) || Math.Abs(output.Duration - frames / (double)Rate) > .1 ||
            !TagsMatch(tags, output.Tags) ||
            covers.Count > 0 && !output.Covers.Any(c => c.Data.AsSpan().SequenceEqual(covers[0].Data)))
            throw new InvalidDataException("SoundWorkshop.Audio.Validation");

        // Decode through EOF, including codec delay and padding. Containers alone can hide a truncated tail.
        var roundTrip = scratch.FilePath("verified.wav");
        await DecodeAsync(path, roundTrip, Rate, token);
        using var actual = OpenPcm(roundTrip);
        var tolerance = format == MusicAudioFormat.Opus ? 2 : 0;
        if (Math.Abs(actual.Length / BytesPerFrame - frames) > tolerance)
            throw new InvalidDataException("SoundWorkshop.Audio.Validation");
        if (MusicOutputSettings.Lossy(format)) return;
        using var original = OpenPcm(pcm);
        var left = new byte[65536];
        var right = new byte[65536];
        while (actual.Position < actual.Length)
        {
            token.ThrowIfCancellationRequested();
            var count = (int)Math.Min(left.Length, actual.Length - actual.Position);
            original.ReadExactly(left, 0, count);
            actual.ReadExactly(right, 0, count);
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count)))
                throw new InvalidDataException("SoundWorkshop.Audio.Validation");
        }
    }

    private static bool TagsMatch(Dictionary<string, string> expected, Dictionary<string, string> actual)
    {
        foreach (var (key, value) in expected)
        {
            var alternative = key switch { "track" => "tracknumber", "disc" => "discnumber", "album_artist" => "albumartist", _ => key };
            var stored = actual.GetValueOrDefault(key) ?? actual.GetValueOrDefault(alternative);
            if (stored?.ReplaceLineEndings() != value.ReplaceLineEndings()) return false;
        }
        return true;
    }

    private static Dictionary<string, string> OutputTags(AudioConversionInfo source, string title,
        string operations, string? layer = null)
    {
        // Never carry private project settings, stale generation receipts or file locations into a new output.
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "title", "artist", "album", "album_artist", "composer", "genre", "date",
            "track", "disc", "copyright", "publisher", "lyrics", "comment", "lyricist", "conductor", "performer" })
            if (source.Tags.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)) tags[key] = value;
        if (SafeIdentity(title)) tags.TryAdd("title", title);
        var models = new List<OutputModelUse>();
        if (source.Tags.TryGetValue("LOPATA_MODEL", out var model) && SafeIdentity(model))
        {
            var revision = source.Tags.GetValueOrDefault("LOPATA_MODEL_REVISION");
            models.Add(new(model, model, SafeIdentity(revision) ? revision! : "unknown", "source music (file tag)"));
            tags["LOPATA_MODEL"] = model;
            if (SafeIdentity(revision)) tags["LOPATA_MODEL_REVISION"] = revision!;
        }
        if (layer is not null || source.Tags.GetValueOrDefault("LOPATA_SEPARATOR") == MusicStemsCatalog.ModelRevision)
        {
            models.Add(new(MusicStemsCatalog.ModelId, "HT-Demucs 6s", MusicStemsCatalog.ModelRevision, "source separation"));
            tags["LOPATA_SEPARATOR"] = MusicStemsCatalog.ModelRevision;
        }
        var provenance = new OutputProvenance
        {
            Scenario = layer is null ? ExportScenario : "sound-workshop/separate/" + layer,
            CreatedUtc = DateTimeOffset.UtcNow, ModelHistory = models.Count == 0 ? "unknown" : "partial",
            Models = models.ToArray()
        };
        if (operations.Length > 48000 || operations.Contains('\\') || operations.Contains(":/") || operations.Contains('\0'))
            throw new InvalidDataException("SoundWorkshop.Audio.Validation");
        tags["encoded_by"] = "LOPATA";
        tags["LOPATA_PROVENANCE"] = provenance.Json();
        tags["LOPATA_VERSION"] = provenance.ProgramVersion;
        tags["LOPATA_OPERATION"] = provenance.Scenario;
        if (!string.IsNullOrWhiteSpace(operations)) tags["LOPATA_SOUND_WORKSHOP"] = operations;
        return tags;

        static bool SafeIdentity(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 1024 &&
            !value.Any(char.IsControl) && !value.Contains('\\') && !value.Contains(":/") && !Path.IsPathRooted(value);
    }
}
