namespace AIHub.Services.SongClip;

internal static class LightProRevisit
{
    internal static void Propose(LightCard card, string[] ids) =>
        card.ProposedParts = card.Parts.ToHashSet().SetEquals(ids) ? null : ids;

    internal static void Cancel(LightProMaterials materials, LightCard card)
    {
        card.ProposedParts = null;
        if (card.Empty) materials.Cards.Remove(card);
    }

    internal static void Go(LightProDraft draft, int step)
    {
        if (step >= 6) draft.MaterialReturnStep = 0;
        draft.Step = step;
    }

    // Keep the original field names and order so completed drafts can reuse their summaries.
    internal static string MaterialKey(SongClipProject project, bool russian) =>
        SongClipMontageProtocol.Hash(new { project.LightPro!.SongHash, project.Lyrics, project.Timings, project.LightPro.Materials, LightRussian = russian });

    internal static bool CanReturnToLaunch(SongClipProject project)
    {
        var draft = project.LightPro!;
        if (draft.Step is not (4 or 5) || draft.MaterialReturnStep != 0 || draft.Pending.Length != 0 ||
            draft.DetailCheck is { Questions.Length: > 0 } or { Key.Length: 0 } || draft.NeedsRecap ||
            draft.Materials.Cards.Any(c => c.ProposedParts != null) ||
            draft.InputSnapshot is not { LightPro: true } input || draft.Production.Script == null ||
            draft.ApprovedVersion == 0 || !draft.StoryChecked || draft.Conflict.Length != 0 ||
            draft.Warnings.Any(x => !x.Accepted) || draft.Production.Issues.Any(x => !x.Accepted) ||
            !SongClipReferences.Same(input.References, project.References) ||
            input.Song != project.Song || input.Lyrics != project.Lyrics || input.Timings != project.Timings ||
            input.Settings.Prompt != draft.Intent || input.Settings.Deno != project.UltraSettings) return false;
        // A stored plan is not consent to render. Only offer the shortcut after a previous approval.
        return draft.History.LastOrDefault(x => x.Version == draft.Version &&
            x.Kind is "verified" or "scenes.approved" or "scene.revised" or "scene.exception") is { } last &&
            (last.Kind == "scenes.approved" || last.Kind == "verified" && last.Text == input.Id);
    }
}
