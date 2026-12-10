using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AIHub.Services;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls;

internal sealed class MusicResingRangeControl : UserControl
{
    private const double HandleInset = 9;
    private readonly Canvas _canvas = new() { Height = 34, Focusable = false };
    private readonly Border _base = new() { Height = 5, CornerRadius = new(3) };
    private readonly Border _fill = new() { Height = 5, CornerRadius = new(3) };
    private readonly Border _position = new() { Height = 14, Width = 2, IsHitTestVisible = false };
    private readonly Thumb _first = Handle(), _last = Handle();
    private double _duration = 2, _positionSeconds;
    internal MusicResingSpan Span { get; private set; } = new(0, 2);
    internal event Action? Changed;
    internal event Action<double>? SeekRequested;

    internal MusicResingRangeControl()
    {
        _base.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        _fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        _position.SetResourceReference(Border.BackgroundProperty, "TextPrimaryBrush");
        _canvas.Background = System.Windows.Media.Brushes.Transparent;
        foreach (var child in new UIElement[] { _base, _fill, _position, _first, _last }) _canvas.Children.Add(child);
        Canvas.SetTop(_base, 15);
        Canvas.SetTop(_fill, 15);
        Canvas.SetTop(_position, 10);
        Canvas.SetTop(_first, 3);
        Canvas.SetTop(_last, 3);
        _canvas.SizeChanged += (_, _) => Render();
        _first.DragDelta += (_, e) => Move(false, e.HorizontalChange / TrackWidth * _duration);
        _last.DragDelta += (_, e) => Move(true, e.HorizontalChange / TrackWidth * _duration);
        _first.PreviewKeyDown += (_, e) => MoveKey(false, e);
        _last.PreviewKeyDown += (_, e) => MoveKey(true, e);
        _canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == _first || e.OriginalSource == _last) return;
            SeekRequested?.Invoke(Math.Clamp((e.GetPosition(_canvas).X - HandleInset) / TrackWidth * _duration, 0, _duration));
        };
        AutomationProperties.SetAutomationId(this, "Music.Resing.Range");
        AutomationProperties.SetAutomationId(_first, "Music.Resing.Start");
        AutomationProperties.SetAutomationId(_last, "Music.Resing.End");
        Content = _canvas;
    }

    internal void Configure(double duration, MusicResingSpan span, Func<string, string> localize)
    {
        _duration = Math.Max(MusicResingSpan.MinimumSeconds, duration);
        AutomationProperties.SetName(_first, localize("Music.Resing.Start"));
        AutomationProperties.SetName(_last, localize("Music.Resing.End"));
        Set(span);
    }

    internal void Set(MusicResingSpan span)
    {
        var minimum = MusicResingSpan.MinimumSeconds;
        var start = Math.Clamp(span.Start, 0, _duration - minimum);
        var end = Math.Clamp(Math.Max(span.End, start + minimum), start + minimum, _duration);
        var updated = new MusicResingSpan(start, end);
        if (updated == Span) return;
        Span = updated;
        Render();
        Changed?.Invoke();
    }

    internal void PlaybackPosition(double seconds)
    {
        _positionSeconds = seconds;
        Render();
    }

    private void Move(bool end, double delta)
    {
        var minimum = MusicResingSpan.MinimumSeconds;
        Set(end
            ? Span with { End = Math.Clamp(Span.End + delta, Span.Start + minimum, _duration) }
            : Span with { Start = Math.Clamp(Span.Start + delta, 0, Span.End - minimum) });
    }

    private void MoveKey(bool end, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) return;
        Move(end, (e.Key == Key.Left ? -1 : 1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 0.1));
        e.Handled = true;
    }

    private double TrackWidth => Math.Max(1, _canvas.ActualWidth - 2 * HandleInset);
    private void Render()
    {
        var start = ToX(Span.Start);
        var end = ToX(Span.End);
        _base.Width = TrackWidth;
        _fill.Width = Math.Max(0, end - start);
        Canvas.SetLeft(_base, HandleInset);
        Canvas.SetLeft(_fill, start);
        Canvas.SetLeft(_first, start - _first.Width / 2);
        Canvas.SetLeft(_last, end - _last.Width / 2);
        Canvas.SetLeft(_position, ToX(_positionSeconds));
        _first.ToolTip = TimeSpan.FromSeconds(Span.Start).ToString(@"m\:ss\.ff");
        _last.ToolTip = TimeSpan.FromSeconds(Span.End).ToString(@"m\:ss\.ff");
    }

    private double ToX(double second) => HandleInset + Math.Clamp(second / _duration, 0, 1) * TrackWidth;

    private static Thumb Handle()
    {
        var result = new Thumb { Width = 16, Height = 24, Cursor = System.Windows.Input.Cursors.SizeWE, Focusable = true };
        result.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "AccentBrush");
        return result;
    }
}
