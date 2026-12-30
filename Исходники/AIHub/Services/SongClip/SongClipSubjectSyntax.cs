using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

// Parsing the good labels alone silently skips a broken one next to them. Consume the
// entire token first, then check for reserved openings and unmatched closing brackets.
internal static partial class SongClipSubjectSyntax
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    [GeneratedRegex(@"(?<!<)" + SongClipSubjectVariants.MarkerPattern +
        @"(?!>)|(?<bad><\s*/?\s*(?:subjects?|pictures?)(?![a-z])|(?<![\w<])subject\s*[0-9.]+\s*>)", Options)]
    private static partial Regex Tokens();

    [GeneratedRegex(@"<Subject ([1-9][0-9]*)(?=['’]s\b)", Options)]
    private static partial Regex Possessive();

    internal static bool Broken(string text) => Tokens().Matches(text).Any(m => m.Groups["bad"].Success);

    internal static void Check(string text, int scene)
    {
        if (!Broken(text)) return;
        var error = new InvalidDataException(SongClipMontageProtocol.InvalidReply);
        error.Data[nameof(SongClipReferenceIssue)] = new SongClipReferenceIssue("MalformedSubject", scene);
        error.Data[SongClipPlannerRecovery.RepairInstruction] =
            $"Shot {scene}: repair the prompt. Write a complete label <Subject N> for each selected person. " +
            "Close the bracket before any possessive. Never write Picture labels or invent an index.";
        throw error;
    }

    // This is the only repair allowed without a model decision. Do not infer the
    // missing number, a derived portrayal, a new actor or a change to the selection.
    private static string ClosePossessives(string text, int[] selected) =>
        Possessive().Replace(text, m => int.TryParse(m.Groups[1].Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out var n) && selected.Contains(n) ? m.Value + ">" : m.Value);

    internal static string Draft(string text, int[] selected, int scene)
    {
        var normalized = ClosePossessives(text, selected);
        Check(normalized, scene);
        return SongClipSubjectVariants.Markers().Replace(normalized, m =>
        {
            var n = SongClipSubjectVariants.SourceIndex(m);
            return selected.Contains(n) ? FormattableString.Invariant($"<Subject {n}{m.Groups[2].Value}>") : m.Value;
        });
    }

    internal static SongClipSceneRevision? Suggest(SongClipScriptVersion version, int scene)
    {
        var history = version.Scenes[scene - 1];
        if (history.PendingRussian is not null) return null;
        var source = history.Current;
        var shot = version.CurrentShot(scene);
        var corrected = ClosePossessives(shot.Prompt, shot.ReferenceIndices);
        if (corrected == shot.Prompt || Broken(corrected)) return null;
        try
        {
            SongClipMontageProtocol.ValidateEditedShot(shot with { Prompt = corrected }, version.BasePlan!.ReferenceRoles);
        }
        catch (InvalidDataException) { return null; }
        return source with { Text = corrected };
    }
}
