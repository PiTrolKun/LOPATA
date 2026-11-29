using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AIHub.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

/// <summary>Styles lyric spans in the TextBox while its native text, caret and selection stay in place.</summary>
public class MusicLyricsColorAdorner : Adorner, IDisposable
{
    private static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        "TextBrush", typeof(Brush), typeof(MusicLyricsColorAdorner),
        new FrameworkPropertyMetadata(Brushes.ForestGreen, FrameworkPropertyMetadataOptions.AffectsRender));
    private readonly TextBox _editor;
    private readonly bool _strikethrough;
    private MusicPlaybackTextRange[] _ranges = [];
    private bool _disposed;
    private string _layout = "";

    internal MusicLyricsColorAdorner(TextBox editor, string? brushResource = null, bool strikethrough = false) : base(editor)
    {
        _editor = editor; IsHitTestVisible = false;
        _strikethrough = strikethrough;
        if (brushResource is not null) SetResourceReference(TextBrushProperty, brushResource);
        editor.LayoutUpdated += Layout; editor.SelectionChanged += Selection;
        editor.TextChanged += TextChanged;
    }

    internal void SetRanges(MusicPlaybackTextRange[] ranges, Brush? brush = null)
    {
        if (_disposed || _ranges.AsSpan().SequenceEqual(ranges) && (brush is null || ReferenceEquals(brush, GetValue(TextBrushProperty)))) return;
        _ranges = ranges;
        if (brush is not null) SetValue(TextBrushProperty, brush);
        InvalidateVisual();
    }

    private void TextChanged(object sender, TextChangedEventArgs e) => SetRanges([]);
    private void Selection(object sender, RoutedEventArgs e) => InvalidateVisual();
    private void Layout(object? sender, EventArgs e)
    {
        var key = $"{_editor.RenderSize}:{_editor.VerticalOffset}:{_editor.HorizontalOffset}:{_editor.FontSize}:{_editor.FontFamily}:{_editor.FontWeight}:{_editor.FontStyle}:{_editor.FlowDirection}:{VisualTreeHelper.GetDpi(_editor)}:{_editor.Foreground}";
        if (_layout == key) return;
        _layout = key; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (_disposed || _editor.LineCount == 0 || _ranges.Length == 0) return;
        var viewport = FindViewport(_editor);
        var bounds = viewport is null ? new Rect(_editor.RenderSize)
            : viewport.TransformToAncestor(_editor).TransformBounds(new Rect(viewport.RenderSize));
        drawing.PushClip(new RectangleGeometry(bounds));
        var first = _editor.GetFirstVisibleLineIndex(); var last = _editor.GetLastVisibleLineIndex();
        var brush = (Brush)GetValue(TextBrushProperty);
        var typeface = new Typeface(_editor.FontFamily, _editor.FontStyle, _editor.FontWeight, _editor.FontStretch);
        var dpi = VisualTreeHelper.GetDpi(_editor).PixelsPerDip;
        foreach (var range in _ranges)
        {
            if (range.Start < 0 || range.Length <= 0 || range.Start > _editor.Text.Length - range.Length) continue;
            for (var row = Math.Max(first, _editor.GetLineIndexFromCharacterIndex(range.Start)); row >= 0 && row <= last; row++)
            {
                var lineStart = _editor.GetCharacterIndexFromLineIndex(row);
                var start = Math.Max(range.Start, lineStart);
                if (start >= range.Start + range.Length) break;
                var end = Math.Min(range.Start + range.Length, lineStart + _editor.GetLineLength(row));
                while (end > start && _editor.Text[end - 1] is '\r' or '\n') end--;
                if (end <= start) continue;
                if (_editor.SelectionLength > 0 && start < _editor.SelectionStart + _editor.SelectionLength && end > _editor.SelectionStart) continue;
                var rectangle = _editor.GetRectFromCharacterIndex(start);
                if (rectangle.IsEmpty) continue;
                var text = new FormattedText(_editor.Text[start..end], CultureInfo.CurrentUICulture, _editor.FlowDirection,
                    typeface, _editor.FontSize, brush, dpi);
                if (_strikethrough) text.SetTextDecorations(System.Windows.TextDecorations.Strikethrough);
                drawing.DrawText(text, new(rectangle.Left, rectangle.Top));
            }
        }
        drawing.Pop();
    }

    private static ScrollContentPresenter? FindViewport(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is ScrollContentPresenter p) return p; if (FindViewport(child) is { } found) return found; }
        return null;
    }

    public void Dispose()
    {
        _disposed = true; _editor.LayoutUpdated -= Layout; _editor.SelectionChanged -= Selection; _editor.TextChanged -= TextChanged; _ranges = [];
    }
}
