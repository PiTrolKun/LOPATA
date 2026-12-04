using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AIHub.Services;

public sealed record AudioConversionResult(string OutputPath, string MetadataPath, IReadOnlyList<string> ArchivedOnly);

public sealed class AudioConversionService(MusicAudioRuntime? runtime = null)
{
    private readonly MusicAudioRuntime _runtime = runtime ?? MusicAudioRuntime.Default;
    private bool _prepared;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, MaxDepth = 16 };
    internal const long MaximumHistoryBytes = 256L * 1024 * 1024;

    public async Task PrepareAsync(CancellationToken token)
    { await _runtime.PrepareAsync(token); _prepared = true; }

    internal async Task<AudioConversionInfo> InspectAsync(string source, CancellationToken token)
    {
        if (!AIHub.Models.AudioShellRequest.Supported(source)) throw new InvalidDataException("AudioShell.UnsupportedFile");
        var info = await AudioConversionMetadata.ReadAsync(_runtime, source, token);
        if (info.Codec is not ("mp3" or "opus" or "flac" or "pcm_s16le")
            || info.SampleRate <= 0 || info.Channels is < 1 or > 8 || info.Duration <= 0)
            throw new InvalidDataException("AudioShell.UnsupportedCodec");
        return info;
    }

    public async Task<AudioConversionResult> ConvertAsync(string source, string? folder, MusicAudioFormat format, int bitrate, CancellationToken token)
    {
        if (!Enum.IsDefined(format) || bitrate is not (160 or 192 or 256 or 320)) throw new ArgumentOutOfRangeException(nameof(format));
        token.ThrowIfCancellationRequested();
        if (!_prepared) await PrepareAsync(token);
        // Block writers and deletion for the full source snapshot/encode transaction.
        using var sourceLease = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var info = await InspectAsync(source, token);
        if (format == MusicAudioFormat.Wav && info.Bits > 16) throw new InvalidDataException("AudioShell.UnsupportedPrecision");
        if (format == MusicAudioFormat.Mp3 && info.Channels > 2) throw new InvalidDataException("AudioShell.UnsupportedChannels");
        if (format == MusicAudioFormat.Mp3 && info.SampleRate is not (8000 or 11025 or 12000 or 16000 or 22050 or 24000 or 32000 or 44100 or 48000))
            throw new InvalidDataException("AudioShell.UnsupportedRate");
        var sourceHash = Convert.ToHexString(await SHA256.HashDataAsync(sourceLease, token));
        var sources = await InheritedAsync(source, sourceHash, token);
        sources.Add(JsonSerializer.SerializeToElement(new { FileName = Path.GetFileName(source), Sha256 = sourceHash,
            info.Tags, info.Blocks, info.Probe }, Json));
        var directory = string.IsNullOrWhiteSpace(folder) ? Path.GetDirectoryName(Path.GetFullPath(source))! : Path.GetFullPath(folder);
        Directory.CreateDirectory(directory);
        var extension = MusicOutputSettings.Extension(format);
        var stem = Path.GetFileNameWithoutExtension(source);
        string destination, reservationPath; FileStream reservation;
        for (var suffix = 1; ; suffix++)
        {
            destination = Path.Combine(directory, stem + "_" + format.ToString().ToLowerInvariant() + (suffix == 1 ? "" : "_" + suffix) + extension);
            reservationPath = destination + ".lopata-converting";
            if (File.Exists(destination) || File.Exists(destination + ".metadata.json") || Directory.Exists(destination)) continue;
            try { reservation = new FileStream(reservationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None); break; }
            catch (IOException) when (File.Exists(reservationPath)) { }
        }
        var temporary = Path.Combine(directory, ".lopata-audio-" + Guid.NewGuid().ToString("N"));
        var metadata = temporary + ".ffmetadata"; var sidecar = temporary + ".json";
        var metadataDestination = destination + ".metadata.json";
        var provenance = new OutputProvenance { Scenario = "audio/convert", CreatedUtc = DateTimeOffset.UtcNow };
        var outputTags = new Dictionary<string, string>(info.Tags, StringComparer.OrdinalIgnoreCase)
        {
            ["encoded_by"] = "LOPATA", ["LOPATA_PROVENANCE"] = provenance.Json()
        };
        try
        {
            await File.WriteAllTextAsync(metadata, AudioConversionMetadata.Ffmetadata(outputTags,
                format == MusicAudioFormat.Opus ? info.Covers.Take(1) : []), new System.Text.UTF8Encoding(false), token);
            var args = new List<string> { "-nostdin", "-v", "error", "-n", "-i", source, "-f", "ffmetadata", "-i", metadata,
                "-map", "0:a:0", "-map_metadata", format is MusicAudioFormat.Mp3 or MusicAudioFormat.Wav ? "-1" : "1", "-map_chapters", "-1" };
            args.AddRange(format switch
            {
                MusicAudioFormat.Opus => new[] { "-c:a", "libopus", "-b:a", bitrate + "k", "-vbr", "on", "-ar", "48000", "-f", "opus" },
                MusicAudioFormat.Mp3 => new[] { "-c:a", "libmp3lame", "-b:a", bitrate + "k", "-id3v2_version", "0", "-write_id3v1", "0", "-f", "mp3" },
                MusicAudioFormat.Flac => new[] { "-c:a", "flac", "-compression_level", "8", "-f", "flac" },
                _ => new[] { "-c:a", "pcm_s16le", "-f", "wav" }
            });
            args.Add(temporary); await _runtime.RunAsync(false, args, token, TimeSpan.FromHours(12));
            await AudioMetadataWriter.AttachAsync(temporary, format, outputTags, info.Covers, token);
            var result = await AudioConversionMetadata.ReadAsync(_runtime, temporary, token);
            var rate = format == MusicAudioFormat.Opus ? 48000 : info.SampleRate;
            if (result.Channels != info.Channels || result.SampleRate != rate || Math.Abs(result.Duration - info.Duration) > .15
                || (format == MusicAudioFormat.Flac && info.Bits > 0 && result.Bits < info.Bits))
                throw new InvalidDataException("AudioShell.ValidationFailed");
            await _runtime.RunAsync(false, ["-nostdin", "-v", "error", "-xerror", "-i", temporary, "-map", "0:a:0", "-c:a", "pcm_s16le", "-f", "null", "-"], token, TimeSpan.FromHours(12));
            var missing = info.Tags.Where(t => !result.Tags.TryGetValue(t.Key, out var value) || value != t.Value).Select(t => t.Key).ToList();
            if (info.Covers.Any(c => !result.Covers.Any(r => c.Data.AsSpan().SequenceEqual(r.Data)))) missing.Add("cover");
            if (info.Probe.TryGetProperty("chapters", out var chapters) && chapters.GetArrayLength() > 0) missing.Add("chapters");
            var outputHash = await HashAsync(temporary, token);
            await using (var file = new FileStream(sidecar, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(file, new { SchemaVersion = 1, AudioSha256 = outputHash, Sources = sources,
                    OutputTags = result.Tags, ArchivedOnly = missing }, Json, token);
                file.Flush(true);
            }
            // Verify durable backup before publishing either final filename.
            using (var check = await ReadHistoryAsync(sidecar, outputHash, token))
            {
                if (check.RootElement.GetProperty("Sources").GetArrayLength() != sources.Count)
                    throw new InvalidDataException("AudioShell.ValidationFailed");
            }
            await using (var file = new FileStream(temporary, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) file.Flush(true);
            token.ThrowIfCancellationRequested();
            File.Move(sidecar, metadataDestination, false);
            try { File.Move(temporary, destination, false); }
            catch { File.Delete(metadataDestination); throw; }
            CollectionExportJournal.Record(destination, provenance.Scenario);
            return new(destination, metadataDestination, missing);
        }
        finally
        {
            // No completed output is removed by cancellation or window closure.
            foreach (var path in new[] { temporary, metadata, sidecar, temporary + ".tags" }) if (File.Exists(path)) File.Delete(path);
            reservation.Dispose(); File.Delete(reservationPath);
        }
    }
    private static async Task<List<JsonElement>> InheritedAsync(string path, string hash, CancellationToken token)
    {
        try
        {
            using var json = await ReadHistoryAsync(path + ".metadata.json", hash, token);
            return json.RootElement.GetProperty("Sources").EnumerateArray().Select(source => source.Clone()).ToList();
        }
        catch (FileNotFoundException) { return []; }
    }

    internal static async Task<JsonDocument> ReadHistoryAsync(string path, string hash, CancellationToken token,
        long limit = MaximumHistoryBytes)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        if (file.Length > limit) throw new InvalidDataException("AudioShell.MetadataTooLarge");
        try
        {
            var json = await JsonDocument.ParseAsync(file, new() { MaxDepth = Json.MaxDepth }, token);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("SchemaVersion", out var schema) && schema.ValueKind == JsonValueKind.Number
                && schema.TryGetInt32(out var version) && version == 1
                && root.TryGetProperty("AudioSha256", out var audio) && audio.ValueKind == JsonValueKind.String
                && audio.GetString() == hash && root.TryGetProperty("Sources", out var sources)
                && sources.ValueKind == JsonValueKind.Array && sources.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object))
                return json;
            json.Dispose();
        }
        catch (JsonException error) { throw new InvalidDataException("AudioShell.SidecarChanged", error); }
        throw new InvalidDataException("AudioShell.SidecarChanged");
    }
    private static async Task<string> HashAsync(string path, CancellationToken token)
    { await using var file = File.OpenRead(path); return Convert.ToHexString(await SHA256.HashDataAsync(file, token)); }

}
