using System.Globalization;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

/// <summary>A derived subject uses an existing performer picture with scene-specific styling.</summary>
internal static partial class SongClipSubjectVariants
{
    internal const string MarkerPattern = @"<Subject\s+([0-9]+)(\.[0-9]+)?>";

    [GeneratedRegex(MarkerPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    internal static partial Regex Markers();

    [GeneratedRegex(@"(?<!\b(?:not|never|without|avoid|avoiding)\s+)\bresembling\s+<Subject\s+([0-9]+)>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResemblanceCommand();

    internal static int SourceIndex(Match marker) =>
        int.TryParse(marker.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : 0;

    internal static int[] Sources(string prompt) => Markers().Matches(prompt)
        .Where(marker => marker.Groups[2].Value == ".1").Select(SourceIndex).Distinct().Order().ToArray();

    internal static (int Source, bool IncludesOriginal)[] Portrayals(string prompt)
    {
        var originals = Markers().Matches(prompt).Where(marker => !marker.Groups[2].Success).Select(SourceIndex).ToHashSet();
        return Sources(prompt).Select(index => (index, originals.Contains(index))).ToArray();
    }

    internal static SongClipMontageShot ResolveDraft(SongClipMontageShot shot, SongClipReferenceRole[]? roles)
    {
        if (roles is null || string.IsNullOrEmpty(shot.Prompt)
            || !shot.ReferenceIndices.SequenceEqual(shot.ReferenceIndices.Distinct().Order()))
            return shot;

        var prompt = ResemblanceCommand().Replace(shot.Prompt, marker =>
        {
            var index = SourceIndex(marker);
            return roles.Any(role => role.Index == index && role.Kind == "performer")
                ? FormattableString.Invariant($"<Subject {index}.1>") : marker.Value;
        });
        var sources = Sources(prompt);
        if (sources.Length == 0) return shot;

        // A derived marker names the source picture. The planner cannot invent another picture index.
        var indices = shot.ReferenceIndices.Concat(sources.Where(index =>
            roles.Any(role => role.Index == index && role.Kind == "performer"))).Distinct().Order().ToArray();
        return shot with { Prompt = prompt, ReferenceIndices = indices };
    }
}
