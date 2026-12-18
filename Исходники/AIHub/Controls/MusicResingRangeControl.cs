using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AIHub.Services;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls;

internal sealed class MusicResingRangeControl : UserControl
{
    private const double HandleInset = 9;
    private static readonly DependencyProperty VisualEndProperty = DependencyProperty.Register(
        "VisualEnd", typeof(double), typeof(MusicResingRangeControl),
        new PropertyMetadata(2d, (sender, _) => ((MusicResingRangeControl)sender).Render()));
    private readonly Canvas _canvas = new() { Height = 34, Focusable = false };
    private readonly Border _base = new() { Height = 5, CornerRadius = new(3) };
    private readonly Border _fill = new() { Height = 5, CornerRadius = new(3) };
    private readonly Border _position = new() { Height = 14, Width = 2, IsHitTestVisible = false };
    private readonly Thumb _first = Handle(), _last = Handle();
    private readonly Popup _notice = new() { Placement = PlacementMode.Top, StaysOpen = true, AllowsTransparency = true, IsHitTestVisible = false };
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _flash;
    private MusicResingSpan _dragOrigin;
    private double _dragX;
    private double _duration = 2, _positionSeconds;
    internal MusicResingSpan Span { get; private set; } = new(0, 2);
    internal bool IsTail => _flash && MusicFlashResingRange.IsTail(Span);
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
        _canvas.SizeChanged += (_, _) =>
        {
            Render();
            if (_notice.IsOpen) PositionNotice();
        };
        _first.DragStarted += BeginDrag;
        _last.DragStarted += BeginDrag;
        _first.DragDelta += (_, e) => Drag(false, e.HorizontalChange);
        _last.DragDelta += (_, e) => Drag(true, e.HorizontalChange);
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
        _notice.PlacementTarget = _canvas;
        _noticeTimer.Tick += (_, _) => HideNotice();
        IsVisibleChanged += (_, _) => { if (!IsVisible) HideNotice(); };
        IsEnabledChanged += (_, _) => { if (!IsEnabled) HideNotice(); };
        Unloaded += (_, _) => HideNotice();
        Content = _canvas;
    }

    internal void Configure(double duration, MusicResingSpan span, Func<string, string> localize, bool flash = false)
    {
        HideNotice();
        _duration = Math.Max(MusicResingSpan.MinimumSeconds, duration);
        _flash = flash;
        if (flash)
        {
            var text = MusicAudioUi.Text(14);
            text.Text = localize("Music.Resing.FlashLimit");
            text.TextWrapping = TextWrapping.Wrap;
            var bubble = new Border
            {
                Padding = new(14, 10, 14, 10), CornerRadius = new(9), BorderThickness = new(1),
                MaxWidth = 420, Child = text, IsHitTestVisible = false
            };
            bubble.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            bubble.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            AutomationProperties.SetAutomationId(bubble, "Music.Resing.FlashLimit");
            _notice.Child = bubble;
            AutomationProperties.SetHelpText(_first, text.Text);
            AutomationProperties.SetHelpText(_last, text.Text);
        }
        AutomationProperties.SetName(_first, localize("Music.Resing.Start"));
        AutomationProperties.SetName(_last, localize("Music.Resing.End"));
        Set(span, feedback: false);
    }

    internal void Set(MusicResingSpan span, bool feedback = true)
    {
        var minimum = MusicResingSpan.MinimumSeconds;
        var start = Math.Clamp(span.Start, 0, _duration - minimum);
        var end = Math.Clamp(Math.Max(span.End, start + minimum), start + minimum, _duration);
        var updated = new MusicResingSpan(start, end);
        if (_flash) updated = MusicFlashResingRange.Snap(updated, _duration);
        if (updated == Span) return;
        var wasTail = IsTail;
        var previousEnd = Span.End;
        Span = updated;
        SetValue(VisualEndProperty, updated.End);
        if (!IsTail || !feedback)
        {
            BeginAnimation(VisualEndProperty, null);
            HideNotice();
        }
        else if (!wasTail && IsVisible)
        {
            // Commit the logical range immediately. Both the fill and thumb follow one visual clock.
            if (SystemParameters.ClientAreaAnimation && previousEnd < updated.End)
                BeginAnimation(VisualEndProperty, new DoubleAnimation(previousEnd, updated.End, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
            PositionNotice();
            _notice.PopupAnimation = SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None;
            _notice.IsOpen = true;
            _noticeTimer.Start();
        }
        Render();
        Changed?.Invoke();
    }

    private void PositionNotice()
    {
        // Keep the hint near the crossing point in the track's own device-independent coordinates.
        if (_notice.Child is not FrameworkElement bubble) return;
        var width = Math.Min(bubble.MaxWidth, _canvas.ActualWidth);
        bubble.Width = width;
        var x = ToX(Span.Start + MusicFlashResingRange.MaximumSeconds);
        var left = Math.Clamp(x - width / 2, 0, _canvas.ActualWidth - width);
        _notice.PlacementRectangle = new Rect(left, 0, width, _canvas.ActualHeight);
    }

    private void HideNotice()
    {
        _noticeTimer.Stop();
        _notice.IsOpen = false;
    }

    internal void PlaybackPosition(double seconds)
    {
        _positionSeconds = seconds;
        Render();
    }

    private void BeginDrag(object sender, DragStartedEventArgs e)
    {
        _dragOrigin = Span;
        _dragX = Mouse.GetPosition(_canvas).X;
    }

    private void Drag(bool end, double delta)
    {
        // Thumb-relative DragDelta moves with the animated thumb. Anchor Flash gestures to the track instead.
        if (_flash)
            Move(_dragOrigin, end, (Mouse.GetPosition(_canvas).X - _dragX) / TrackWidth * _duration);
        else Move(Span, end, delta / TrackWidth * _duration);
    }

    private void Move(MusicResingSpan origin, bool end, double delta)
    {
        var minimum = MusicResingSpan.MinimumSeconds;
        var target = origin.End + delta;
        if (_flash && end && delta < 0 && MusicFlashResingRange.IsTail(origin))
            target = Math.Min(target, origin.Start + MusicFlashResingRange.MaximumSeconds);
        Set(end
            ? origin with { End = Math.Clamp(target, origin.Start + minimum, _duration) }
            : origin with { Start = Math.Clamp(origin.Start + delta, 0, origin.End - minimum) });
    }

    private void MoveKey(bool end, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right)) return;
        Move(Span, end, (e.Key == Key.Left ? -1 : 1) * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 0.1));
        e.Handled = true;
    }

    private double TrackWidth => Math.Max(1, _canvas.ActualWidth - 2 * HandleInset);
    private void Render()
    {
        var start = ToX(Span.Start);
        var end = ToX(Math.Max(Span.Start, (double)GetValue(VisualEndProperty)));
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
