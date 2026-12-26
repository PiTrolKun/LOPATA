using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Controls;

// The runner has already saved every line in progress.jsonl. Only the view is filtered here.
internal sealed partial class SongClipRestoreProgress
{
    private int _scene, _total, _part, _parts;
    private bool _active;

    [GeneratedRegex(@"^\s*(?<scene>[0-9]+):\s*decode tile\s+(?<part>[0-9]+)/(?<parts>[0-9]+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Tile();

    [GeneratedRegex(@"^\s*[0-9]+:\s*decode tile[\d/?+.\s-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex BrokenTile();

    internal bool TryPresent(string message, Func<string, string> localize, out string? journal, out string? status)
    {
        journal = status = null;
        if (message.Contains("ultra-restore", StringComparison.Ordinal) && TryScene(message, out int scene, out int total))
        {
            if (_scene >= scene && total == _total) return true;
            (_scene, _total, _part, _parts, _active) = (scene, total, 0, 0, true);
            journal = string.Format(CultureInfo.CurrentCulture, localize("SongClip.Ultra.Restore"), scene, total);
            status = string.Format(CultureInfo.CurrentCulture, localize("SongClip.Ultra.RestoreStatus"), scene, total);
            return true;
        }

        if (_scene == 0) return false;
        if (message.StartsWith("STREAM {'name':", StringComparison.Ordinal) &&
            message.Contains("'shape':", StringComparison.Ordinal) && message.EndsWith('}')) return true;

        var match = Tile().Match(message);
        if (match.Success)
        {
            if (_active && int.TryParse(match.Groups["scene"].Value, out var index) && index == _scene &&
                int.TryParse(match.Groups["part"].Value, out var part) && part > _part &&
                int.TryParse(match.Groups["parts"].Value, out var parts) && part <= parts &&
                (_parts == 0 || _parts == parts))
            {
                (_part, _parts) = (part, parts);
                status = string.Format(CultureInfo.CurrentCulture, localize("SongClip.Ultra.RestoreTile"),
                    _scene, _total, part, parts);
            }
            return true;
        }

        if (BrokenTile().IsMatch(message)) return true;

        // Any subsequent real status (especially a warning or failure) takes priority over late tiles.
        _active = false;
        return false;
    }

    private static bool TryScene(string line, out int index, out int total)
    {
        index = total = 0;
        const string prefix = "[H3 event] ";
        if (line.StartsWith(prefix, StringComparison.Ordinal)) line = line[prefix.Length..];
        if (!line.StartsWith('{')) return false;
        try
        {
            using var json = JsonDocument.Parse(line);
            var e = json.RootElement;
            return e.TryGetProperty("kind", out var type) && type.ToString() == "stage"
                && e.TryGetProperty("stage", out var stage) && stage.ToString() == "ultra-restore"
                && e.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number && i.TryGetInt32(out index)
                && e.TryGetProperty("total", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out total)
                && index > 0 && index <= total;
        }
        catch (JsonException) { return false; }
    }
}
