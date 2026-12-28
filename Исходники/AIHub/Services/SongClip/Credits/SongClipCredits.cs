using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

// Null means follow the source. An explicitly empty string hides that section.
internal sealed record CreditDetails(string? Video = null, string? Computer = null, string? Passport = null);

internal sealed record SongClipCredits(bool Enabled = false, int SpeedPercent = 100, string? Artists = null,
    string? Song = null, CreditDetails? Defaults = null, Dictionary<string, CreditDetails>? Results = null,
    string? LastEdited = null)
{
    // A prepared external WAV can lack the performers, composer and generation tags
    // of the file the user selected. Keep only the public text, separate from manual edits.
    public string? ImportedArtists { get; init; }
    public string? ImportedSong { get; init; }

    internal CreditDetails For(string? id) =>
        !string.IsNullOrEmpty(id) && Results?.GetValueOrDefault(id) is { } result
            ? result : Defaults ?? new();

    internal SongClipCredits WithDetails(string? id, CreditDetails value)
    {
        if (string.IsNullOrEmpty(id)) return this with { Defaults = value };
        var results = Results is null ? new() : new Dictionary<string, CreditDetails>(Results);
        results[id] = value;
        return this with { Results = results, LastEdited = id };
    }

    // A project archive carries a draft, without its finished output files.
    internal SongClipCredits Portable() => this with { Defaults = For(LastEdited), LastEdited = null, Results = null };

    internal void Validate()
    {
        if (SpeedPercent is < 50 or > 200 || Artists?.Length > 32000 || Song?.Length > 32000 ||
            ImportedArtists?.Length > 32000 || ImportedSong?.Length > 32000 ||
            Defaults?.Video?.Length > 32000 || Defaults?.Computer?.Length > 32000 || Defaults?.Passport?.Length > 32000)
            throw new InvalidDataException("SongClip.Credits.Invalid");
    }
}

internal sealed record CreditText(string Artists, string Song, string Video, string Computer)
{
    internal string[] Sections => [Artists, Song, Video, Computer];

    internal CreditText Automatic(SongClipCredits options) => this with
    {
        Artists = options.ImportedArtists ?? Artists,
        Song = options.ImportedSong ?? Song
    };

    internal CreditText Apply(SongClipCredits options, string? result)
    {
        var detail = options.For(result);
        var text = Automatic(options);
        return new(options.Artists ?? text.Artists, options.Song ?? text.Song, detail.Video ?? Video, detail.Computer ?? Computer);
    }
}

internal static class CreditPlan
{
    internal static Credits.CreditSequence Create(CreditText text, int speed)
    {
        var cards = new List<Credits.Slate>();
        int section = -1;
        foreach (var part in text.Sections)
        {
            section++;
            string normalized = part.ReplaceLineEndings("\n").Trim();
            foreach (var group in Regex.Split(normalized, @"\n[ \t]*\n+"))
            {
                var lines = group.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length == 0) continue;
                string heading = lines.Length > 1 ? lines[0] : "";
                var body = lines.Skip(heading.Length > 0 ? 1 : 0).SelectMany(s => Wrap(s, 42)).ToList();
                if (StringInfo.ParseCombiningCharacters(heading).Length > 48)
                {
                    body.InsertRange(0, Wrap(heading, 42));
                    heading = "";
                }
                // Do not leave a lone name on the last page of a list.
                for (int i = 0; i < body.Count;)
                {
                    int count = body.Count - i == 4 ? 2 : Math.Min(3, body.Count - i);
                    var title = body[i];
                    var lower = count > 1 ? body[i + 1] : "";
                    var note = count > 2 ? body[i + 2] : "";
                    bool mark = count == 1 && (title == "LOPATA" || section == 0 && title.Length <= 10);
                    int mode = mark ? 1 : section == 0 ? 2 : section == 1 && count == 3 ? 3 : 0;
                    int build = mark ? 38 : section == 0 ? count == 3 ? 55 : 44 :
                        mode == 3 ? 52 : Math.Clamp(35 + (title.Length + lower.Length + note.Length) / 5, 36, 56);
                    cards.Add(new(heading, title, lower, note, build, mode, speed));
                    i += count;
                }
            }
        }
        return new(cards.ToArray());
    }

    private static IEnumerable<string> Wrap(string line, int width)
    {
        var offsets = StringInfo.ParseCombiningCharacters(line);
        int start = 0;
        while (start + width < offsets.Length)
        {
            int end = start + width;
            for (int j = end; j > start + width / 2; j--)
                if (char.IsWhiteSpace(line[offsets[j]])) { end = j; break; }
            var value = line[offsets[start]..offsets[end]].Trim();
            if (value.Length > 0) yield return value;
            start = end;
            while (start < offsets.Length && char.IsWhiteSpace(line[offsets[start]])) start++;
        }
        if (start < offsets.Length) yield return line[offsets[start]..].Trim();
    }
}
