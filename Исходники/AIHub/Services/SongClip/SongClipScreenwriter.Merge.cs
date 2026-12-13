using System.IO;

namespace AIHub.Services.SongClip;

internal enum SongClipMergeDescription { First, Second, Both }

internal sealed partial class SongClipScreenwriter
{
    internal SongClipScriptVersion MergePrevious(SongClipScriptVersion version, int secondScene, SongClipMergeDescription description)
    {
        var source = SelectedAnalysis(version);
        if (!version.HasCompletePlan(source) || version.Scenes.Any(scene => scene.PendingRussian is not null)
            || !Enum.IsDefined(description)) throw InvalidTiming();

        var before = version.Slots(source);
        var slots = SongClipSceneTiming.MergePair(source, before, secondScene);
        var joined = slots.Length < before.Length;
        var firstOffset = secondScene - 2;
        var plan = CurrentPlan(version);
        var first = plan.Shots[firstOffset];
        var second = plan.Shots[firstOffset + 1];
        var template = description == SongClipMergeDescription.Second ? second : first;
        var firstHistory = version.Scenes[firstOffset];
        var secondHistory = version.Scenes[firstOffset + 1];
        var history = description == SongClipMergeDescription.Second ? secondHistory : firstHistory;
        var revision = description == SongClipMergeDescription.Both
            ? JoinDescriptions(firstHistory.Current, secondHistory.Current) : history.Current;
        var references = description == SongClipMergeDescription.Both
            ? first.ReferenceIndices.Union(second.ReferenceIndices).Order().ToArray() : template.ReferenceIndices;
        if (references.Length + (joined ? 0 : 1) > SongClipReferences.MaximumCount)
            throw new InvalidDataException("SongClip.Screenwriter.MergeReferenceLimit");

        var newShot = template with
        {
            Prompt = revision.Text,
            LyricAnchors = first.LyricAnchors.Union(second.LyricAnchors).ToArray(),
            Transition = first.Transition,
            PerformerVisible = description == SongClipMergeDescription.Both
                ? first.PerformerVisible || second.PerformerVisible : template.PerformerVisible,
            ReferenceIndices = references,
            SceneAcceleration = null
        };
        SongClipMontageShot[] replacement = joined ? [newShot] : [newShot, newShot with { Transition = "continue" }];
        SongClipMontageShot[] shots = [.. plan.Shots.Take(firstOffset), .. replacement, .. plan.Shots.Skip(secondScene)];
        for (var index = 0; index < shots.Length; index++)
        {
            var shot = shots[index];
            var slot = slots[index];
            var transition = shot.Transition;
            if (transition != "fresh" && (index == 0 || !CanContinue(shots[index - 1], shot)))
                transition = "fresh";
            shots[index] = shot with { Index = slot.Index, StartSeconds = slot.StartSeconds,
                DurationSeconds = slot.DurationSeconds, Transition = transition };
        }

        var analysis = source with { Slots = slots };
        SongClipSceneTiming.Validate(analysis);
        var changed = plan with { Shots = shots, InputHash = SongClipMontageProtocol.InputHash(Attempt, analysis) };
        changed = SongClipMontageProtocol.RefreshTimedAnchors(changed, Lyrics, slots);
        changed = SongClipMontageProtocol.Validate(changed, Attempt, analysis, allowEditedPrompts: true, englishPrompts: true);

        var review = version.UnreviewedTiming.Select(index => joined && index >= secondScene ? index - 1 : index)
            .Distinct().Order().ToArray();
        SongClipSceneHistory[] edited = joined ? [MakeHistory()] : [MakeHistory(), MakeHistory()];
        var merged = new SongClipScriptVersion
        {
            Model = version.Model,
            Reasoning = version.Reasoning,
            BasePlan = changed,
            Complete = true,
            MergedLayout = new(slots, review),
            Scenes = [.. version.Scenes.Take(firstOffset).Select(CopyHistory), .. edited,
                .. version.Scenes.Skip(secondScene).Select(CopyHistory)]
        };

        var state = State!;
        var previous = state.Selection;
        state.Versions.Insert(previous + 1, merged);
        state.Selection++;
        try { Save(); }
        catch
        {
            state.Selection = previous;
            state.Versions.RemoveAt(previous + 1);
            throw;
        }
        return merged;

        SongClipSceneHistory MakeHistory() => description == SongClipMergeDescription.Both
            ? new() { Revisions = [revision], TurboOverride = firstHistory.TurboOverride == secondHistory.TurboOverride
                ? firstHistory.TurboOverride : null }
            : CopyHistory(history);
    }

    private static bool CanContinue(SongClipMontageShot previous, SongClipMontageShot next) =>
        previous.PerformerVisible == next.PerformerVisible && previous.ReferenceIndices.SequenceEqual(next.ReferenceIndices)
        && next.ReferenceIndices.Length < SongClipReferences.MaximumCount;

    private static SongClipSceneHistory CopyHistory(SongClipSceneHistory history) =>
        new() { Revisions = [.. history.Revisions], Position = history.Position, TurboOverride = history.TurboOverride };

    private static SongClipSceneRevision JoinDescriptions(SongClipSceneRevision first, SongClipSceneRevision second)
    {
        var english = Join(first.Text, second.Text, "Then the action continues.");
        var russian = first.RussianText is { Length: > 0 } a && second.RussianText is { Length: > 0 } b
            ? Join(a, b, "Затем действие продолжается.") : null;
        var chinese = first.ChineseText is { Length: > 0 } c && second.ChineseText is { Length: > 0 } d
            ? Join(c, d, "随后，动作继续。") : null;
        if (english.Length > 6000 || russian?.Length > 6000 || chinese?.Length > 6000)
            throw new InvalidDataException("SongClip.Screenwriter.MergeDescriptionLimit");

        var models = first.EnglishModels.Union(second.EnglishModels).ToArray();
        var russianModel = russian is not null && first.RussianModel is not null && second.RussianModel is not null
            ? first.RussianModel : null;
        var russianModels = russian is not null
            ? first.RussianModels.Union(second.RussianModels).Where(model => model != russianModel).ToArray() : [];
        return new(english, models.FirstOrDefault())
        {
            ChineseText = chinese,
            RussianText = russian,
            RussianModel = russianModel,
            RelatedModels = models.Length > 1 ? models[1..] : null,
            RelatedRussianModels = russianModels.Length > 0 ? russianModels : null
        };

        static string Join(string a, string b, string continuation) => a.Trim() == b.Trim()
            ? a.Trim() : string.Join("\n\n", a.Trim(), continuation, b.Trim());
    }
}
