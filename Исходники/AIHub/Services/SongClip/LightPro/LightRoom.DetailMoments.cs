using System.Text.Json;

namespace AIHub.Services.SongClip;

// Link an explicit action to a narrative occurrence while the full answer is still in view.
// A later stage may quote only the action, dropping the location at the start of the sentence.
internal sealed record LightDetailMoment(string CardId, string Quote, int Number, string Passage)
{
    internal static LightPassage? Bound(LightDetailMoment[]? moments, string card, string source,
        string quote, LightPassage[] passages)
    {
        if (moments is not { Length: > 0 } || LightCue.Normal(quote).Length < 4) return null;
        var found = moments.Where(m => m.CardId == card && LightCue.Contains(source, m.Quote) &&
                (LightCue.Contains(m.Quote, quote) || LightCue.Contains(quote, m.Quote)))
            .Select(m => passages.FirstOrDefault(p => p.Number == m.Number && p.Text == m.Passage))
            .OfType<LightPassage>().Distinct().Take(2).ToArray();
        return found.Length == 1 ? found[0] : null;
    }
}

internal sealed partial class LightRoom
{
    private const string LocateDetails = """
        Locate each specific action explicitly requested in the accepted answers. Focus on the event,
        place and trigger, even if the current prose omits the action. Do not copy a position from a
        different scene. For an action tied to a place, choose the passage at the actual location,
        NOT an earlier passage which happens to name or move the same object.
        For each action copy the ENTIRE sentence from the answer, including its initial words, place,
        trigger, object and amount, in quote. Give the corresponding sentence number of the story as
        number. Copy a few exact words from that story sentence in anchor to identify the occurrence.
        An instruction about another moment, a visual description, an upper limit, a prohibition
        or a permission without a requested action does not need a slot. If an event has no meaningful
        anchor in this story, omit it here. Distinct actions like releasing and retying are separate.
        Return an empty actions list when no action can be tied to a specific passage.
        """;

    private async Task<LightDetailMoment[]> LocateDetailsAsync(string[] sentences, CancellationToken token)
    {
        var sources = Draft.Resolutions.Select(r => (r.CardId, Text: r.Answer))
            .Concat(Draft.Materials.Cards.SelectMany(c => c.Wardrobe.Select(v => (CardId: c.Id, Text: v.Allowed))))
            .Where(s => !string.IsNullOrWhiteSpace(s.Text)).Distinct().ToArray();
        if (sources.Length == 0 || sentences.Length <= 1) return [];
        static object Index(int max) => new { type = "integer", minimum = 1, maximum = max };
        var body = JsonSerializer.Serialize(new
        {
            answers = sources.Select((s, i) => new { source = i + 1, s.Text }),
            story = sentences.Select((text, i) => new { number = i + 1, text })
        }, Json);
        var schema = Obj(("source", Index(sources.Length)), ("quote", Str(350)),
            ("number", Index(sentences.Length)), ("anchor", Str(120)));
        var reply = await AskAsync(SystemText(LocateDetails), body, Obj(("actions", Arr(schema, 16))),
            1700, LightRules.StoryReview, token);
        var result = new List<LightDetailMoment>();
        foreach (var item in reply.GetProperty("actions").EnumerateArray())
        {
            int index = item.GetProperty("source").GetInt32() - 1;
            int number = item.GetProperty("number").GetInt32();
            var quote = Read(item, "quote");
            string anchor = Read(item, "anchor");
            if (index < 0 || index >= sources.Length || number < 1 || number > sentences.Length ||
                LightCue.Normal(quote).Length < 4 || !LightCue.Contains(sources[index].Text, quote) ||
                LightCue.Normal(anchor).Length < 2 || !LightCue.Contains(sentences[number - 1], anchor)) continue;
            var source = sources[index];
            var matches = LightStoryClock.Sentences(source.Text).Where(s => LightCue.Contains(s, quote)).ToArray();
            result.Add(new(source.CardId, matches.Length == 1 ? matches[0] : quote, number, sentences[number - 1]));
        }
        // Never allow one instruction to silently authorise a repeat at a different location.
        return result.Distinct().GroupBy(m => (m.CardId, Key: LightCue.Normal(m.Quote)))
            .Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
    }
}
