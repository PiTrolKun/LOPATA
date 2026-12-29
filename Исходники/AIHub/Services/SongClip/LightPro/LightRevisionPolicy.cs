using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal static class LightRevisionPolicy
{
    // Do not advertise shot-local actions for incompatible suggestions, including those
    // stored in projects predating typed review issues. Match the target, not a quoted noun.
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex EditRequirement = new(
        @"\b(?:измен\w*|замен\w*|уточн\w*|исправ\w*|приве\w*|перепис\w*|change|align|replace|edit|revise|update)\s+" +
        @"(?:(?:в|the|of|in|описание|описании|результат\w*|этого|исходн\w*|событи\w*|event|result|outcome|description)\s+){0,6}" +
        @"(?:требовани\w*|обязательн\w*\s+событи\w*|(?:mandatory|required)\s+(?:event|outcome|result)|requirements?)\b", Options);
    private static readonly Regex ChangeCuts = new(
        @"\b(?:объедин\w*|скле\w*|соедин\w*|слить|удал\w*|раздел\w*|перестав\w*|merge|join|combine|split|delete|remove|reorder)\s+" +
        @"(?:(?:the|these|all|first|last|next|two|three|все|эти|три|два|две|последн\w*|соседн\w*|\d+)\s+){0,3}" +
        @"(?:сцен\w*|кадр\w*|план\w*|shots?|scenes?|cuts?)\b", Options);

    internal static string Scope(string proposal, string scope) =>
        EditRequirement.IsMatch(proposal) ? "requirements" : ChangeCuts.IsMatch(proposal) ? "structure" : scope;

    internal static bool Changed(string before, string after) =>
        !before.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)
            .SequenceEqual(after.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
