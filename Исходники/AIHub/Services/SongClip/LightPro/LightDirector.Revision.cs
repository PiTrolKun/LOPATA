using System.IO;
using System.Text.Json;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // An opening correction takes effect at this cut, never at the earlier action that
    // established the fact. A later outcome on the same property supersedes it.
    internal static SongClipScoreContext WithOpeningChanges(LightProduction state, SongClipMontageSlot slot,
        SongClipScoreContext context)
    {
        if (state.Openings.Length == 0) return context;
        var slots = state.Board!.Analysis.Slots;
        var facts = context.State.ToArray();
        foreach (var opening in state.Openings.Where(o => o.Index <= slot.Index).OrderBy(o => o.Index))
        {
            if (opening.Index < 1 || opening.Index > slots.Length) throw Mismatch();
            var at = Board.Snap(slots[opening.Index - 1].StartSeconds);
            int i = Array.FindIndex(facts, f => (f.Entity.Trim().ToLowerInvariant(), f.Property.Trim().ToLowerInvariant())
                == opening.Change.Key);
            if (i >= 0 && facts[i].AtFrame <= at)
                facts[i] = facts[i] with { Value = opening.Change.Value, AtFrame = at, Outcome = "" };
        }
        return context with { State = facts };
    }

    private sealed record Edit(string Scope, int Fact = 0, string Value = "");
    private async Task<Edit> EditTargetAsync(LightProduction original, Frame frame, string change, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(change)) return new("shot");
        var index = frame.Slot.Index;
        var issue = original.Issues.FirstOrDefault(x => !x.Accepted && x.Index == index && x.Proposal == change);
        var scope = LightRevisionPolicy.Scope(change, issue?.Scope ?? "");
        if (scope is "requirements" or "structure") return new(scope);
        var scene = original.Scenes[index - 1];
        if (issue?.Repair is { } plan && LightRevisionPolicy.Ready(scene, issue))
        {
            if (plan.Scope == "opening" && plan.Fact > frame.Context.State.Length) throw Mismatch();
            return new(plan.Scope, plan.Fact, plan.Value);
        }
        return await IdentifyAsync(original, frame, scene, change, scope, token);
    }

    private async Task<Edit> IdentifyAsync(LightProduction original, Frame frame, LightScene current,
        string change, string scope, CancellationToken token)
    {
        if (scope is "requirements" or "structure") return new(scope);
        var facts = frame.Context.State;
        var (edit, _) = await Ask("""
            Identify the target of this one correction. Classify requests to edit an author's card or its
            required event/result field as requirements. Merging, splitting, adding, inserting an intermediate
            shot between cuts, deleting or retiming shots is structure. Do not trust a conflicting suggestedScope.
            Adding a detail to this shot or a camera angle inside its boundaries is local.
            When the request combines a changed interaction or object AND a view, use shot.
            Use camera for framing, camera path, angle or focus only. Use cast ONLY for an explicit change of
            visible identities. Use opening to correct one inherited property at the START of this shot.
            For opening select the exact fact number, and supply just its new value in English without labels.
            For all other requests use fact 0 and value "". An action or its result within this shot is shot.
            Do not reclassify a requested change to the opening as a similar change to the end of the shot.
            """, Encode(new
            {
                correction = change, suggestedScope = scope, current,
                opening = facts.Select((f, i) => new { fact = i + 1, f.Entity, f.Property, f.Value }),
                pictures = original.Roles.Where(p => frame.Photos.Contains(p.Index))
            }), Obj(("scope", Choice("shot", "camera", "cast", "opening", "structure", "requirements")),
                ("fact", Number(0, facts.Length)), ("value", Text(0, 96))), 210, LightRules.EditScope, raw =>
            {
                var value = Read<Edit>(raw);
                if (value.Scope is not ("shot" or "camera" or "cast" or "opening" or "structure" or "requirements"))
                    throw Invalid();
                if (value.Scope == "opening")
                {
                    if (value.Fact < 1 || value.Fact > facts.Length || !EnglishText(value.Value)) throw Invalid();
                    SongClipVisualProtocol.ValidatePromptText(value.Value, 96);
                }
                else if (scope == "opening" && value.Scope is not ("requirements" or "structure")) throw Invalid();
                return value;
            }, token);
        return edit;
    }

    private static void SetOpening(LightProduction state, Frame frame, Edit edit)
    {
        var index = frame.Slot.Index;
        var fact = frame.Context.State[edit.Fact - 1];
        var delta = new SongClipScoreDelta(fact.Entity, fact.Property, edit.Value.Trim());
        state.Openings = [.. state.Openings.Where(o => o.Index != index || o.Change.Key != delta.Key), new(index, delta)];
    }

    // Re-staging a fixed interval is allowed to change how something happens. A model
    // silently omitting a binding or a durable result must not remove it from later shots.
    internal static LightBeat PreserveContinuity(LightBeat replacement, int[] photos, LightActor[] actors,
        SongClipScoreDelta[] results, SongClipReference[] pictures)
    {
        string Identity(int i) => pictures[i - 1].Direction?.EntityId is { Length: > 0 } id ? id : pictures[i - 1].File;
        var visible = replacement.Photos.Select(Identity).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = replacement.Photos.Concat(photos.Where(i => !visible.Contains(Identity(i)))).Distinct().Order().ToArray();
        var changes = results.Concat(replacement.Note.Changes ?? []).GroupBy(c => c.Key).Select(g => g.Last()).ToArray();
        if (kept.Length > SongClipReferences.MaximumCount || changes.Length > 4)
            throw new InvalidDataException("LightPro.Director.NotApplied");
        return replacement with
        {
            Photos = kept, Actors = replacement.Actors.Concat(actors).DistinctBy(a => a.Card).OrderBy(a => a.Card).ToArray(),
            Note = replacement.Note with { Changes = changes }
        };
    }

    internal async Task VerifyRevisionAsync(LightProduction original, LightProduction revised, int index, string change,
        string scope, CancellationToken token)
    {
        var before = original.Scenes[index - 1];
        var after = revised.Scenes[index - 1];
        if (!LightRevisionPolicy.Changed(before.Prompt, after.Prompt) ||
            revised.Issues.Any(i => i.Index == index && !i.Accepted && i.Proposal.Trim() == change.Trim()))
            throw new InvalidDataException("LightPro.Director.NotApplied");
        if (string.IsNullOrWhiteSpace(change)) return;
        var (verdict, _) = await Ask("""
            Check the requested edit against the actual before and after commands. A cosmetic rewording, an
            unrelated camera change, or a new ending while the old opening contradiction remains is a failure.
            Check the specific subject, visible references, author decisions and resulting action. A one-shot
            rewrite cannot change a requirement, merge cuts or alter a different shot. Answer applied true only
            when the request itself was met and unrelated conditions are preserved. Check that the
            fit, visible layers and allowed movement of each item agree with the wardrobe at this time.
            Give a brief reason.
            """, Encode(new
            {
                correction = change, scope, draft.Intent, before, after,
                bindings = LightCue.During(revised, after.Start, after.End),
                wardrobe = LightWardrobe.In(revised, after.Start, after.End).Select(w => w.Direction()),
                required = Scheduled(revised).Where(e => after.EventIds.Contains(e.Id)), authorLanguage = Language
            }), Obj(("applied", new { type = "boolean" }), ("reason", Text(2, 200))), 310, LightRules.SequenceReview,
            raw => Read<EditResult>(raw), token);
        draft.Record("scene.verdict", JsonSerializer.Serialize(new { index, change, verdict }));
        if (!verdict.Applied) throw new InvalidDataException("LightPro.Director.NotApplied");
    }
    private sealed record EditResult(bool Applied, string Reason);
}
