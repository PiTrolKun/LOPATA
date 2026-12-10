using AIHub.Models;
using AIHub.Services;

namespace AIHub.Controls;

internal readonly record struct MusicResingTextRange(int Start, int Length, double From, double To)
{
    internal int End => Start + Length;
}

internal sealed class MusicResingLyricsSelection
{
    private readonly MusicResingTextRange[] _units;
    private readonly MusicTimedLyricsLine[] _linesWithoutWords;

    internal MusicResingLyricsSelection(MusicTimedLyrics? timing)
    {
        _linesWithoutWords = timing?.Lines.Where(line => line.Words.Length == 0).ToArray() ?? [];
        _units = timing?.Lines.SelectMany(line => line.Words.Length == 0
            ? [new MusicResingTextRange(line.SourceStart, line.SourceLength, line.StartSeconds, line.EndSeconds)]
            : line.Words.Select(word => new MusicResingTextRange(word.SourceStart, word.SourceLength, word.StartSeconds, word.EndSeconds))).ToArray() ?? [];
    }

    internal MusicResingTextRange? FromText(int start, int length) =>
        length > 0 ? Combine(_units.Where(unit => unit.Start < start + length && unit.End > start).ToArray()) : null;

    internal MusicResingTextRange? FromTime(MusicResingSpan span, bool wholeOnly) => Combine(_units.Where(unit => wholeOnly
        ? unit.From >= span.Start - 0.0001 && unit.To <= span.End + 0.0001
        : unit.From < span.End && unit.To > span.Start).ToArray());

    internal bool HasPartialLine(MusicResingSpan span) => _linesWithoutWords.Any(line =>
        line.StartSeconds < span.End && line.EndSeconds > span.Start &&
        (line.StartSeconds < span.Start - 0.0001 || line.EndSeconds > span.End + 0.0001));

    private static MusicResingTextRange? Combine(MusicResingTextRange[] units)
    {
        if (units.Length == 0) return null;
        return new MusicResingTextRange(units[0].Start, units[^1].End - units[0].Start, units[0].From, units[^1].To);
    }
}
