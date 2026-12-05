using System.Text.RegularExpressions;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Effective Ruach input kept separately from the editable music project.</summary>
public sealed record MusicFtwPrompt(string Style, string Lyrics)
{
    private static readonly Regex Section = new(
        @"^(?<qualifier>spoken |final )?(?<name>intro|verse|pre[- ]chorus|chorus|post[- ]chorus|bridge|interlude|break|instrumental(?: break| transition| ending)?|outro)(?: +(?<number>[0-9]+))?(?: *: *(?<direction>.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Directions = new[] { "Delivery", "Cue" }
        .SelectMany(MusicTextMarkerCatalog.Choices).Select(choice => choice.Text)
        .Concat(["Beat Drop", "Shout"]).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal static MusicFtwPrompt Prepare(string style, string lyrics, MusicWishSnapshot? wishes)
    {
        var lines = lyrics.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var styles = new List<string>();
        var performers = wishes?.Performers.Select(performer => performer.Name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new(StringComparer.OrdinalIgnoreCase);
        var first = Array.FindIndex(lines, line => !string.IsNullOrWhiteSpace(line));
        var firstLyric = 0;
        if (first >= 0 && Marker(lines[first]) is { } leading && !performers.Contains(leading)
            && LeadingStyle(leading, lines, first) is { } header)
        {
            styles.Add(header);
            firstLyric = first + 1;
            while (firstLyric < lines.Length && string.IsNullOrWhiteSpace(lines[firstLyric])) firstLyric++;
        }

        styles.Add(style);
        var body = new List<string>(lines.Length);
        var location = "opening";
        for (var index = firstLyric; index < lines.Length; index++)
        {
            var line = lines[index];
            var marker = Marker(line);
            if (marker is null) { body.Add(line); continue; }

            var section = Section.Match(marker);
            if (section.Success)
            {
                var name = section.Groups["name"].Value.ToLowerInvariant();
                var qualifier = section.Groups["qualifier"].Value.ToLowerInvariant();
                var number = section.Groups["number"].Value;
                var direction = section.Groups["direction"].Value.Trim();
                var heading = (qualifier + name + " " + number).TrimEnd();
                var native = NativeSection(name, direction);
                if (qualifier.Length != 0 || direction.Length != 0 || name.StartsWith("instrumental ", StringComparison.Ordinal))
                    styles.Add(direction.Length == 0 ? heading : $"{heading}: {direction}");

                body.Add($"[{native}]");
                location = heading;
                continue;
            }

            if (marker.Equals("Beat Drop", StringComparison.OrdinalIgnoreCase)) styles.Add($"beat drop after {location}");
            else if (IsDirection(marker)) styles.Add($"{location}: {marker}");
            else if (performers.Contains(marker)) styles.Add($"{location} voice: {marker}");
            else body.Add(line);
        }

        var effectiveStyle = string.Join(", ", styles.Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
        return new(effectiveStyle, wishes?.Instrumental == true ? "" : string.Join('\n', body));
    }

    private static string NativeSection(string name, string direction) => name switch
    {
        "pre chorus" or "pre-chorus" => "Pre-Chorus",
        "post chorus" or "post-chorus" => "Post-Chorus",
        "break" when direction.Contains("spoken", StringComparison.OrdinalIgnoreCase)
            || direction.Contains("dialogue", StringComparison.OrdinalIgnoreCase) => "Bridge",
        "break" or "instrumental break" or "instrumental transition" => "Interlude",
        "instrumental ending" => "Outro",
        _ => char.ToUpperInvariant(name[0]) + name[1..]
    };

    private static string? LeadingStyle(string marker, string[] lines, int index)
    {
        if (marker.StartsWith("style:", StringComparison.OrdinalIgnoreCase))
        {
            var value = marker["style:".Length..].Trim();
            return value.Length > 0 ? value : null;
        }
        if (Section.IsMatch(marker) || IsDirection(marker)) return null;
        if (MusicWishCatalog.Group("language").FirstOrDefault(choice =>
            marker.Equals(choice.Id, StringComparison.OrdinalIgnoreCase) ||
            marker.Equals(choice.Prompt, StringComparison.OrdinalIgnoreCase)) is { } language)
            return language.Prompt.Replace(" language", "", StringComparison.OrdinalIgnoreCase);

        // A bare style list uses a standalone first line, followed by a stanza or a known section.
        if (index + 1 >= lines.Length || !string.IsNullOrWhiteSpace(lines[index + 1]) &&
            !(Marker(lines[index + 1]) is { } next && Section.IsMatch(next))) return null;
        return marker.Split(',').Count(part => !string.IsNullOrWhiteSpace(part)) >= 2 ? marker : null;
    }

    private static bool IsDirection(string marker)
    {
        var colon = marker.IndexOf(':');
        return Directions.Contains(colon < 0 ? marker : marker[..colon].TrimEnd());
    }

    private static string? Marker(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length < 3 || trimmed[0] != '[' || trimmed[^1] != ']') return null;
        var value = trimmed[1..^1].Trim();
        return value.Length > 0 && !value.Contains('[') && !value.Contains(']') ? value : null;
    }
}
