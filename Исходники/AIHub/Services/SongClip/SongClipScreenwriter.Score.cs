using System.IO;

namespace AIHub.Services.SongClip;

// The journal records two complete shots. Only the changed fields (and the actual
// span within the prompt) belong to a correction. Everything else belongs to the editor.
internal static class SongClipScoreEdits
{
    internal static bool LinksChanged(this SongClipScoreChange edit) =>
        edit.Before.PerformerVisible != edit.After.PerformerVisible ||
        !edit.Before.ReferenceIndices.SequenceEqual(edit.After.ReferenceIndices);

    internal static bool Corrected(this SongClipScoreChange edit) =>
        edit.Before.Prompt != edit.After.Prompt || edit.LinksChanged();

    internal readonly record struct Span(int Start, string Before, string After)
    {
        public int End => Start + After.Length;
    }

    internal static Span Fragment(this SongClipScoreChange edit)
    {
        var before = edit.Before.Prompt;
        var after = edit.After.Prompt;
        if (before == after)
        {
            var match = string.IsNullOrWhiteSpace(edit.Evidence) ? -1 : after.IndexOf(edit.Evidence, StringComparison.Ordinal);
            return match < 0 ? new(0, "", "") : new(match, edit.Evidence, edit.Evidence);
        }
        var start = 0;
        var suffix = 0;
        var shorter = Math.Min(before.Length, after.Length);
        while (start < shorter && before[start] == after[start]) start++;
        while (suffix < shorter - start && before[^(suffix + 1)] == after[^(suffix + 1)]) suffix++;
        // Keep a complete word when only some letters were replaced.
        while (InsideWord(before, start) || InsideWord(after, start)) start--;
        while (InsideWord(before, before.Length - suffix) || InsideWord(after, after.Length - suffix)) suffix--;
        return new(start, before[start..^suffix], after[start..^suffix]);
    }

    private static bool InsideWord(string text, int at) => at > 0 && at < text.Length &&
        (char.IsLowSurrogate(text[at]) || char.IsLetterOrDigit(text[at - 1]) && char.IsLetterOrDigit(text[at]));

    // Never use an unrelated occurrence of the same word as the undo target.
    // On both sides of a deletion there must still be a recognisable boundary.
    internal static int Locate(this SongClipScoreChange edit, string current)
    {
        var span = edit.Fragment();
        var original = edit.After.Prompt;
        if (current == original) return span.Start;
        var left = original[..span.Start];
        var right = original[span.End..];
        bool Matches(int at) => at >= 0 && at + span.After.Length <= current.Length
            && current.AsSpan(at, span.After.Length).SequenceEqual(span.After)
            && !InsideWord(current, at) && !InsideWord(current, at + span.After.Length);
        var fromRight = current.Length - right.Length - span.After.Length;
        var prefixMatches = current.StartsWith(left, StringComparison.Ordinal) && Matches(span.Start);
        var suffixMatches = current.EndsWith(right, StringComparison.Ordinal) && Matches(fromRight);
        if (span.After.Length > 0)
        {
            if (prefixMatches && suffixMatches && fromRight != span.Start) return -1;
            if (prefixMatches) return span.Start;
            if (suffixMatches) return fromRight;
        }
        // Both flanks may have independent edits. Require a single exact local anchor.
        var l = left[Math.Max(0, left.Length - 12)..];
        var r = right[..Math.Min(12, right.Length)];
        var needle = l + span.After + r;
        if (needle.Length == 0) return -1;
        var pos = current.IndexOf(needle, StringComparison.Ordinal);
        if (pos >= 0 && current.IndexOf(needle, pos + 1, StringComparison.Ordinal) < 0 &&
            (l.Length > 0 || pos == 0) && (r.Length > 0 || pos + needle.Length == current.Length) &&
            Matches(pos + l.Length)) return pos + l.Length;
        // Independent edits on both sides, e.g. a different action and a new ending.
        // A single, still anchored word can be restored. Ambiguity always blocks undo.
        if (span.After.Length == 0) return -1;
        var only = current.IndexOf(span.After, StringComparison.Ordinal);
        if (!Matches(only) || current.IndexOf(span.After, only + 1, StringComparison.Ordinal) >= 0 ||
            original.IndexOf(span.After, StringComparison.Ordinal) != span.Start ||
            original.IndexOf(span.After, span.End, StringComparison.Ordinal) >= 0) return -1;
        return (l.Length >= 8 && current[..only].EndsWith(l, StringComparison.Ordinal)) ||
            (r.Length >= 8 && current[(only + span.After.Length)..].StartsWith(r, StringComparison.Ordinal)) ? only : -1;
    }

    internal static SongClipMontageShot? Restore(this SongClipScoreChange edit, SongClipMontageShot shot)
    {
        if (edit.Before.Prompt != edit.After.Prompt)
        {
            var at = edit.Locate(shot.Prompt);
            if (at < 0) return null;
            var span = edit.Fragment();
            shot = shot with { Prompt = shot.Prompt.Remove(at, span.After.Length).Insert(at, span.Before) };
        }
        if (edit.Before.PerformerVisible != edit.After.PerformerVisible)
        {
            if (shot.PerformerVisible != edit.After.PerformerVisible) return null;
            shot = shot with { PerformerVisible = edit.Before.PerformerVisible };
        }
        var before = edit.Before.ReferenceIndices;
        var after = edit.After.ReferenceIndices;
        if (!before.SequenceEqual(after))
        {
            var current = shot.ReferenceIndices;
            if (after.Except(before).Except(current).Any() || before.Except(after).Intersect(current).Any()) return null;
            shot = shot with { ReferenceIndices = current.SequenceEqual(after) ? before :
                current.Except(after.Except(before)).Union(before.Except(after)).Order().ToArray() };
        }
        return shot;
    }
}

internal sealed partial class SongClipScreenwriter
{
    private void ValidateScoreJournal(SongClipScriptVersion version)
    {
        if (version.ScoreChanges is null) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        foreach (var edit in version.ScoreChanges)
        {
            if (!Attempt.NewDirection || edit is null || edit.Scene < 1 || edit.Scene > version.Scenes.Count ||
                edit.Before is null || edit.After is null || edit.Before.Index != edit.Scene || edit.After.Index != edit.Scene ||
                edit.Before.StartSeconds != edit.After.StartSeconds || edit.Before.DurationSeconds != edit.After.DurationSeconds ||
                string.IsNullOrWhiteSpace(edit.Before.Prompt) || string.IsNullOrWhiteSpace(edit.After.Prompt) ||
                edit.Before.ReferenceIndices is null || edit.After.ReferenceIndices is null ||
                string.IsNullOrWhiteSpace(edit.Group) || string.IsNullOrWhiteSpace(edit.Reason) || edit.Evidence is null)
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        }
    }

    internal SongClipScriptVersion UndoScoreGroup(SongClipScriptVersion version, string group)
    {
        var analysis = SelectedAnalysis(version);
        if (!Attempt.NewDirection || !version.HasCompletePlan(analysis) ||
            version.Scenes.Any(scene => scene.PendingRussian is not null))
            throw new InvalidOperationException("SongClip.PlanNotReady");
        ValidateScoreJournal(version);
        var affected = version.ScoreChanges.Where(edit => edit.Group == group && edit.Corrected()).ToArray();
        if (affected.Length == 0) throw new InvalidOperationException("SongClip.Screenwriter.ScoreConflict");
        var restored = new SongClipScriptVersion
        {
            Model = version.Model, Reasoning = version.Reasoning, Complete = true,
            PlanningSettings = version.PlanningSettings, BasePlan = version.BasePlan,
            Timing = version.Timing, MergedLayout = version.MergedLayout,
            Scenes = version.Scenes.Select(CopyHistory).ToList(),
            ScoreChanges = version.ScoreChanges.Where(edit => edit.Group != group || !edit.Corrected()).ToList()
        };
        foreach (var scene in affected.GroupBy(edit => edit.Scene))
        {
            var original = version.CurrentShot(scene.Key);
            var shot = original;
            foreach (var edit in scene.Reverse())
                shot = edit.Restore(shot) ?? throw new InvalidOperationException("SongClip.Screenwriter.ScoreConflict");

            var history = version.Scenes[scene.Key - 1];
            var revision = history.Current;
            if (shot.Prompt != original.Prompt)
                revision = revision with { Text = shot.Prompt, RussianText = null, RussianModel = null,
                    RelatedRussianModels = null, ChineseText = null, RequestId = null };
            if (shot.PerformerVisible != original.PerformerVisible || !shot.ReferenceIndices.SequenceEqual(original.ReferenceIndices))
                revision = revision with { Bindings = new(shot.ReferenceIndices, shot.PerformerVisible) };
            // Keep the entire earlier history on the previous global version.
            // A scene arrow must not redo just one member of a multi-scene correction.
            restored.Scenes[scene.Key - 1] = new() { Revisions = [revision], TurboOverride = history.TurboOverride };
        }

        // Re-run the same final checks as Start, including any independently edited neighbours.
        _ = Approve(restored);
        var state = State!;
        var previous = state.Selection;
        state.Versions.Insert(previous + 1, restored);
        state.Selection++;
        try { Save(); }
        catch
        {
            state.Selection = previous;
            state.Versions.RemoveAt(previous + 1);
            throw;
        }
        return restored;
    }
}
