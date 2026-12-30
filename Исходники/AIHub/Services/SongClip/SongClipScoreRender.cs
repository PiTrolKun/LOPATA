using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

/// <summary>Bind the approved cut separately from the compositor's instructions.
/// A picture may be selected without a mention. A marker cannot select a picture.</summary>
internal static class SongClipScoreRender
{
    // The transport enums have no values for rear views or inserts. Use the approved
    // framing there, without deducing a new angle or hiding a selected performer.
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Framing = new(
        @"\b(?:rear[- ](?:view|shot|angle)|from the rear|(?:view|seen|viewed|shot|filmed|camera|framed) from (?:directly )?behind" +
        @"|camera (?:is |remains |stays )?(?:directly )?behind|back (?:turned )?(?:to|towards?|facing) (?:the )?camera" +
        @"|insert (?:shot|of)|cutaway|(?:face|mouth) (?:is |stays |remains )?(?:hidden|obscured|unseen|out of (?:frame|view)|not visible))\b", Options);
    private static readonly Regex OffScreen = new(@"\b(?:off[- ]?(?:screen|camera)|voice[- ]?over)\b", Options);

    internal static bool HidesMouth(string prompt) => Framing.IsMatch(prompt) || OffScreen.IsMatch(prompt);

    internal static JsonNode Build(SongClipAttempt attempt, SongClipMontagePlan plan,
        SongClipDirectionBoard.Prepared board, SongClipMontageAnalysis cut, bool resumeRender = false)
    {
        if (!attempt.NewDirection || !SongClipScoreMemory.Enabled(board) || cut.Slots.Length != plan.Shots.Length)
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var pictures = SongClipReferences.For(attempt);
        var vocals = SongClipVisualProtocol.Source(attempt);
        var framing = SongClipVocalFrame.Create(attempt, board.VocalPolicy);
        var tagged = board.TaggedVocals && framing is null ? SongClipVocalFrame.Tagged(attempt) : null;
        var shots = plan.Shots.Select((shot, i) =>
        {
            var slot = cut.Slots[i];
            if (slot.Index != shot.Index || shot.Transition != "fresh" &&
                (i == 0 || !SongClipMontageProtocol.CanContinue(plan.Shots[i - 1], shot)))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            SongClipMontageProtocol.ValidateReferences(shot, plan.ReferenceRoles, allowVariants: true,
                lightPro: attempt.LightPro, legacySaved: resumeRender);

            var context = SongClipScoreMemory.For(board, slot);
            // A prior state or a change in this shot scopes photo fidelity. Never replay
            // the old board's action/value over a later manual rewrite of the scene.
            var properties = context.State.Select(f => (f.Entity, f.Property))
                .Concat(context.Phases.SelectMany(p => p.Changes).Select(c => (c.Entity, c.Property)))
                .ToLookup(p => p.Entity.Trim(), p => p.Property.Trim().ToLowerInvariant(), StringComparer.OrdinalIgnoreCase);
            var directedView = Framing.IsMatch(shot.Prompt);
            var changes = new Dictionary<int, string[]>();
            foreach (var index in shot.ReferenceIndices)
            {
                if (index > pictures.Length) throw new InvalidDataException(SongClipReferences.Invalid);
                var card = pictures[index - 1].Direction;
                var first = card is null ? index : 1 + Array.FindIndex(pictures, p => p.Direction?.EntityId == card.EntityId);
                var changed = properties[$"ref{first}"];
                if (directedView) changed = changed.Append("face").Append("angle").Append("pose");
                changes.Add(index, changed.Distinct().ToArray());
            }
            var hints = SongClipDirectionReference.H3(attempt, shot, changes);
            // The wizard has already intersected the confirmed parts and the visible identities.
            var voice = !shot.PerformerVisible || directedView || OffScreen.IsMatch(shot.Prompt) ? "soundtrack"
                : attempt.LightPro ? LightDirector.VoiceMode(shot.Prompt)
                : SongClipVocalDirection.For(vocals, slot).Instrumental ? "silent" : "directed";
            if (framing?.At(slot) is { } view)
                hints = (hints + " " + view.Command(shot, resumeRender)).Trim();
            else if (voice == "directed" && tagged?.OptionalCommand(slot, shot) is { } cue)
            {
                if (cue.Length == 0) voice = "soundtrack";
                else hints = (hints + " " + cue).Trim();
            }
            return new
            {
                index = shot.Index, directedView, voice,
                scoped = changes.Where(p => p.Value.Length > 0).Select(p => p.Key).ToArray(),
                hints
            };
        }).ToArray();
        var result = JsonSerializer.SerializeToNode(new { version = 1, shots })!;
        if (!attempt.LightPro)
        {
            foreach (var shot in plan.Shots)
            {
                var parts = shot.ReferenceIndices.Where(index =>
                    SongClipDirectionReference.PortraitHalf(pictures[index - 1].Direction) is not null)
                    .ToDictionary(index => index, index => pictures[index - 1].Direction!.GroupPart!);
                if (parts.Count > 0) result["shots"]![shot.Index - 1]!["groupParts"] = JsonSerializer.SerializeToNode(parts);
            }
        }
        else
        {
            foreach (var shot in plan.Shots)
            {
                var views = shot.ReferenceIndices.Where(index =>
                    LightDirector.SingleView(pictures[index - 1], shot.Prompt)).ToArray();
                if (views.Length > 0) result["shots"]![shot.Index - 1]!["singleViews"] = JsonSerializer.SerializeToNode(views);
            }
        }
        return result;
    }
}
