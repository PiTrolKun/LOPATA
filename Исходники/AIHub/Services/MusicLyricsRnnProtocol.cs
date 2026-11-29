using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal static class MusicLyricsRnnProtocol
{
    internal static MusicLyricsAlignmentResult Read(string json, string lyrics, double duration)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!double.IsFinite(duration) || duration is <= 0 or > 1800 ||
            root.GetProperty("schema").GetInt32() != 2 ||
            root.GetProperty("provider").GetString() != MusicLyricsAlignmentService.Provider ||
            root.GetProperty("version").GetString() != MusicLyricsAlignmentService.ProviderVersion ||
            root.GetProperty("source_hash").GetString() != MusicTimedLyrics.HashLyrics(lyrics) ||
            Math.Abs(root.GetProperty("duration_seconds").GetDouble() - duration) > .001)
            throw new InvalidDataException("RNN-T output does not match the submitted analysis.");
        var heads = root.GetProperty("heads");
        var raw = Words(heads.GetProperty("raw"), duration);
        var checks = new List<MusicPerformedWord[]> { Words(heads.GetProperty("e2e"), duration) };
        foreach (var key in new[] { "speech", "voice" })
            if (heads.TryGetProperty(key, out var head)) checks.Add(Words(head, duration));
        return MusicLyricsPerformanceMatcher.Match(lyrics, duration, raw, checks);
    }

    private static MusicPerformedWord[] Words(JsonElement items, double duration)
    {
        if (items.GetArrayLength() > 30000) throw new InvalidDataException("Oversized RNN-T word stream.");
        var words = new List<MusicPerformedWord>();
        var previous = 0d;
        foreach (var item in items.EnumerateArray())
        {
            var text = item.GetProperty("text").GetString()?.Trim();
            var start = item.GetProperty("start").GetDouble();
            var end = item.GetProperty("end").GetDouble();
            if (!double.IsFinite(start) || !double.IsFinite(end) || start < previous || end < start || end > duration + .25)
                throw new InvalidDataException("Invalid RNN-T word timing.");
            previous = start;
            if (MusicLyricsPerformance.ValidText(text, 160) && MusicLyricsAlignmentMatcher.Words().IsMatch(text!))
                words.Add(new(text!, start < duration ? start : null, end > start && end <= duration ? end : null));
        }
        return words.ToArray();
    }
}
