using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

// The quoted line, its actual time and the author's words travel together.
// Never assign a shot number before the musical cut has been chosen.
internal sealed record LightCue(double Start, double End, string Lyrics, string Evidence)
{
    internal static string Normal(string text) => string.Join(' ', Regex.Matches(text.ToLowerInvariant()
        .Replace('ё', 'е'), @"[\p{L}\d]+", RegexOptions.CultureInvariant).Select(m => m.Value));

    internal static bool Contains(string source, string fragment) => Normal(fragment) is { Length: > 0 } key
        && (" " + Normal(source) + " ").Contains(" " + key + " ", StringComparison.Ordinal);

    // A cut may start just before a word. The displayed outcome can belong to
    // the previous beat and cannot be treated as the outcome of that word.
    internal static LightBeat[] ForPhrase(LightProduction state, LightScene scene, IEnumerable<LightCue> phrases)
    {
        if (state.Board is not { Entries.Length: > 0 } board || board.Entries.Length != state.Beats.Length) return [];
        var spans = phrases.Select(q => (from: Math.Max(q.Start, scene.Start), to: Math.Min(q.End, scene.End)))
            .Where(s => s.to > s.from).ToArray();
        var result = new List<LightBeat>();
        for (int i = 0; i < board.Entries.Length; i++)
        {
            double from = board.Entries[i].StartFrame / 24d;
            if (from >= scene.End) break;
            double to = i + 1 == board.Entries.Length ? scene.End : board.Entries[i + 1].StartFrame / 24d;
            if (spans.Any(s => Math.Min(s.to, to) - Math.Max(s.from, from) >= Math.Min(1d / 24, (s.to - s.from) * .5)))
                result.Add(state.Beats[i]);
        }
        return result.ToArray();
    }

    internal static LightCue[] During(LightProduction state, double start, double end) =>
        (state.Cues ?? []).Where(c => Math.Min(c.End, end) - Math.Max(c.Start, start)
            >= Math.Min(1d / 24, (c.End - c.Start) * .5)).ToArray();
}

internal sealed partial class LightDirector
{
    private sealed record Link(int Line, int Source, bool Each);
    private sealed record Links(Link[] Bindings);
    private sealed record Decision(string Answer, string Question);

    private const string LinkInstructions = """
        Locate explicit decisions tying a particular object or event to an actual line in the song.
        Return only the source and line numbers. Look for an author's quoted expression, an unusual meaning,
        a case of mistaken identity, or two similar objects. Questions can locate a line, but ONLY an answer
        or the author plan can bind a choice. Prefer the original answer over any summary.
        A style, setting, loose association, general mood, clothing or the mere presence of a singer is not
        an explicit decision about a specific line. Do not invent illustrations from lyrics or imply an
        order not requested by the author. Bind repeated lines only at the occurrence requested. Each is
        true only for the same decision at every identical occurrence. Otherwise it is false.
        Return an empty array if there is no such evidence.
        """;

    internal async Task BindCuesAsync(LightProduction state, SongClipLyricSource song, CancellationToken token)
    {
        if (state.Cues != null) return;
        var lines = song.Timings.Where(t => t.StartSeconds >= 0 && t.StartSeconds < analysis.DurationSeconds
            && LightCue.Normal(t.Text).Length > 0).OrderBy(t => t.StartSeconds).ToArray();
        if (lines.Length == 0 || Materials.Instrumental) { state.Cues = []; return; }

        // Bind to exact accepted text, never to the model's paraphrase of who or what was mistaken
        // for whom. The original answer often carries an inseparable camera decision in the next sentence.
        var answers = draft.Decisions.Where(d => !string.IsNullOrWhiteSpace(d.Answer))
            .Select(d => new Decision(d.Answer.Trim(), d.Question)).ToArray();
        var changes = draft.History.Where(h => h.Kind == "story.change").TakeLast(1).Select(h => h.Text);
        var notes = new[] { draft.Idea, draft.Correction, Materials.Correction }.Concat(changes)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .SelectMany(s => Regex.Split(s, @"(?<=[.!?])\s+|\r?\n+"))
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => new Decision(s.Trim(), ""));
        var sources = answers.Concat(notes).DistinctBy(x => LightCue.Normal(x.Answer)).ToArray();
        var found = new List<LightCue>();
        int start = 0;
        var totals = lines.GroupBy(l => LightCue.Normal(l.Text)).ToDictionary(g => g.Key, g => g.Count());
        while (sources.Length > 0 && start < lines.Length)
        {
            var stop = await Page(Math.Min(120, lines.Length - start), async count =>
            {
                var chunk = lines.Skip(start).Take(count).Select((c, i) => new { line = start + i + 1, c.Text }).ToArray();
                var exact = chunk.Where(c => LightCue.Normal(c.Text) is var key && key.Length >= 7 && key.Contains(' ')
                    && totals[key] == 1).SelectMany(c => sources.Select((s, j) => new { s, j })
                    .Where(x => LightCue.Contains(x.s.Answer, c.Text))
                    .Select(x => new Link(c.line, x.j + 1, false))).ToArray();
                var rule = Obj(("line", Number(start + 1, start + count)), ("source", Number(1, sources.Length)),
                    ("each", new { type = "boolean" }));
                var (result, _) = await Ask(LinkInstructions, Encode(new
                {
                    sources = sources.Select((s, j) => new { source = j + 1, s.Answer, s.Question }),
                    lines = chunk, explicitMatches = exact
                }), Obj(("bindings", new { type = "array", maxItems = Math.Min(18, count * sources.Length), items = rule })),
                    1100, LightRules.Staging, raw =>
                    {
                        var links = Read<Links>(raw);
                        if (links.Bindings.Any(b => b == null || b.Line <= start || b.Line > start + count ||
                            b.Source < 1 || b.Source > sources.Length)) throw Invalid();
                        return links.Bindings;
                    }, token);
                foreach (var b in exact.Concat(result).Distinct())
                {
                    for (int i = 0; i < lines.Length; i++)
                    {
                        var line = lines[i];
                        if (i != b.Line - 1 && (!b.Each || LightCue.Normal(line.Text) != LightCue.Normal(lines[b.Line - 1].Text))) continue;
                        var end = Math.Min(analysis.DurationSeconds, line.EndSeconds > line.StartSeconds ? line.EndSeconds.Value
                            : Math.Min(line.StartSeconds + 3, lines.Skip(i + 1).FirstOrDefault(t => t.StartSeconds > line.StartSeconds)
                                ?.StartSeconds ?? analysis.DurationSeconds));
                        found.Add(new(line.StartSeconds, end, line.Text, sources[b.Source - 1].Answer));
                    }
                }
                return start + count;
            });
            start = stop;
        }
        token.ThrowIfCancellationRequested();
        state.Cues = found.OrderBy(c => c.Start).DistinctBy(c => (c.Start, LightCue.Normal(c.Evidence))).ToArray();
        if (ReferenceEquals(state, draft.Production)) save();
    }
}