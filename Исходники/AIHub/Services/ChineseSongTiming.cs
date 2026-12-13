using System.IO;
using System.Text.Json;
using AIHub.Models;
using static AIHub.Services.ChineseSongPronunciation;

namespace AIHub.Services;

/// <summary>Align complete Chinese lines to independently heard phrases. No estimated word times.</summary>
internal static class ChineseSongTiming
{
    internal const string Provider = "whisper.cpp/zh-lines";
    internal static bool IsChineseProvider(string provider) => provider is Provider or QwenSongTiming.Provider;
    internal static string Version => $"small/{ComponentCatalog.Find(MusicSourceLyrics.Components[0])!.Version}/lines-1";
    private sealed record Phrase(string Text, string Key, double Start, double End);
    internal static bool IsHan(char c) => c is >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff'
        or >= '\uf900' and <= '\ufaff';

    internal static MusicLyricsAlignmentResult Read(string json, string lyrics, double duration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!double.IsFinite(duration) || duration is <= 0 or > 1800 ||
            root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("language", out var language) ||
            language.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("transcription", out var rows) || rows.ValueKind != JsonValueKind.Array ||
            rows.GetArrayLength() > 10000) throw new InvalidDataException("ExternalSong.InvalidAnalysis");
        var heard = new List<Phrase>();
        if (language.GetString() == "zh")
        {
            foreach (var row in rows.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("text", out var value) ||
                    value.ValueKind != JsonValueKind.String || !row.TryGetProperty("offsets", out var offsets) ||
                    offsets.ValueKind != JsonValueKind.Object || !offsets.TryGetProperty("from", out var from) ||
                    !offsets.TryGetProperty("to", out var to) || from.ValueKind != JsonValueKind.Number ||
                    to.ValueKind != JsonValueKind.Number || !from.TryGetDouble(out var a) || !to.TryGetDouble(out var b))
                    throw new InvalidDataException("ExternalSong.InvalidAnalysis");
                var text = value.GetString()?.Trim() ?? "";
                var start = a / 1000;
                var end = b / 1000;
                if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end > duration + .25)
                    throw new InvalidDataException("ExternalSong.InvalidAnalysis");
                end = Math.Min(end, duration);
                if (end <= start || end - start > 20 || heard.Count > 0 && start < heard[^1].End ||
                    !MusicLyricsPerformance.ValidText(text, 2000) || text.StartsWith('[') || text.StartsWith('(')) continue;
                var key = Spelling(text);
                if (key.Length is < 2 or > 96 || key.Length * 2 < text.Count(char.IsLetter) ||
                    key.StartsWith("字幕") || key.StartsWith("感谢观看") || key.StartsWith("谢谢观看") ||
                    key.Distinct().Count() == 1 && key.Length > 4) continue;
                heard.Add(new(text, key, start, end));
            }
        }

        var source = MusicLyricsCtcProtocol.SourceRows(lyrics);
        var ranges = new List<MusicTimedLyricsLine>();
        var take = new List<MusicPerformedLine>();
        if (source.Length == 0 && string.IsNullOrWhiteSpace(lyrics))
        {
            foreach (var item in heard)
                take.Add(new(item.Text, item.Start, item.End, MusicPerformedLine.Addition));
        }
        else if (source.Length > 0 && heard.Count > 0)
        {
            foreach (var (index, first, last) in Align(source.Select(row => Spelling(row.Text)).ToArray(), heard, token))
            {
                var row = source[index];
                var start = heard[first].Start;
                var end = heard[last].End;
                ranges.Add(new(row.SourceStart, row.SourceLength, start, end));
                take.Add(new(row.Text, start, end, MusicPerformedLine.Matched));
            }
        }
        var performance = new MusicLyricsPerformance(take.ToArray());
        performance.Validate(duration);
        var state = take.Count == 0 ? "unavailable" : source.Length == 0 || take.Count == source.Length ? "complete" : "partial";
        return new(duration, Provider, Version, state, ranges.ToArray(),
            $"language={language.GetString()}; phrases={heard.Count}; timed={take.Count}; source={source.Length}")
            { Performance = performance };
    }

    // Match in playback order, allowing an omitted line, an extra phrase, or one line split in two.
    // Keep only observed boundaries; never interpolate across an unmatched verse or a musical break.
    private static IEnumerable<(int Index, int First, int Last)> Align(string[] source, List<Phrase> heard,
        CancellationToken token)
    {
        using var speech = new ChineseSongPronunciation();
        var sounds = new Dictionary<string, string>(StringComparer.Ordinal);
        string PinyinOf(string key) => sounds.TryGetValue(key, out var value) ? value : sounds[key] = speech.Pinyin(key);
        // Bound the cost of fuzzy comparison even for malformed inputs with thousands of long rows.
        var fuzzy = (long)source.Sum(s => s.Length) * heard.Sum(p => p.Key.Length) <= 40_000_000;
        Func<string, string> pinyin = PinyinOf;
        var actions = new byte[source.Length, heard.Count];
        var next = new int[heard.Count + 1];
        var current = new int[heard.Count + 1];
        for (var i = source.Length - 1; i >= 0; --i)
        {
            token.ThrowIfCancellationRequested();
            var line = source[i];
            for (var j = heard.Count - 1; j >= 0; --j)
            {
                current[j] = Math.Max(next[j], current[j + 1]);
                actions[i, j] = next[j] > current[j + 1] ? (byte)0 : (byte)1;
                if (line.Length == 0) continue;
                var phrase = heard[j];
                for (var count = 1; count <= 2; ++count)
                {
                    if (count == 2 && (j + 1 == heard.Count || phrase.Key.Length >= line.Length ||
                        heard[j + 1].Start - phrase.End > .6 || heard[j + 1].End - phrase.Start > 16)) break;
                    var key = count == 1 ? phrase.Key : phrase.Key + heard[j + 1].Key;
                    var score = line == key ? 100 : fuzzy ? Similarity(line, key, pinyin) : 0;
                    // When a chorus was recognized twice before the same next line, prefer
                    // the later occurrence. Do not anchor it to an echo during the break.
                    if (score == 0 || score + next[j + count] <= current[j]) continue;
                    current[j] = score + next[j + count];
                    actions[i, j] = (byte)(count + 1);
                }
            }
            (current, next) = (next, current);
        }
        for (int i = 0, j = 0; i < source.Length && j < heard.Count;)
        {
            var action = actions[i, j];
            if (action == 0) i++;
            else if (action == 1) j++;
            else
            {
                yield return (i, j, j + action - 2);
                i++;
                j += action - 1;
            }
        }
    }

    private static int Similarity(string line, string heard, Func<string, string> pinyin)
    {
        var length = Math.Max(line.Length, heard.Length);
        if (Math.Min(line.Length, heard.Length) < 3 || Math.Abs(line.Length - heard.Length) * 3 > length) return 0;
        Span<int> matches = stackalloc int[heard.Length + 1];
        matches.Clear();
        foreach (var c in line)
        {
            var previous = 0;
            for (var k = 1; k <= heard.Length; k++)
            {
                var old = matches[k];
                matches[k] = c == heard[k - 1] ? previous + 1 : Math.Max(old, matches[k - 1]);
                previous = old;
            }
        }
        var score = matches[^1] * 100 / length;
        if (matches[^1] >= 3 && score >= 60) return score;
        // A sung syllable is often decoded as a different character with the same sound.
        // Require independent spelling support, even when pronunciation matches perfectly.
        if (matches[^1] < 1 || length is < 5 or > 36) return 0;
        var left = pinyin(line);
        var right = pinyin(heard);
        if (left.Length == 0 || right.Length == 0) return 0;
        var phonetic = SoundSimilarity(left, right);
        if (phonetic < 63) return 0;
        var syllables = left.Split(' ').Intersect(right.Split(' '), StringComparer.Ordinal).Count();
        return (phonetic >= 74 && (matches[^1] >= 2 || syllables >= 4)) ||
            (matches[^1] >= 3 && syllables >= 4) ? Math.Min(90, phonetic) : 0;
    }

    private static int SoundSimilarity(string left, string right)
    {
        Span<int> edits = stackalloc int[right.Length + 1];
        for (var k = 0; k < edits.Length; ++k) edits[k] = k;
        foreach (var c in left)
        {
            var previous = edits[0]++;
            for (var k = 1; k < edits.Length; ++k)
            {
                var old = edits[k];
                edits[k] = c == right[k - 1] ? previous : 1 + Math.Min(previous, Math.Min(old, edits[k - 1]));
                previous = old;
            }
        }
        return 100 - edits[^1] * 100 / Math.Max(left.Length, right.Length);
    }
}
