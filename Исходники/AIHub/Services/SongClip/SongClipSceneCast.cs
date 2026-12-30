using System.IO;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal static class SongClipSceneCast
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Invisible = new(
        @"^\s+(?:(?:is|stays|remains|sings|speaks|performs)\s+)?(?:entirely\s+)?(?:off[- ]?(?:screen|camera)|out of (?:frame|view)|never visible)\b", Options);
    private static readonly Regex Acting = new(
        @"^\s+(?:sings|speaks|walks|stands|smiles|looks|appears|enters|dances|approaches|embraces)\b", Options);
    private static readonly Regex Solo = new(
        @"\b(?:solo|alone|only the (?:singer|performer)|close[- ]?up)\b", Options);
    private static readonly Regex Entrance = new(
        @"\b(?:enter(?:s|ing)?|join(?:s|ing)?|approach(?:es|ing)?|embrac(?:es?|ing)|couple|together|both|another|partner|they|their|them|two[- ]shot|beside|alongside|duet|pair|holding hands|in the background|behind (?:him|her))\b", Options);
    private static readonly Regex Female = new(@"\b(?:she|her|hers|woman|girl|lady|female)\b", Options);
    private static readonly Regex Male = new(@"\b(?:he|him|his|man|boy|male)\b", Options);

    // Narrow a new draft only for a confirmed group/portrait pair and a solo close-up.
    // A selected picture can be untagged. Preserve entrances, shared actions and duet voices.
    internal static SongClipMontageShot Resolve(SongClipAttempt attempt, SongClipMontageShot shot)
    {
        if (!attempt.NewDirection || attempt.LightPro || shot.ReferenceIndices.Length != 2
            || !shot.PerformerVisible || !Solo.IsMatch(shot.Prompt) || Entrance.IsMatch(shot.Prompt)
            || Female.IsMatch(shot.Prompt) && Male.IsMatch(shot.Prompt)) return shot;
        var pictures = SongClipReferences.For(attempt);
        var labels = SongClipSubjectVariants.Markers().Matches(shot.Prompt);
        if (labels.Count == 0 || labels.Any(m => m.Groups[2].Success)) return shot;
        var number = SongClipSubjectVariants.SourceIndex(labels[0]);
        if (!shot.ReferenceIndices.Contains(number) || labels.Any(m => SongClipSubjectVariants.SourceIndex(m) != number)
            || pictures.ElementAtOrDefault(number - 1) is not { Kind: "performer", Direction: { } singer }) return shot;
        var other = shot.ReferenceIndices.FirstOrDefault(i => i != number);
        if (other <= 0 || pictures.ElementAtOrDefault(other - 1)?.Direction is not
            { Category: "support", CanSing: false, CanDuplicate: false, CastReview.PortraitEntity: { } peer } partner
            || peer != singer.EntityId || !string.IsNullOrWhiteSpace(partner.Name)
                && shot.Prompt.Contains(partner.Name, StringComparison.OrdinalIgnoreCase)) return shot;
        return shot with { ReferenceIndices = [number] };
    }

    internal static void Check(SongClipAttempt attempt, SongClipMontageShot shot)
    {
        if (!attempt.NewDirection || attempt.LightPro) return;
        var pictures = SongClipReferences.For(attempt);
        var labels = SongClipSubjectVariants.Markers().Matches(shot.Prompt);
        foreach (var group in labels.GroupBy(SongClipSubjectVariants.SourceIndex))
        {
            if (group.Key <= 0 || pictures.ElementAtOrDefault(group.Key - 1)?.Direction is not { } card) continue;
            string Action(Match m) => shot.Prompt[(m.Index + m.Length)..];
            if (card.Category is "style" or "appearance" or "staging")
            {
                if (group.Any(m => Acting.IsMatch(Action(m)))) Reject(shot, group.Key, "CastStyle");
            }
            else if (group.All(m => Invisible.IsMatch(Action(m))) && !Entrance.IsMatch(shot.Prompt))
                Reject(shot, group.Key, "CastConflict");
        }
        var resolved = Resolve(attempt, shot);
        if (resolved != shot)
            Reject(shot, shot.ReferenceIndices.Except(resolved.ReferenceIndices).First(), "CastUnclear");
    }

    private static void Reject(SongClipMontageShot shot, int picture, string reason)
    {
        var error = new InvalidDataException(SongClipMontageProtocol.InvalidReply);
        error.Data[nameof(SongClipReferenceIssue)] = new SongClipReferenceIssue(reason, shot.Index, picture.ToString());
        error.Data[SongClipPlannerRecovery.RepairInstruction] =
            $"Shot {shot.Index}: reconcile picture {picture} with the visible action. Tag each visible actor at their entrance. " +
            "Omit off-screen portraits and their tags. Style, staging and appearance references cannot act. Preserve the story event.";
        throw error;
    }
}
