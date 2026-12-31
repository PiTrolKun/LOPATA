using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class LightRoom
{
    // Review only the accepted details against the prose. An earlier generated
    // summary can contain an incompatible guess, repeated again in the ending.
    private const string AlignProse = """
        You check the continuity of the approved details. These answers CANCEL any incompatible guesses.
        For each sentence say exactly what the original text would make change or become visible in effect.
        Then decide if that effect on an approved item is authorised in THIS sentence. Compare the exact
        side, amount, place, trigger and resulting position. "Once" permits only the single best matching
        passage, identified by place AND trigger. Every other movement of the same piece must be removed,
        especially an earlier, repeated, larger or implied change ("sagging", "loose", "keeps falling").
        The requested actions in performHere belong ONLY to that key. If one is missing, repair the sentence
        at the given key to include it, with its exact cause, part and amount. Outside that key describe
        the visible detail statically, even in a close view. Do not make the entire garment shift to show
        another item. Show the visible edges in their normal position instead. A separately required event
        is still binding, even if performHere is empty.
        If a fastener may move briefly at one location, a close-up at another location must preserve its
        position. An unsuccessful gesture can stay but cannot move the fabric. Even in the final shot,
        a deliberate break affects only the named part. No other change to the fit is authorised.
        Keep all layers in their approved positions even when something above is torn or removed.
        A specified action in mandatoryEvents is intentional. Preserve its time, subject and purpose.
        Mark each key other (unrelated), keep (accurate), or repair (contradiction, unrequested action or
        repetition). For repair give one complete replacement sentence. Preserve every unrelated action,
        identity, object, mood and point of view. Do not remove the required event. Resolve only the
        conflicting description. Never transfer an assigned action to another key.
        Keep the visual narrative. Translate camera jargon to everyday language. No comments, no new plot.
        A key marked needsTranslation also requires repair. Express the camera point of view naturally,
        preserving the view without foreign production terms in parentheses or abbreviations.
        For other and keep leave sentence empty. Never copy parts of the old text that caused the problem.
        """;

    private const string FollowSchedule = """
        You edit prose for continuity. The story is a rough draft. The answers and assignments performHere
        override incompatible guesses in the draft. Write the requested replacement in sentence.
        Edit only keys in story. Context sentences are read-only and have their OWN keys.
        Never move an action from context into story. There are three cases for each key.
        1. A NONEMPTY performHere is a required action. Write a new complete sentence including the action
        AT THIS LOCATION. Include its precise cause, part, amount and final position, even if the rough
        sentence only mentioned the location. Keep the surrounding story action. Never redistribute it.
        2. EMPTY performHere. If the rough text implies any movement, loosening, damage or revelation of
        that item, choose repair. Write the actual action or camera view with the item STATIC and the correct
        visible layers. Remove even a small or repeated change. No other movement of an assigned item is
        permitted except a separate explicit mandatory event. If mandatory, keep that event, on its own
        terms, respecting the newer approved layers and all details that are not supposed to change.
        3. Other sentences retain their exact wording. Use other or keep and an empty replacement.
        Preserve the object distinctions, place, character, mood and point of view. If needsTranslation is
        true, rewrite in everyday language without a foreign camera term. One complete sentence per repair,
        no explanations in the story. For effect say which specific action is permitted at that point.
        """;

    // Ask about the original sentence in isolation. A request to rewrite a whole
    // ending can otherwise undo a mandatory event at the same time as an extra slip.
    private const string LocalContinuity = """
        Copy-edit ONLY the one original sentence below. It is an imperfect draft.
        No action assigned elsewhere can occur here. Remove an extra displacement, even an implied,
        repeated or smaller one. Look at adjectives too. A "slipping" item or one "about to slide"
        still implies displacement. A stationary item may already be visible. A failed attempt at
        adjusting an item is fine. Travel with the body is fine. Do not remove the actor's gesture.
        A separately required event stays EXACTLY as in the original sentence. If a button breaks
        as a coat slips but only the break is required, remove "slipping" and KEEP THE BREAK.
        First quote exactly the few words in the original that make the unwanted change, in extra.
        In preserve copy ONLY the brief phrase in the ORIGINAL sentence for the separately required
        event if present. Never copy words from the requirements into this field.
        In sentence write the whole corrected sentence grammatically in the original language.
        Make the smallest edit possible. Preserve the subject, gesture, camera, tone, purpose and all
        other words including preserve. Do not introduce a time or a new action. If there is no
        unapproved action on this item return all fields empty. Do not explain anything.
        """;

    internal static bool PositionAction(string text) => LightDirector.MayChangeFit(text) ||
        Regex.IsMatch(text, @"\b(?:сполз|соскальз|соскольз|съезж|съех|спустил|развяз|расст[её]г|заст[её]г|смещ|сдви|задра|опуска|снима|снял|подтяг|поправ|рв[еуё]|порв|оторв|обнаж|огол|открыва|ослаб|натяг|свал|разрыв|пада|меня)\w*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string CorrectPosition(string source, string extra, string sentence, string preserve)
    {
        if (extra.Length < 3 || !OneSentence(sentence) || !PositionAction(extra) ||
            !source.Contains(extra, StringComparison.Ordinal) || sentence.Contains(extra, StringComparison.OrdinalIgnoreCase) ||
            source.IndexOf(extra, StringComparison.Ordinal) != source.LastIndexOf(extra, StringComparison.Ordinal)) return source;
        // Some responses echo the whole corrected sentence in this field. It
        // is not an event quotation. Accept only if the echo is a static view.
        if (preserve == sentence && !PositionAction(sentence)) preserve = "";
        // A quotation copied from the list of future events is not a reason to
        // discard a repair. It must remain absent in both versions of this sentence.
        // A visible edge can be retained statically. "Slips, revealing a red
        // collar" and "a red collar is visible" preserve the collar, not the
        // revealing motion. Do not waive a real, independent required action.
        if (preserve.Length > 0 && source.Contains(preserve, StringComparison.Ordinal) !=
            sentence.Contains(preserve, StringComparison.Ordinal))
        {
            if (extra.Length <= preserve.Length || !extra.Contains(preserve, StringComparison.Ordinal) ||
                !PositionAction(extra.Replace(preserve, "", StringComparison.Ordinal)) || PositionAction(sentence))
                return source;
            var edge = Regex.Match(preserve,
                @"^(?:revealing|exposing|uncovering|обнажая|открывая|оголяя)\s+(?:the\s+|a\s+|an\s+)?(?<item>.+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
            if (!edge.Success) return source;
            var item = Regex.Replace(edge.Groups["item"].Value,
                @"\s+(?:underneath|beneath it|под н(?:им|ей|ими))[\s,.;]*$", "",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).TrimEnd(',', '.', ' ');
            if (item.Length < 4 || PositionAction(item) || !LightCue.Contains(sentence, item)) return source;
        }
        return sentence;
    }

    private static bool OneSentence(string value) => value.Length is >= 4 and < 435 &&
        value.IndexOfAny(['\r', '\n']) < 0 && Regex.IsMatch(value, @"[.!?…][»""”]?$") &&
        LightStoryClock.Sentences(value).Length == 1;

    internal async Task<(string Text, LightDetailMoment[]? Moments)> AlignProseAsync(string story, string change, CancellationToken token)
    {
        var answers = Draft.Resolutions.Select(d => new { d.Item, d.Answer, d.Outer }).ToArray();
        var layers = Draft.Materials.Cards.SelectMany(c => c.Wardrobe.Select(v => new
            { wearer = c.Name, item = v.Accepted == null ? v.Name : "", v.Look, v.Over, v.Fit, v.Initial, v.Allowed, v.Description })).ToArray();
        if (answers.Length == 0 && layers.Length == 0) return (story, null);
        var sentences = LightStoryClock.Sentences(story);
        if (sentences.Length == 0) return (story, null);
        var moments = await LocateDetailsAsync(sentences, token);
        var numbered = sentences.Select((text, i) => new
        {
            key = "p" + (i + 1), text,
            performHere = moments.Where(m => m.Number == i + 1).Select(m => m.Quote).ToArray(),
            needsTranslation = LightRules.AuthorText(text, russian) && !LightRules.InterfaceNote(text, russian)
        }).ToArray();
        object EditSchema(bool mandatory) => Obj(("effect", Str(130)), ("verdict", new
        {
            type = "string", @enum = mandatory ? new[] { "repair" } : new[] { "other", "keep", "repair" }
        }), ("sentence", new { type = "string", minLength = mandatory ? 6 : 0, maxLength = 435 }));
        var edits = new List<object>();
        var local = numbered.Where(p => moments.Length > 0 && p.performHere.Length == 0 &&
            !p.needsTranslation && PositionAction(p.text)).ToArray();
        foreach (var p in local)
        {
            var input = JsonSerializer.Serialize(new
            {
                answers, layers, assignedElsewhere = moments.Select(m => m.Quote), latestStoryCorrection = change,
                separatelyRequired = Draft.Materials.OrderedEvents().Select(e => e.Action), originalSentence = p.text
            }, Json);
            var edit = await AskAsync(SystemText(LocalContinuity), input,
                Obj(("extra", Str(180)), ("preserve", Str(150)), ("sentence", Str(435))),
                620, LightRules.StoryReview, token);
            string sentence = CorrectPosition(p.text, Read(edit, "extra"), Read(edit, "sentence"), Read(edit, "preserve"));
            if (sentence != p.text && LightRules.InterfaceNote(sentence, russian))
                edits.Add(new { number = Array.IndexOf(numbered, p) + 1, sentence });
        }
        // Limit output size even for many short sentences. Each page sees the entire sequence.
        for (int first = 0; first < numbered.Length; first += 8)
        {
            var page = numbered.Skip(first).Take(8).Except(local).ToArray();
            if (page.Length == 0) continue;
            var body = JsonSerializer.Serialize(new
            {
                layers = layers.Where(v => (v.item + v.Look + v.Over + v.Fit + v.Initial + v.Allowed + v.Description).Trim().Length > 0),
                mandatoryEvents = Draft.Materials.OrderedEvents().Select(e => e.Action),
                context = numbered.Except(page).Select(p => new { p.key, p.text }),
                story = page, answers, latestStoryCorrection = change
            }, Json);
            var changes = await AskAsync(SystemText(moments.Length == 0 ? AlignProse : FollowSchedule), body,
                Obj(page.Select(p => (p.key, EditSchema(p.needsTranslation || p.performHere.Length > 0))).ToArray()),
                480 + page.Length * 210, LightRules.StoryReview, token,
                value => page.All(p => value.TryGetProperty(p.key, out var sentence)
                    && (Read(sentence, "verdict") != "repair"
                        ? !p.needsTranslation && p.performHere.Length == 0
                        : OneSentence(Read(sentence, "sentence")) && LightRules.InterfaceNote(Read(sentence, "sentence"), russian))));
            for (int i = 0; i < page.Length; i++)
            {
                var proposed = changes.GetProperty(page[i].key);
                if (Read(proposed, "verdict") == "repair")
                    edits.Add(new { number = Array.IndexOf(numbered, page[i]) + 1, sentence = Read(proposed, "sentence") });
            }
        }
        var result = ApplyEditorialChanges(story, JsonSerializer.SerializeToElement(new { edits }));
        var updated = LightStoryClock.Sentences(result);
        var bound = moments.Length == 0 || updated.Length != sentences.Length ? null :
            moments.Select(m => m with { Passage = updated[m.Number - 1] }).ToArray();
        return (result, bound);
    }

    internal static string ApplyEditorialChanges(string story, JsonElement changes)
    {
        var sentences = LightStoryClock.Sentences(story);
        var edits = new Dictionary<int, string>();
        foreach (var e in changes.GetProperty("edits").EnumerateArray())
        {
            var n = e.GetProperty("number").GetInt32();
            var value = Read(e, "sentence");
            if (n < 1 || n > sentences.Length || !OneSentence(value)) continue;
            edits.TryAdd(n, value);
        }
        // Replace by position, never globally. Repeated refrains may use identical words.
        int next = 0;
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < sentences.Length; i++)
        {
            var piece = sentences[i];
            int pos = story.IndexOf(piece, next, StringComparison.Ordinal);
            if (pos < 0) throw new InvalidOperationException(nameof(story));
            text.Append(story, next, pos - next).Append(edits.GetValueOrDefault(i + 1, piece));
            next = pos + piece.Length;
        }
        return text.Append(story, next, story.Length - next).ToString();
    }
}