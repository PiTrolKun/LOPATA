using System.IO;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed record SongClipScoreChange(int Scene, string Reason, SongClipMontageShot Before,
    SongClipMontageShot After, string Evidence, string Group);

// This pass runs exactly once on a newly generated, structurally valid draft.
// Edits, rollback and H3 never run this pass on the user's version.
internal static class SongClipScoreReview
{
    private const string Key = "SongClip.Screenwriter.Score";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Uncertain = new(
        @"\b(no|not|never|without|another|other|second|new|different|change\w*|turn\w*|becom\w*|flashback|dream|memory|used to|instead|again|appear\w*|seem\w*|reflect\w*|looks?|light\w*|shadow\w*|like|as if)\b", Options);
    private static readonly Regex Hidden = new(
        @"(?:<Subject \d+>|\b(?:the )?(?:performer|singer)) (?:is |remains )?(?:absent|not visible|out of frame|off[- ]screen|nowhere in (?:the )?frame)\b", Options);

    // On the last draft attempt, reconcile an explicit sighting with the chosen
    // performer photo. A tag alone (e.g. a prop, voice or double) proves nothing.
    private static readonly Regex VisibleFigure = new(
        @"^\s+(?:(?:is|remains|becomes)\s+(?:(?:barely|clearly|still|just)\s+)?visible\b|" +
        @"(?:appears|is seen|is visible)\s+(?:only\s+)?as\s+(?:a\s+)?(?:(?:tiny|small|distant|barely|visible|faint|silhouetted)[,\s]+){0,5}(?:figure|silhouette|speck)\b)", Options);
    private static readonly Regex UnclearPresence = new(
        @"\b(no|not|never|without|absent|unseen|invisible|out of (?:the )?frame|off[- ]?(?:screen|camera)|voice[- ]?over|if|instead|only heard|resembling|reflection|portrait|photo|picture)\b", Options);

    internal static SongClipMontageShot ResolveVisibility(SongClipMontageShot shot, SongClipReferenceRole[]? roles)
    {
        if (shot.PerformerVisible || roles is null || string.IsNullOrWhiteSpace(shot.Prompt)
            || shot.ReferenceIndices.Length == 0 || UnclearPresence.IsMatch(shot.Prompt)) return shot;
        var selected = roles.Where(r => r.Kind == "performer" && shot.ReferenceIndices.Contains(r.Index)).ToArray();
        if (selected.Length != 1) return shot;
        var mentions = SongClipSubjectVariants.Markers().Matches(shot.Prompt)
            .Where(m => SongClipSubjectVariants.SourceIndex(m) == selected[0].Index).ToArray();
        if (mentions.Length != 1 || mentions[0].Groups[2].Success ||
            !VisibleFigure.IsMatch(shot.Prompt.AsSpan(mentions[0].Index + mentions[0].Length))) return shot;
        return shot with { PerformerVisible = true };
    }

    internal static SongClipMontagePlan Apply(SongClipMontagePlan draft, SongClipScoreContext score,
        SongClipAttempt attempt, SongClipMontageSlot slot)
    {
        var shot = draft.Shots.Single();
        var edits = new List<SongClipScoreChange>();
        void Record(string reason, string evidence, string group, string text)
        {
            var next = shot with { Prompt = text };
            edits.Add(new(shot.Index, Key + reason, shot, next, evidence, group));
            shot = next;
        }
        var source = SongClipVisualProtocol.Source(attempt);
        var voice = SongClipVocalDirection.For(source, slot);
        if (shot.PerformerVisible && Hidden.Match(shot.Prompt) is { Success: true } absent)
        {
            // Voice-over, several singers and partial views cannot safely decide a binding.
            Record("Visibility", absent.Value, "visibility-" + shot.Index, shot.Prompt);
        }
        else if (shot.PerformerVisible && voice.Instrumental)
        {
            var silent = voice.CheckScoreDraft(shot.Index, shot.Prompt, retry: true);
            if (silent != shot.Prompt)
            {
                var gap = source.Timings.Count(cue => cue.EndSeconds <= slot.StartSeconds);
                Record("Instrumental", FormattableString.Invariant($"{slot.StartSeconds:0.000} – {slot.EndSeconds:0.000} s"),
                    "instrumental-" + gap, silent);
            }
        }

        // Only a literal, unambiguous assertion about the same named object can be changed.
        // Require independent support in both the completed event and this shot's direction.
        foreach (var fact in score.State)
        {
            var entity = fact.Entity.Replace('_', ' ').Trim();
            var value = fact.Value.Trim().ToLowerInvariant();
            if (!Regex.IsMatch(entity, @"^[A-Za-z]+(?: [A-Za-z]+){0,3}$") ||
                score.Phases.Any(p => !p.Completes || p.Changes.Any(d =>
                    string.Equals(d.Entity, fact.Entity, StringComparison.OrdinalIgnoreCase)))) continue;
            var options = Alternatives(fact.Property.Trim().ToLowerInvariant(), value);
            if (options is null) continue;
            var name = Regex.Escape(entity);
            var statement = new Regex($@"\b(?:{name}\s+(?:is|stays|remains|are)\s+(?<value>{options})|(?<value>{options})\s+{name})\b", Options);
            var match = statement.Match(shot.Prompt);
            if (!match.Success || match.NextMatch().Success || Regex.Matches(shot.Prompt, $@"\b{name}\b", Options).Count != 1) continue;
            var wrong = match.Groups["value"];
            if (wrong.Value.Equals(value, StringComparison.OrdinalIgnoreCase) ||
                value is "grey" or "gray" && wrong.Value.ToLowerInvariant() is "grey" or "gray") continue;
            var group = SongClipMontageProtocol.Hash(new { fact.AtFrame, fact.Entity, fact.Property, fact.Value });
            bool Supports(string expr) => !Uncertain.IsMatch(expr) &&
                statement.Match(expr) is { Success: true } m && !m.NextMatch().Success &&
                m.Groups["value"].Value.Equals(value, StringComparison.OrdinalIgnoreCase);
            var current = string.Join(" ", score.Phases.Select(p => p.Action + " " + p.Result));
            if (Uncertain.IsMatch(shot.Prompt) || !Supports(fact.Outcome) || !Supports(current)
                || statement.Matches(attempt.Settings.Prompt ?? "").Any(m =>
                    !m.Groups["value"].Value.Equals(value, StringComparison.OrdinalIgnoreCase)))
            {
                Record("CheckState", match.Value, "check-" + group, shot.Prompt);
                continue;
            }
            var corrected = char.IsUpper(wrong.Value[0]) ? char.ToUpperInvariant(value[0]) + value[1..] : value;
            Record("State", FormattableString.Invariant($"#{fact.Source} · {fact.AtFrame / 24d:0.000} s · {fact.Outcome}"),
                group, shot.Prompt.Remove(wrong.Index, wrong.Length).Insert(wrong.Index, corrected));
        }
        return edits.Count == 0 ? draft : draft with { Shots = [shot], ScoreChanges = edits.ToArray() };
    }

    private static string? Alternatives(string property, string value)
    {
        const string colors = "red|orange|yellow|green|blue|violet|purple|pink|brown|black|white|grey|gray";
        if (property is "color" or "colour" && colors.Split('|').Contains(value))
            return colors;
        if (property is "state" or "condition" or "status" or "position")
            return value switch { "open" or "closed" => "open|closed", "broken" or "intact" => "broken|intact",
                "empty" or "full" => "empty|full", "wet" or "dry" => "wet|dry", _ => null };
        return null;
    }

    internal static SongClipMontagePlan Resume(SongClipMontagePlan stored, SongClipMontagePlan validated, bool enabled)
    {
        if (stored.ScoreChanges is null) return validated;
        if (!enabled || stored.ScoreChanges.Any(edit => edit is null))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        foreach (var scene in stored.ScoreChanges.GroupBy(edit => edit.Scene))
        {
            var end = validated.Shots.SingleOrDefault(shot => shot.Index == scene.Key);
            if (end is null) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            foreach (var edit in scene.Reverse())
            {
                if (edit.Before?.Index != scene.Key || edit.After is null || string.IsNullOrWhiteSpace(edit.Group)
                    || string.IsNullOrWhiteSpace(edit.Reason) || edit.Evidence is null ||
                    SongClipMontageProtocol.Hash(end) != SongClipMontageProtocol.Hash(edit.After) ||
                    SongClipMontageProtocol.Hash(end with { Prompt = edit.Before.Prompt }) != SongClipMontageProtocol.Hash(edit.Before))
                    throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                end = edit.Before;
            }
        }
        return validated with { ScoreChanges = stored.ScoreChanges };
    }
}
