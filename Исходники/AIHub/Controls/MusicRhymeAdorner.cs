using System.Windows.Media;
using AIHub.Models;
using AIHub.Services;
using TextBox = System.Windows.Controls.TextBox;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace AIHub.Controls;

public sealed class MusicRhymeAdorner(TextBox editor) : MusicLyricsColorAdorner(editor)
{
    public void Set(MusicRhymeAnalysis? analysis, string color)
    {
        var issues = MusicRhymeEditorial.HighlightedLines(analysis);
        var text = ((TextBox)AdornedElement).Text;
        var ranges = analysis?.Lines.Where(line => issues.Contains(line.Number) &&
            line.Start >= 0 && line.Length > 0 && line.Start <= text.Length - line.Length &&
            text.AsSpan(line.Start, line.Length).SequenceEqual(line.Text.AsSpan()))
            .Select(line => new MusicPlaybackTextRange(line.Start, line.Length)).ToArray() ?? [];
        SetRanges(ranges, new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)));
    }
}
