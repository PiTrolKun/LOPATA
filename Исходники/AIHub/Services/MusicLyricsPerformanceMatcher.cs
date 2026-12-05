using AIHub.Models;

namespace AIHub.Services;

/// <summary>Audio order is authoritative. Authored anchors remain a separate compatibility projection for covers.</summary>
internal static class MusicLyricsPerformanceMatcher
{
    private sealed record Phrase(MusicLyricsCtcProtocol.SourceRow Row, string[] Words);
    private sealed record Anchor(Phrase Phrase, MusicTimedLyricsLine Range);

    internal static MusicLyricsAlignmentResult Match(string lyrics, double duration, MusicPerformedWord[] raw,
        IReadOnlyList<MusicPerformedWord[]> checks)
    {
        var source = MusicLyricsCtcProtocol.SourceRows(lyrics);
        var phrases = source.Select(row => new Phrase(row, Keys(row.Text)))
            .Where(phrase => phrase.Words.Length is > 0 and <= 120).ToLookup(phrase => phrase.Words[0], StringComparer.Ordinal);
        var entries = new List<MusicPerformedLine>();
        var anchors = new List<Anchor>();
        var seen = new HashSet<int>();
        var tokens = raw.Select(word => Key(word.Text)).ToArray();
        var support = checks.Select(words => words.Where(word => word.StartSeconds is not null)
            .ToLookup(word => Key(word.Text), StringComparer.Ordinal)).ToArray();
        var pending = new List<MusicPerformedWord>();
        for (var position = 0; position < raw.Length;)
        {
            var matches = phrases[tokens[position]]
                .Where(candidate => IsPhrase(candidate.Words, position))
                .OrderByDescending(candidate => candidate.Words.Length)
                .ThenByDescending(candidate => Similarity(candidate.Words, position))
                .ToArray();
            var known = matches.FirstOrDefault(candidate => !seen.Contains(candidate.Row.Index));
            if ((known ?? matches.FirstOrDefault()) is { } selected)
            {
                Flush();
                var words = raw[position..(position + selected.Words.Length)];
                var line = Line(words, known is null ? MusicPerformedLine.Addition : MusicPerformedLine.Matched);
                entries.Add(line);
                if (known is not null)
                {
                    seen.Add(known.Row.Index);
                    if (line.StartSeconds is { } start && line.EndSeconds is { } end)
                        anchors.Add(new(known, new(known.Row.SourceStart, known.Row.SourceLength, start, end)));
                }
                position += words.Length;
                continue;
            }
            var word = raw[position++];
            if (pending.Count > 0 && (pending.Count >= 12 || word.StartSeconds - pending[^1].EndSeconds > 1.2))
                Flush();
            pending.Add(word);
        }
        Flush();

        // A secondary pass can suggest missing speech, but cannot silently replace the mix.
        var alternateWords = checks.SelectMany(words => words)
            .Where(word => word.StartSeconds is not null && word.EndSeconds is not null)
            .OrderBy(word => word.StartSeconds).ThenBy(word => word.EndSeconds);
        var covered = entries.OrderBy(line => line.StartSeconds).ToArray();
        var rawStarts = raw.Select(word => (word.StartSeconds, Key(word.Text))).ToHashSet();
        var coveredIndex = 0;
        var alternate = new List<MusicPerformedWord>();
        foreach (var word in alternateWords)
        {
            while (coveredIndex < covered.Length && (covered[coveredIndex].EndSeconds ?? covered[coveredIndex].StartSeconds ?? -1) <= word.StartSeconds)
                coveredIndex++;
            var occupied = coveredIndex < covered.Length &&
                covered[coveredIndex].StartSeconds is { } start && start < word.EndSeconds &&
                (covered[coveredIndex].EndSeconds ?? start + .01) > word.StartSeconds;
            if (occupied || rawStarts.Contains((word.StartSeconds, Key(word.Text))))
                continue;
            if (alternate.Count > 0 && word.StartSeconds < alternate[^1].EndSeconds)
                continue;
            if (alternate.Count > 0 && (alternate.Count >= 12 || word.StartSeconds - alternate[^1].EndSeconds > 1.2))
            {
                entries.Add(Line(alternate.ToArray(), MusicPerformedLine.Candidate));
                alternate.Clear();
            }
            alternate.Add(word);
        }
        if (alternate.Count > 0) entries.Add(Line(alternate.ToArray(), MusicPerformedLine.Candidate));

        var performance = new MusicLyricsPerformance(entries.OrderBy(line => line.StartSeconds ?? duration).ToArray());
        performance.Validate(duration);
        var confirmed = entries.Count(entry => entry.IsSpoken);
        var state = confirmed == 0 ? "unavailable" : seen.Count == source.Length ? "complete" : "partial";
        var compatible = Project(anchors);
        return new(duration, MusicLyricsAlignmentService.Provider, MusicLyricsAlignmentService.ProviderVersion,
            state, compatible, $"Multilingual v2; spoken={confirmed}; authorAnchors={compatible.Length}; suggestions={entries.Count - confirmed}")
        { Performance = performance };

        bool IsPhrase(string[] phrase, int position)
        {
            if (position + phrase.Length > raw.Length || tokens[position + phrase.Length - 1] != phrase[^1]) return false;
            var characters = raw[position].Text.Length;
            for (var i = position + 1; i < position + phrase.Length; i++)
            {
                characters += raw[i].Text.Length + 1;
                if (characters > 2000 || raw[i].StartSeconds - (raw[i - 1].EndSeconds ?? raw[i - 1].StartSeconds) > 1.5)
                    return false;
            }
            var matches = Similarity(phrase, position);
            return matches == phrase.Length || matches >= Math.Ceiling(phrase.Length * .8)
                && Corroborated(raw.AsSpan(position, phrase.Length));
        }

        int Similarity(string[] phrase, int position)
        {
            var matches = 0;
            for (var i = 0; i < phrase.Length; i++)
                if (phrase[i] == tokens[position + i]) matches++;
            return matches;
        }

        void Flush()
        {
            if (pending.Count == 0) return;
            var words = pending.ToArray();
            var kind = Corroborated(words) ? MusicPerformedLine.Addition : MusicPerformedLine.Candidate;
            entries.Add(Line(words, kind));
            pending.Clear();
        }

        bool Corroborated(ReadOnlySpan<MusicPerformedWord> words)
        {
            // Require one other pass to hear the same words in order at the same time.
            foreach (var head in support)
            {
                var startAfter = double.NegativeInfinity;
                var matched = 0;
                foreach (var word in words)
                {
                    if (word.StartSeconds is not { } start || word.EndSeconds is not { } end || end <= start) break;
                    var center = (start + end) / 2;
                    var candidate = head[Key(word.Text)].FirstOrDefault(other =>
                        other.StartSeconds!.Value > startAfter &&
                        Math.Abs((other.StartSeconds.Value + (other.EndSeconds ?? other.StartSeconds.Value)) / 2 - center) <= .6);
                    if (candidate is null) break;
                    startAfter = candidate.StartSeconds!.Value;
                    matched++;
                }
                if (matched == words.Length) return true;
            }
            return false;
        }
    }

    private static MusicPerformedLine Line(MusicPerformedWord[] words, string kind)
    {
        var start = words[0].StartSeconds;
        var end = words[^1].EndSeconds;
        if (end <= start || start is null) end = null;
        // A word extending beyond the last decoded word makes the phrase end ambiguous.
        if (end is { } stop && words.Any(word => word.StartSeconds > stop || word.EndSeconds > stop)) end = null;
        return new(string.Join(' ', words.Select(word => word.Text)), start, end, kind) { Words = words };
    }

    private static MusicTimedLyricsLine[] Project(List<Anchor> anchors)
    {
        if (anchors.Count == 0) return [];
        var length = new int[anchors.Count];
        var parent = new int[anchors.Count];
        var best = 0;
        for (var i = 0; i < anchors.Count; i++)
        {
            length[i] = 1;
            parent[i] = -1;
            for (var j = 0; j < i; j++)
            {
                if (length[j] + 1 <= length[i] || anchors[j].Phrase.Row.Index >= anchors[i].Phrase.Row.Index ||
                    anchors[j].Range.EndSeconds > anchors[i].Range.StartSeconds) continue;
                length[i] = length[j] + 1;
                parent[i] = j;
            }
            if (length[i] > length[best]) best = i;
        }
        var result = new List<MusicTimedLyricsLine>();
        for (var i = best; i >= 0; i = parent[i]) result.Add(anchors[i].Range);
        result.Reverse();
        return result.ToArray();
    }

    private static string[] Keys(string text) => MusicLyricsAlignmentMatcher.Words().Matches(text)
        .Select(match => MusicLyricsAlignmentMatcher.Key(match.Value)).ToArray();
    private static string Key(string text) => string.Join(' ', Keys(text));
}
