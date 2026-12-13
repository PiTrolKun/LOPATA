using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Services;

internal sealed record ExternalSongRequest(string Source, string SourceHash, string Lyrics)
{
    public bool ChineseAudio { get; init; }
    internal bool UsesQwen => Lyrics.Length == 0 ? ChineseAudio : ExternalSongRecognition.WhisperLanguage(this) == "zh";
    public string Id => MusicTimedLyrics.HashLyrics(string.Join('\n', SourceHash, Path.GetFileName(Source),
        MusicTimedLyrics.HashLyrics(Lyrics), MusicLyricsAlignmentService.ProviderVersion,
        MusicLyricsAlignmentService.MatcherVersion, UsesQwen ? QwenSongTiming.Version(Lyrics.Length == 0)
        : ExternalSongRecognition.WhisperLanguage(this) is { } mode
            ? $"external-song-1/{mode}/{ChineseSongTiming.Version}" : "external-song-1"))[..32].ToLowerInvariant();
}

internal sealed record PreparedExternalSong(string Path, MusicTimedLyrics Timing)
{
    public string? Notice { get; init; }
}

internal static class ExternalSongPreparation
{
    internal const string Kind = "video.external-song";
    internal const string AudioFilter = "Audio|*.wav;*.mp3;*.flac;*.m4a;*.ogg;*.opus;*.aac";
    private const string Family = "Video/ExternalSongs";
    private sealed record Receipt(string File, string SourceHash, string LyricsHash, string FileHash);

    internal static async Task<string> SuggestedLyricsAsync(string source, CancellationToken token)
    {
        if (await SongClipSourceMetadata.TryReadVerifiedAsync(source, token) is { } timing)
            return timing.SourceLyrics;
        await VideoRuntime.PrepareAsync(token);
        using var probe = await VideoRuntime.ProbeAsync(source, token);
        return SongClipSourceMetadata.Parse(probe.RootElement, acceptStructured: false).Lyrics;
    }

    internal static async Task<ExternalSongRequest> RequestAsync(string source, string lyrics, CancellationToken token)
    {
        source = Path.GetFullPath(source);
        if (Path.GetExtension(source).ToLowerInvariant() is not (".wav" or ".mp3" or ".flac" or ".m4a" or ".ogg" or ".opus" or ".aac"))
            throw new InvalidDataException("ExternalSong.InvalidAudio");
        lyrics = MusicTimedLyrics.Normalize(lyrics).Trim();
        if (lyrics.Length > 100_000) throw new InvalidDataException("ExternalSong.TextTooLong");
        return new(source, await HashAsync(source, token), lyrics);
    }

    internal static Task<PreparedExternalSong> RunAsync(ExternalSongRequest request, string title, IProgress<string>? progress,
        CancellationToken token, BackgroundOperationState? restored = null,
        Func<long, CancellationToken, Task>? confirmDownload = null) =>
        ApplicationBackgroundOperations.RunAsync(Kind, title, null, request,
            async ct =>
            {
                try { return await PrepareAsync(request, progress, ct, confirmDownload); }
                catch (VideoGenerationWorkerCrashException) { throw; }
                catch (Exception error) when (error is IOException or InvalidDataException or
                    JsonException or InvalidOperationException or UnauthorizedAccessException)
                {
                    ComponentAuditFailures.Report(error);
                    throw new BackgroundOperationFailedException(error.Message, error);
                }
            }, token, restored);

    internal static async Task RestoreAsync(BackgroundOperationState state, CancellationToken token)
    {
        var request = state.Input.Deserialize<ExternalSongRequest>() ?? throw new InvalidDataException("ExternalSong.InvalidAudio");
        await RunAsync(request, state.Title, null, token, state);
    }

    private static async Task<PreparedExternalSong> PrepareAsync(ExternalSongRequest request, IProgress<string>? progress,
        CancellationToken token, Func<long, CancellationToken, Task>? confirmDownload)
    {
        using var source = File.OpenRead(request.Source);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(source, token));
        if (!hash.Equals(request.SourceHash, StringComparison.Ordinal)) throw new IOException("ExternalSong.SourceChanged");
        var folder = ManagedWorkStorage.Current.Job(Family, request.Id);
        Directory.CreateDirectory(folder);
        var receipt = Path.Combine(folder, "prepared.json");
        if (await ReadPreparedAsync(folder, receipt, request, token) is { } cached) return cached;

        var embedded = await SongClipSourceMetadata.TryReadVerifiedAsync(request.Source, token);
        var useEmbedded = embedded is { HasPlaybackTiming: true } &&
            (request.Lyrics.Length == 0 || embedded.SourceLyrics.Trim() == request.Lyrics)
            && (!request.UsesQwen || QwenSongTiming.CanReuse(embedded, request));
        var nonce = Guid.NewGuid().ToString("N");
        var targetFolder = Path.Combine(folder, nonce);
        Directory.CreateDirectory(targetFolder);
        var stagedWave = Path.Combine(folder, "decoded-" + nonce + ".wav");
        var stagingReceipt = receipt + "." + nonce;
        var output = Path.Combine(targetFolder, Path.GetFileNameWithoutExtension(request.Source) +
            (useEmbedded ? Path.GetExtension(request.Source) : ".wav"));
        var committed = false;
        string? notice = null;
        try
        {
            if (useEmbedded)
            {
                var timing = embedded!;
                if (timing.Performance is null)
                    timing = timing with { Performance = new(SongClipSourceMetadata.ConfirmedLines(timing)) };
                await MusicLyricsTimingMetadata.WriteCopyAsync(request.Source, output, timing, token);
            }
            else
            {
                progress?.Report("ExternalSong.Decoding");
                await VideoRuntime.PrepareAsync(token);
                using var probe = await VideoRuntime.ProbeAsync(request.Source, token);
                var file = probe.RootElement.GetProperty("format");
                if (!file.TryGetProperty("duration", out var length) ||
                    !double.TryParse(length.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                    !double.IsFinite(seconds) || seconds is <= 0 or > 1800)
                    throw new InvalidDataException("ExternalSong.InvalidAudio");
                await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-i", request.Source,
                    "-map", "0:a:0", "-vn", "-map_metadata", "0", "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", stagedWave], token);
                await ApplicationBackgroundOperations.RetireModelsAsync();
                var result = await ExternalSongRecognition.AnalyzeAsync(request, stagedWave, folder, seconds, progress, token, confirmDownload);
                if (result.Provider == QwenSongTiming.Provider) notice = QwenSongTiming.Notice(result);
                var timing = CreateTiming(request, result, await MusicLyricsTimingMetadata.AudioPayloadHashAsync(stagedWave, token));
                await MusicLyricsTimingMetadata.WriteCopyAsync(stagedWave, output, timing, token);
            }

            var portable = await MusicLyricsTimingMetadata.ReadVerifiedAsync(output, token) ??
                throw new InvalidDataException("ExternalSong.InvalidAudio");
            var saved = new Receipt(Path.GetRelativePath(folder, output), hash,
                MusicTimedLyrics.HashLyrics(request.Lyrics), await HashAsync(output, token));
            await File.WriteAllTextAsync(stagingReceipt, JsonSerializer.Serialize(saved), token);
            token.ThrowIfCancellationRequested();
            File.Move(stagingReceipt, receipt, true);
            committed = true;
            return new(output, portable) { Notice = notice };
        }
        finally
        {
            Remove(stagedWave);
            Remove(stagingReceipt);
            if (!committed)
            {
                Remove(output);
                try { Directory.Delete(targetFolder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static MusicTimedLyrics CreateTiming(ExternalSongRequest request, MusicLyricsAlignmentResult result, string audioHash)
    {
        var performance = result.Performance ?? throw new InvalidDataException("ExternalSong.InvalidAnalysis");
        var lyricText = request.Lyrics;
        var lines = result.Lines;
        if (lyricText.Length == 0)
        {
            lyricText = performance.Text();
            var offset = 0;
            var ranges = new List<MusicTimedLyricsLine>();
            foreach (var line in performance.Entries.Where(line => line.IsConfirmed))
            {
                if (line.IsSpoken && line.StartSeconds is { } start && line.EndSeconds is { } end &&
                    (ranges.Count == 0 || start >= ranges[^1].EndSeconds))
                    ranges.Add(new(offset, line.Text.Length, start, end));
                offset += line.Text.Length + 1;
            }
            lines = ranges.ToArray();
        }
        return new MusicTimedLyrics
        {
            JobId = request.Id, Variant = 0, SourceLyrics = lyricText, LyricsHash = MusicTimedLyrics.HashLyrics(lyricText),
            AudioPayloadHash = audioHash, DurationSeconds = result.DurationSeconds, Provider = result.Provider,
            ProviderVersion = result.ProviderVersion, Accuracy = "approximate", Lines = lines, Performance = performance
        };
    }

    private static async Task<PreparedExternalSong?> ReadPreparedAsync(string folder, string receipt, ExternalSongRequest request,
        CancellationToken token)
    {
        try
        {
            if (!File.Exists(receipt) || JsonSerializer.Deserialize<Receipt>(await File.ReadAllTextAsync(receipt, token)) is not { } saved ||
                saved.SourceHash != request.SourceHash || saved.LyricsHash != MusicTimedLyrics.HashLyrics(request.Lyrics) ||
                Path.IsPathRooted(saved.File)) return null;
            var path = Path.GetFullPath(Path.Combine(folder, saved.File));
            if (!path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path) || saved.FileHash != await HashAsync(path, token)) return null;
            var timing = await MusicLyricsTimingMetadata.ReadVerifiedAsync(path, token);
            // A previous recognizer may have completed with zero words. Such a receipt
            // must not suppress a new attempt after a component or language change.
            return timing is { HasPlaybackTiming: true } ? new(path, timing) : null;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        { return null; }
    }

    private static async Task<string> HashAsync(string path, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token));
    }

    private static void Remove(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
