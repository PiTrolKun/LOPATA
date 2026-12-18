using System.Text;
using System.Text.RegularExpressions;
using AIHub.Models;

namespace AIHub.Services;

internal sealed record MusicKaraokeCue(MusicPerformedLine Line, MusicPlaybackTextRange? Intent, int? Mark, MusicPlaybackTextRange? Result);

internal sealed partial record MusicKaraokeText(string Text, MusicKaraokeCue[] Cues,
    MusicPlaybackTextRange[] Changes, MusicPlaybackTextRange[] Unconfirmed)
{
    // Count only recognised lyrics, using the same green ranges the karaoke editor displays.
    // Unconfirmed lines, instrumental cues and vocal events are not evidence of changed words.
    internal bool MostSungLinesChanged()
    {
        if (Changes.Length == 0) return false;
        var changed = Changes.ToHashSet();
        var spoken = 0;
        var different = 0;
        foreach (var cue in Cues)
        {
            if (!cue.Line.IsSpoken || cue.Result is not { } range) continue;
            spoken++;
            if (changed.Contains(range)) different++;
        }
        return different * 2 > spoken;
    }

    private sealed record Edit(int At, int Length, int? Cue, string Text, bool Changed);

    internal MusicKaraokeCue? At(double seconds) =>
        Cues.FirstOrDefault(cue => cue.Line.StartSeconds is { } start && cue.Line.EndSeconds is { } end &&
            start <= seconds && seconds < end && (cue.Intent is not null || cue.Mark is not null || cue.Result is not null));

    internal static MusicKaraokeText? Build(MusicTimedLyrics timing, string authored, bool bindsDraft)
    {
        if (timing.Performance is not { Entries.Length: > 0 } performance) return null;
        var source = bindsDraft ? MusicTimedLyrics.Normalize(authored) : timing.SourceLyrics;
        var rows = MusicLyricsCtcProtocol.SourceRows(source);
        var entries = performance.Entries;
        var anchors = new int?[entries.Length];
        var used = new HashSet<int>();
        // Exact source offsets from the analyzer keep equal, repeated lines distinct.
        if (source == timing.SourceLyrics)
        {
            var byOffset = rows.ToDictionary(row => row.SourceStart, row => row.Index);
            var byTime = timing.Lines.ToLookup(line => line.StartSeconds);
            for (var i = 0; i < entries.Length; i++)
            {
                if (entries[i] is not { Kind: MusicPerformedLine.Matched, StartSeconds: { } start }) continue;
                foreach (var line in byTime[start])
                    if (byOffset.TryGetValue(line.SourceStart, out var index) && used.Add(index))
                    {
                        anchors[i] = index;
                        break;
                    }
            }
        }

        var partialAnchors = FindPartiallyRecognizedRows(rows, entries, anchors);
        foreach (var (cue, row) in partialAnchors)
        {
            anchors[cue] = row;
            used.Add(row);
        }
        var next = Following(anchors);
        var previous = -1;
        var equivalent = rows.ToLookup(row => Key(row.Text), StringComparer.Ordinal);
        for (var i = 0; i < entries.Length; i++)
        {
            if (anchors[i] is { } anchor) { previous = anchor; continue; }
            if (!entries[i].IsSpoken) continue;
            var options = equivalent[Key(entries[i].Text)].Where(row => !used.Contains(row.Index));
            var match = options.FirstOrDefault(row => row.Index > previous && row.Index < (next[i] ?? rows.Length));
            if (match is null && entries[i].Kind == MusicPerformedLine.Matched) match = options.FirstOrDefault();
            if (match is not null) { anchors[i] = previous = match.Index; used.Add(match.Index); }
        }

        next = Following(anchors);
        int? before = null;
        var edits = new List<Edit>();
        var marks = new int?[entries.Length];
        var intentions = new MusicPlaybackTextRange?[entries.Length];
        var results = new MusicPlaybackTextRange?[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            if (!entries[i].IsConfirmed && !partialAnchors.ContainsKey(i)) continue;
            if (anchors[i] is { } anchor)
            {
                before = anchor;
                var row = rows[anchor];
                var same = Key(row.Text) == Key(entries[i].Text);
                var end = row.SourceStart + row.SourceLength;
                if (bindsDraft)
                {
                    var first = Offset(row.SourceStart);
                    if (same || !partialAnchors.ContainsKey(i)) intentions[i] = new(first, Offset(end) - first);
                    if (!same) marks[i] = Offset(end);
                }
                edits.Add(new(row.SourceStart, row.SourceLength, i, same ? row.Text : entries[i].Text, !same));
                continue;
            }

            var position = before is { } prior ? After(rows[prior]) :
                next[i] is { } later ? Before(rows[later]) : source.Length;
            edits.Add(new(position, 0, i, entries[i].Text, true));
            if (bindsDraft)
                marks[i] = Offset(before is { } near ? rows[near].SourceStart + rows[near].SourceLength : position);
        }

        if (entries.Any(line => line.IsSpoken))
            foreach (var row in rows.Where(row => !used.Contains(row.Index) && row.Text.Any(char.IsLetterOrDigit)))
                edits.Add(new(row.SourceStart, row.SourceLength, null, row.Text, false));

        var result = new StringBuilder(source.Length);
        var changes = new List<MusicPlaybackTextRange>();
        var unconfirmed = new List<MusicPlaybackTextRange>();
        var cursor = 0;
        foreach (var edit in edits.OrderBy(edit => edit.At).ThenBy(edit => edit.Length).ThenBy(edit => edit.Cue))
        {
            result.Append(source, cursor, edit.At - cursor);
            if (edit.Length == 0 && result.Length > 0 && result[^1] != '\n') result.Append('\n');
            var range = new MusicPlaybackTextRange(result.Length, edit.Text.Length);
            if (edit.Cue is { } cue) results[cue] = range;
            else unconfirmed.Add(range);
            if (edit.Changed) changes.Add(range);
            result.Append(edit.Text);
            if (edit.Length == 0) result.Append('\n');
            cursor = edit.At + edit.Length;
        }
        result.Append(source, cursor, source.Length - cursor);

        // A take can sing the chorus before an earlier verse. Build the result in
        // playback order whenever projecting it onto the draft would jump backwards.
        var previousResult = -1;
        for (var index = 0; index < results.Length; index++)
        {
            if (results[index] is not { } target || entries[index].StartSeconds is null || entries[index].EndSeconds is null)
                continue;
            if (target.Start < previousResult)
            {
                RebuildInPlaybackOrder();
                break;
            }
            previousResult = target.Start;
        }

        return new(result.ToString(), entries.Select((line, i) =>
            new MusicKaraokeCue(line, intentions[i], marks[i], results[i])).ToArray(), changes.ToArray(), unconfirmed.ToArray());

        void RebuildInPlaybackOrder()
        {
            result.Clear();
            changes.Clear(); unconfirmed.Clear();
            var inPlaybackOrder = edits.Where(edit => edit.Cue.HasValue).OrderBy(edit => edit.Cue);
            foreach (var edit in inPlaybackOrder.Concat(edits.Where(edit => edit.Cue is null)))
            {
                if (result.Length > 0) result.Append('\n');
                var range = new MusicPlaybackTextRange(result.Length, edit.Text.Length);
                result.Append(edit.Text);
                if (edit.Cue is { } cue) results[cue] = range;
                else unconfirmed.Add(range);
                if (edit.Changed) changes.Add(range);
            }
        }

        int Offset(int canonical) => MusicLyricsPlaybackBinding.OriginalOffset(authored, canonical);
        int Before(MusicLyricsCtcProtocol.SourceRow row) =>
            row.SourceStart == 0 ? 0 : source.LastIndexOf('\n', row.SourceStart - 1) + 1;
        int After(MusicLyricsCtcProtocol.SourceRow row)
        {
            var newline = source.IndexOf('\n', row.SourceStart + row.SourceLength);
            return newline < 0 ? source.Length : newline + 1;
        }
    }

    private static Dictionary<int, int> FindPartiallyRecognizedRows(
        MusicLyricsCtcProtocol.SourceRow[] rows, MusicPerformedLine[] entries, int?[] directAnchors)
    {
        const double maxNeighborGapSeconds = 3;
        var found = new Dictionary<int, int>();
        for (var i = 1; i < entries.Length - 1; i++)
        {
            if (entries[i] is not { Kind: MusicPerformedLine.Addition,
                    StartSeconds: { } start, EndSeconds: { } end } ||
                directAnchors[i - 1] is not { } before || directAnchors[i + 1] != before + 2 ||
                entries[i - 1].EndSeconds is not { } leftEnd || entries[i + 1].StartSeconds is not { } rightStart ||
                leftEnd > start || start >= end || end > rightStart ||
                start - leftEnd > maxNeighborGapSeconds || rightStart - end > maxNeighborGapSeconds)
                continue;

            // Locate a supported phrase by its neighbors without binding it to a different repeat.
            if (Key(entries[i - 1].Text) == Key(rows[before].Text) &&
                Key(entries[i + 1].Text) == Key(rows[before + 2].Text) &&
                IsClosePartialPhrase(rows[before + 1].Text, entries[i].Text))
                found.Add(i, before + 1);
        }
        return found;
    }

    private static bool IsClosePartialPhrase(string authored, string candidate)
    {
        var expected = Words(authored);
        var heard = Words(candidate);
        if (expected.Length != heard.Length || heard.Length < 2 ||
            !heard.Take(heard.Length - 1).Any(word => word.Length >= 4))
            return false;

        var substitutions = 0;
        for (var i = 0; i < expected.Length; i++)
        {
            var word = expected[i];
            var sample = heard[i];
            if (word == sample) continue;
            if (sample.Length < 4 || !sample.All(char.IsLetter) || !word.All(char.IsLetter)) return false;
            if (i == expected.Length - 1 && word.Length - sample.Length is 1 or 2 &&
                word.StartsWith(sample, StringComparison.Ordinal))
                continue;
            if (word.Length != sample.Length) return false;
            for (var j = 0; j < word.Length; j++)
                if (word[j] != sample[j] && ++substitutions > 1) return false;
        }
        return true;

        static string[] Words(string text) => MusicLyricsAlignmentMatcher.Words().Matches(text)
            .Select(match => Key(match.Value)).ToArray();
    }

    private static int?[] Following(int?[] anchors)
    {
        var result = new int?[anchors.Length];
        int? next = null;
        for (var i = anchors.Length - 1; i >= 0; i--)
        {
            result[i] = next;
            if (anchors[i] is { } row) next = row;
        }
        return result;
    }

    private static string Key(string text) =>
        string.Concat(StretchedVowel().Replace(text.Normalize().ToLowerInvariant().Replace('ё', 'е'), "$1").Where(char.IsLetterOrDigit));

    [GeneratedRegex(@"([аеёиоуыэюяaeiou])(?:[-‐‑]\1)+", RegexOptions.CultureInvariant)]
    private static partial Regex StretchedVowel();
}
