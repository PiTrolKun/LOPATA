using System.IO;
using System.Text.Json.Serialization;

namespace AIHub.Models;

public sealed record MusicPerformedWord(string Text, double? StartSeconds, double? EndSeconds);

public sealed record MusicPerformedLine(string Text, double? StartSeconds, double? EndSeconds, string Kind)
{
    public const string Matched = "matched";
    public const string Addition = "addition";
    public const string Candidate = "candidate";
    public const string VocalEvent = "vocal-event";
    public MusicPerformedWord[] Words { get; init; } = [];
    [JsonIgnore] public bool IsSpoken => Kind is Matched or Addition;
    [JsonIgnore] public bool IsConfirmed => IsSpoken || Kind == VocalEvent;
}

public sealed record MusicLyricsPerformance(MusicPerformedLine[] Entries)
{
    public int Version { get; init; } = 1;

    public string Text() => string.Join('\n', Entries.Where(line => line.IsConfirmed).Select(line => line.Text));

    public void Validate(double duration)
    {
        if (Version != 1 || Entries is null || Entries.Length > 10000)
            throw new InvalidDataException("Invalid performance identity.");
        var start = 0d;
        foreach (var line in Entries)
        {
            if (line is null || !ValidText(line.Text, 2000) ||
                line.Kind is not (MusicPerformedLine.Matched or MusicPerformedLine.Addition or MusicPerformedLine.Candidate or MusicPerformedLine.VocalEvent) ||
                line.Words is null || line.Words.Length > 256 || !line.IsSpoken && line.Kind != MusicPerformedLine.Candidate && line.Words.Length != 0)
                throw new InvalidDataException("Invalid performed phrase.");
            Range(line.StartSeconds, line.EndSeconds, duration);
            if (line.StartSeconds is { } a)
            {
                if (a < start) throw new InvalidDataException("Performed phrases are out of time order.");
                start = a;
            }
            var wordStart = line.StartSeconds ?? 0;
            foreach (var word in line.Words)
            {
                if (word is null || !ValidText(word.Text, 160))
                    throw new InvalidDataException("Invalid performed word.");
                Range(word.StartSeconds, word.EndSeconds, line.EndSeconds ?? duration);
                if (word.StartSeconds is { } b)
                {
                    if (b < wordStart) throw new InvalidDataException("Performed words are out of time order.");
                    wordStart = b;
                }
            }
        }
    }

    public MusicLyricsPerformance Shift(double offset, double duration) => this with
    {
        Entries = Entries.Where(line => (line.StartSeconds is null || line.StartSeconds + offset >= 0 && line.StartSeconds + offset < duration) &&
                (line.EndSeconds is null || line.EndSeconds + offset <= duration))
            .Select(line => line with
            {
                StartSeconds = line.StartSeconds + offset,
                EndSeconds = line.EndSeconds + offset,
                Words = line.Words.Where(word => (word.StartSeconds is null || word.StartSeconds + offset >= 0 && word.StartSeconds + offset < duration) &&
                        (word.EndSeconds is null || word.EndSeconds + offset <= duration))
                    .Select(word => word with { StartSeconds = word.StartSeconds + offset, EndSeconds = word.EndSeconds + offset }).ToArray()
            }).ToArray()
    };

    internal static bool ValidText(string? text, int length) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= length && !text.Any(char.IsControl);

    private static void Range(double? start, double? end, double duration)
    {
        if (start is { } a && (!double.IsFinite(a) || a < 0 || a > duration + .001) ||
            end is { } b && (start is null || !double.IsFinite(b) || b <= start || b > duration + .001))
            throw new InvalidDataException("Invalid performed lyric interval.");
    }
}
