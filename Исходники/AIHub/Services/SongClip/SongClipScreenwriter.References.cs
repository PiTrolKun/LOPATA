using System.IO;

namespace AIHub.Services.SongClip;

internal sealed record SongClipReferenceIssue(string Key, int Scene, string Pictures = "", string Marker = "")
{
    public int[] Selected { get; init; } = [];
    public int[] Mentioned { get; init; } = [];
    public int[] Available { get; init; } = [];
    public int[] Performers { get; init; } = [];
    public bool PerformerVisible { get; init; }
    public string? Transition { get; init; }

    internal SongClipReferenceIssue Describe(SongClipMontageShot shot, SongClipReferenceRole[] roles) => this with
    {
        Selected = shot.ReferenceIndices,
        Mentioned = SongClipSubjectVariants.Markers().Matches(shot.Prompt).Select(SongClipSubjectVariants.SourceIndex).Distinct().ToArray(),
        Available = roles.Select(r => r.Index).ToArray(),
        Performers = roles.Where(r => r.Kind == "performer").Select(r => r.Index).ToArray(),
        PerformerVisible = shot.PerformerVisible,
        Transition = shot.Transition
    };
}
internal sealed record SongClipSceneBindings(int[] ReferenceIndices, bool PerformerVisible);

internal sealed partial class SongClipScreenwriter
{
    internal bool CanManageReferences(SongClipScriptVersion version)
    {
        if (State is not { } state || state.Selected != version || version.BasePlan is not { } plan) return false;
        if (version.Complete) return version.HasCompletePlan(state.Analysis);
        // Only accepted scenes have a history. Bindings live in that history, so a replay
        // can extend the original base plan without replacing the user's selection.
        var count = version.Scenes.Count;
        return !version.HasAdjustedLayout && count > 0 && count <= state.Analysis.Slots.Length
            && plan.Shots.Length == count && plan.Shots.Select((shot, i) => shot.Index == i + 1).All(valid => valid);
    }

    internal bool SaveSceneReferences(SongClipScriptVersion version, int scene, int[] selected, bool performerVisible,
        string? draft = null)
    {
        if (!CanManageReferences(version) || scene < 1 || scene > version.Scenes.Count)
            throw new InvalidOperationException("SongClip.PlanNotReady");
        var roles = version.BasePlan!.ReferenceRoles;
        SongClipReferenceBrief.Validate(roles, Attempt);
        if (selected.Length > SongClipReferences.MaximumCount)
            throw new InvalidDataException("SongClip.Screenwriter.ReferenceLimit");
        var original = version.CurrentShot(scene);
        var previous = version.Scenes[scene - 1];
        var changed = original with { ReferenceIndices = selected.Order().ToArray(),
            PerformerVisible = performerVisible, Transition = "fresh" };

        // A text draft can be discarded. The committed text must remain valid in that case, too.
        SongClipMontageProtocol.ValidateReferences(changed, roles, allowVariants: true);
        CheckStaging(version, changed);
        foreach (var text in new[] { draft, previous.PendingRussian }.OfType<string>().Distinct())
            SongClipMontageProtocol.ValidateReferences(changed with { Prompt = text }, roles, allowVariants: true);
        EnsurePerformerRemains(version, scene, performerVisible);
        if (original.PerformerVisible == performerVisible && original.ReferenceIndices.SequenceEqual(changed.ReferenceIndices))
            return false;

        // A merge can rebase the history onto a new shot. Record the original
        // selection explicitly so undo still brings back the right pictures.
        var before = new SongClipSceneBindings(original.ReferenceIndices, original.PerformerVisible);
        var next = new SongClipSceneHistory
        {
            Revisions = previous.Revisions.Select(r => r.Bindings is null ? r with { Bindings = before } : r).ToList(),
            Position = previous.Position, TurboOverride = previous.TurboOverride, PendingRussian = previous.PendingRussian
        };
        next.Add(previous.Current with { Bindings = new(changed.ReferenceIndices, performerVisible) });
        version.Scenes[scene - 1] = next;
        try { Save(); }
        catch { version.Scenes[scene - 1] = previous; throw; }
        History(version)?.Revision(SongClipWriterJournal.Action.SaveReferences, version, scene, previous.Position);
        return true;
    }

    private static void EnsurePerformerRemains(SongClipScriptVersion version, int scene, bool visible)
    {
        if (!visible && (version.Complete || version.CurrentShot(scene).PerformerVisible)
            && version.BasePlan?.ReferenceRoles?.Any(r => r.Kind == "performer") == true &&
            !Enumerable.Range(1, version.Scenes.Count).Any(i => i != scene && version.CurrentShot(i).PerformerVisible))
            throw new InvalidDataException("SongClip.Screenwriter.LastPerformer");
    }

    internal int? MoveSceneRevision(SongClipScriptVersion version, int scene, int delta)
    {
        var history = version.Scenes[scene - 1];
        var prior = history.Position;
        var next = prior + delta;
        if (next < 0 || next >= history.Revisions.Count || history.PendingRussian is not null) return null;

        // Other scenes may have changed since this selection was originally saved.
        if (history.Revisions[next].Bindings is { } target)
            EnsurePerformerRemains(version, scene, target.PerformerVisible);
        history.Position = next;
        try { Save(); }
        catch { history.Position = prior; throw; }
        History(version)?.Revision(delta < 0 ? SongClipWriterJournal.Action.Undo : SongClipWriterJournal.Action.Redo, version, scene, prior);
        return next;
    }

    private void ValidateSavedBindings(SongClipScriptVersion version)
    {
        if (!version.Scenes.Any(scene => scene.Revisions.Any(r => r.Bindings is not null))) return;
        if (version.BasePlan is not { } plan || plan.Shots.Length != version.Scenes.Count)
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        SongClipReferenceBrief.Validate(plan.ReferenceRoles, Attempt);
        for (var i = 0; i < version.Scenes.Count; i++)
        {
            var history = version.Scenes[i];
            if (history.Position < 0 || history.Position >= history.Revisions.Count)
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            foreach (var revision in history.Revisions)
            {
                if (revision.Bindings is not { } links) continue;
                if (links.ReferenceIndices is null) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                SongClipMontageProtocol.ValidateReferences(plan.Shots[i] with { Prompt = revision.Text,
                    ReferenceIndices = links.ReferenceIndices, PerformerVisible = links.PerformerVisible, Transition = "fresh" },
                    plan.ReferenceRoles, allowVariants: true, legacySaved: true);
            }
        }
    }
}
