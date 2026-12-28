using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

// Only model output. Never rewrite a project brief, a lyric, a manual edit or a signed plan.
internal static class SongClipGeneratedProse
{
    private static readonly Regex QuoteRun = new(@"(?:[""“”„«»]\s*){8,}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Heading = new(@"^[ \t]*phase[ \t]*(?<number>[1-9][0-9]*)[ \t]*:[ \t]*(?=\S)",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Observer = new(
        @"^(?:the\s+)?camera,\s+(?:acting|serving)\s+as\s+the\s+eyes\s+of\s+" + SongClipSubjectVariants.MarkerPattern + @",\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A retry can still label the owner of the viewpoint even though no photo is
    // selected. Only rewrite the camera prefix, never a subject in the action.
    internal static SongClipMontageShot ResolveObserver(SongClipMontageShot shot, SongClipReferenceRole[]? roles)
    {
        if (shot.PerformerVisible || shot.ReferenceIndices.Length != 0 || roles is not [var role]) return shot;
        var match = Observer.Match(shot.Prompt);
        if (!match.Success || shot.Prompt.Length - match.Length < 20 || match.Groups[2].Success
            || SongClipSubjectVariants.SourceIndex(match) != role.Index
            || SongClipSubjectVariants.Markers().IsMatch(shot.Prompt, match.Length)) return shot;
        return shot with { Prompt = "The first-person camera " + shot.Prompt[match.Length..] };
    }

    private const string Picture = @"<Subject\s+[1-9][0-9]*>";
    private static readonly Regex Concealed = new(
        @"\b(?:completely|fully|entirely)\s+(?:obscuring|concealing|hiding)\s+(?<hidden>"
        + Picture + @"(?:\s+and\s+" + Picture + @")?)(?:\s+(?:beneath|under|behind)\b|[.!?])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Reveal = new(
        @"\b(?:not|never|no longer|without|avoid\w*|almost|nearly|partially|briefly|last visible|still visible|remains? visible|reveal\w*|emerg\w*|face\w*|skin|hands?|figures?|bodies|body|silhouettes?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static SongClipWriterJournal.Review ConcealmentReview(SongClipMontageShot shot,
        SongClipMontageShot result)
    {
        if (shot != result) return SongClipWriterJournal.Review.Corrected;
        if (!SongClipSubjectVariants.Markers().IsMatch(shot.Prompt)) return SongClipWriterJournal.Review.NotApplied;
        if (shot.PerformerVisible || shot.ReferenceIndices.Length != 0 || Reveal.IsMatch(shot.Prompt))
            return SongClipWriterJournal.Review.VisibilityEvidence;
        return SongClipWriterJournal.Review.Unrecognized;
    }

    // On the model's second pass a cutaway can still tag what is completely
    // concealed. Never infer a new binding or touch an ambiguous/visible cast.
    internal static SongClipMontageShot ResolveConcealed(SongClipMontageShot shot, SongClipReferenceRole[]? roles)
    {
        if (shot.PerformerVisible || shot.ReferenceIndices.Length != 0 || roles is not { Length: > 0 }) return shot;
        var hidden = Concealed.Match(shot.Prompt).Groups["hidden"];
        if (!hidden.Success || Reveal.IsMatch(shot.Prompt)) return shot;
        foreach (Match marker in SongClipSubjectVariants.Markers().Matches(shot.Prompt))
            if (marker.Index < hidden.Index || marker.Index + marker.Length > hidden.Index + hidden.Length
                || !roles.Any(role => role.Index == SongClipSubjectVariants.SourceIndex(marker))) return shot;
        return shot with { Prompt = shot.Prompt[..hidden.Index] + "everything" + shot.Prompt[(hidden.Index + hidden.Length)..] };
    }

    // Keep an actual closing quote when the model started looping just after a quoted caption.
    internal static string WithoutQuoteTail(string text) => WithoutQuoteTail(text, QuoteRun.Match(text));

    private static string WithoutQuoteTail(string text, Match run)
    {
        if (!run.Success || run.Index + run.Length != text.Length) return text;
        var prefix = text[..run.Index].TrimEnd();
        return text[run.Index] switch
        {
            '"' when prefix.Count(c => c == '"') % 2 == 1 => prefix + '"',
            '»' when prefix.LastIndexOf('«') > prefix.LastIndexOf('»') => prefix + '»',
            '”' when prefix.LastIndexOf('“') > prefix.LastIndexOf('”') => prefix + '”',
            _ => prefix
        };
    }

    internal static string CheckQuotes(string text)
    {
        var run = QuoteRun.Match(text);
        if (!run.Success) return text;
        var prose = WithoutQuoteTail(text, run);
        if (prose != text && prose.Length >= 20) return prose;
        var error = new InvalidDataException(SongClipMontageProtocol.InvalidReply);
        error.Data[SongClipPlannerRecovery.RepairInstruction] =
            "Write a complete visual description of at least 20 characters. End each sentence normally. Do not pad the text with quotation marks.";
        throw error;
    }

    // Keep the hashed checkpoint and original revision intact. A replay must not destroy
    // edits, an undo stack, translated text, or a pending change to the user's draft.
    internal static void RecoverTail(SongClipSceneHistory history, string original)
    {
        if (history is not { Position: 0, PendingRussian: null, Revisions: [var initial] }
            || initial is not { Model: not null, RequestId: null, RussianText: null, ChineseText: null, Bindings: null }
            || initial.Text != original) return;
        var clean = WithoutQuoteTail(original);
        if (clean != original && clean.Length >= 20)
            history.Add(initial with { Text = clean });
    }

    // A heading may echo the current key. In a single field a numbered list of paragraphs
    // sometimes follows the first sentence. It cannot create extra timing boundaries.
    // Leave all ambiguous labels in place so the existing cue check requests a new draft.
    internal static string Phase(string text, int phase, int count)
    {
        var prose = CheckQuotes(text.Trim());
        var next = 2;
        return Heading.Replace(prose, match =>
        {
            if (!int.TryParse(match.Groups["number"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                return match.Value;
            if (match.Index == 0) return number == phase + 1 ? "" : match.Value;
            if (count != 1 || number != next) return match.Value;
            var before = prose.AsSpan(0, match.Index).TrimEnd();
            if (before.IsEmpty || !".!?…".Contains(before[^1])) return match.Value;
            next++;
            return "";
        });
    }
}
