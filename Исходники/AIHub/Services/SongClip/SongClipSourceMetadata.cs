using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal static class SongClipSourceMetadata
{
    internal static async Task<(string Lyrics,string Timings)> ReadAsync(string source,CancellationToken token)
    {
        await MusicAudioRuntime.Default.PrepareAsync(token);
        using var probe=JsonDocument.Parse(await MusicAudioRuntime.Default.RunAsync(true,
            ["-v","error","-show_entries","format_tags:stream=codec_type:stream_tags","-of","json",source],token));
        return await ReadAsync(source, probe.RootElement, token);
    }

    internal static async Task<(string Lyrics, string Timings)> ReadAsync(string source, JsonElement probe, CancellationToken token)
    {
        var verified = await TryReadVerifiedAsync(source, token);
        if (verified is null) return Parse(probe, acceptStructured: false);
        var tags = AudioConversionMetadata.ProbeTags(probe);
        // The text of a re-sung version contains the user's edits, including lines awaiting timing review.
        // Only confirmed timings enter the LRC.
        var lyrics = tags.GetValueOrDefault("LOPATA_OPERATION") == MusicResingWork.Kind ||
            ChineseSongTiming.IsChineseProvider(verified.Provider)
            ? verified.SourceLyrics : verified.PerformedText();
        return (lyrics, verified.HasPlaybackTiming ? MusicLyricsTimingMetadata.Lrc(verified) : "");
    }

    internal static async Task<MusicTimedLyrics?> TryReadVerifiedAsync(string source, CancellationToken token)
    {
        try { return await MusicLyricsTimingMetadata.ReadVerifiedAsync(source, token); }
        catch (Exception error) when (error is InvalidDataException or JsonException or IOException) { return null; }
    }

    internal static MusicPerformedLine[] ConfirmedLines(MusicTimedLyrics timing) => timing.Performance is { } performance
        ? performance.Entries.Where(line => line.IsConfirmed).ToArray()
        : timing.Lines.Select(line => new MusicPerformedLine(timing.SourceLyrics.Substring(line.SourceStart, line.SourceLength),
            line.StartSeconds, line.EndSeconds, MusicPerformedLine.Matched)
        {
            Words = line.Words.Select(word => new MusicPerformedWord(timing.SourceLyrics.Substring(word.SourceStart, word.SourceLength),
                word.StartSeconds, word.EndSeconds)).ToArray()
        }).ToArray();

    internal static (string Lyrics,string Timings) Parse(JsonElement probe, bool acceptStructured = true)
    {
        var tags=AudioConversionMetadata.ProbeTags(probe);
        // ID3 USLT written by LOPATA is exposed by ffprobe as lyrics-xxx;
        // other languages/descriptors have the same lyrics-* form.
        var lyrics=tags.Where(tag=>!string.IsNullOrWhiteSpace(tag.Value)&&
                (tag.Key.Equals("lyrics",StringComparison.OrdinalIgnoreCase)
                ||tag.Key.StartsWith("lyrics-",StringComparison.OrdinalIgnoreCase)
                ||tag.Key.StartsWith("unsyncedlyrics",StringComparison.OrdinalIgnoreCase)))
            .OrderBy(tag=>tag.Key.Equals("lyrics",StringComparison.OrdinalIgnoreCase)?0:1)
            .Select(tag=>tag.Value).FirstOrDefault()??"";
        var timing=tags.GetValueOrDefault(MusicLyricsTimingMetadata.LrcTag)??"";
        if (!acceptStructured && tags.ContainsKey(MusicLyricsTimingMetadata.JsonTag)) return (lyrics, "");
        if(acceptStructured && (lyrics.Length==0||timing.Length==0)&&tags.TryGetValue(MusicLyricsTimingMetadata.JsonTag,out var json))
        {
            try
            {
                var timed=JsonSerializer.Deserialize<MusicTimedLyrics>(json);
                if(timed is not null){timed.Validate();if(lyrics.Length==0)lyrics=timed.SourceLyrics;if(timing.Length==0)timing=MusicLyricsTimingMetadata.Lrc(timed);}
            }
            // An optional malformed timing tag must not discard readable text or LRC.
            catch(Exception error) when(error is JsonException or InvalidDataException) { }
        }
        return (lyrics,timing);
    }
}
