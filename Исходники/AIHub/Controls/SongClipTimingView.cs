using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using ScrollEventHandler = System.Windows.Controls.Primitives.ScrollEventHandler;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Services.SongClip;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using RichTextBox = System.Windows.Controls.RichTextBox;

namespace AIHub.Controls;

// The editable LRC remains untouched under this read-only projection.
internal sealed class SongClipTimingView : RichTextBox
{
    private static readonly SolidColorBrush Gold = Paint(255, 255, 197, 35);
    private static readonly SolidColorBrush Tint = Paint(35, 255, 201, 60);
    private readonly DispatcherTimer _move = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
    private Paragraph[] _rows = [];
    private SongClipTimingHighlight? _highlight;
    private double _target;
    private bool _manual;
    private int _navigation;
    internal Action? Scrolled { get; set; }
    internal bool Manual => _manual;
    internal void ResumeFollowing() => _manual = false;

    internal SongClipTimingView()
    {
        AutomationProperties.SetAutomationId(this, "SongClip.Timings.Follow");
        Visibility = Visibility.Collapsed;
        IsReadOnly = true;
        IsUndoEnabled = false;
        IsDocumentEnabled = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SetResourceReference(BackgroundProperty, "InputBrush");
        SetResourceReference(BorderBrushProperty, "LineBrush");
        Padding = new(2);
        PreviewMouseWheel += (_, _) => ManualScroll();
        PreviewTouchMove += (_, _) => ManualScroll();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.PageDown or Key.PageUp or Key.Up or Key.Down or Key.Home or Key.End) ManualScroll();
        };
        AddHandler(ScrollBar.ScrollEvent, new ScrollEventHandler((_, _) => ManualScroll()), true);
        _move.Tick += (_, _) =>
        {
            var gap = _target - VerticalOffset;
            if (Math.Abs(gap) <= 2 || !IsVisible || _target > ExtentHeight - ViewportHeight + 1)
            {
                _move.Stop();
                ScrollToVerticalOffset(_target);
            }
            else ScrollToVerticalOffset(VerticalOffset + gap * .5);
        };
        SizeChanged += (_, _) => Center();
        IsVisibleChanged += (_, _) => { if (IsVisible) Center(); else _move.Stop(); };
    }

    private static SolidColorBrush Paint(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private void ManualScroll()
    {
        _navigation++;
        _move.Stop();
        _manual = true;
        Scrolled?.Invoke();
    }

    internal void Reset(string[] rows)
    {
        _navigation++;
        _move.Stop();
        _manual = false;
        _highlight = null;
        _rows = rows.Select(text => new Paragraph(new Run(text))
        {
            Margin = new(0), Padding = new(3, 1, 3, 1), BorderThickness = new(2),
            BorderBrush = Brushes.Transparent
        }).ToArray();
        var document = new FlowDocument { PagePadding = new(2) };
        foreach (var row in _rows) document.Blocks.Add(row);
        Document = document;
    }

    internal void Show(SongClipTimingHighlight highlight, bool jump = false, bool follow = false)
    {
        if (follow) _manual = false;
        if (_highlight != highlight)
        {
            _highlight = highlight;
            var active = highlight.Active.ToHashSet();
            var past = highlight.Past.ToHashSet();
            var foreground = Foreground as SolidColorBrush;
            var green = foreground?.Color.R < 140 ? Paint(255, 50, 119, 86) : Paint(255, 119, 180, 147);
            for (var i = 0; i < _rows.Length; i++)
            {
                var row = _rows[i];
                var current = active.Contains(i);
                var before = highlight.Before == i;
                var after = highlight.After == i;
                row.BorderThickness = before ? new(0, 2, 0, 0) : after ? new(0, 0, 0, 2) : new(2);
                row.Padding = before ? new(5, 1, 5, 3) : after ? new(5, 3, 5, 1) : new(3, 1, 3, 1);
                row.BorderBrush = current || before || after ? Gold : Brushes.Transparent;
                row.Background = current ? Tint : Brushes.Transparent;
                if (!current && past.Contains(i)) row.Foreground = green;
                else row.ClearValue(ForegroundProperty);
            }
        }
        Center(jump || follow);
    }

    private void Center(bool force = false)
    {
        _move.Stop();
        var ticket = ++_navigation;
        if (!IsVisible || _manual && !force || _highlight?.Target is not int first) return;
        var last = _highlight.Active.LastOrDefault(first);
        Dispatcher.InvokeAsync(() =>
        {
            if (_navigation != ticket || !IsVisible || first >= _rows.Length || last >= _rows.Length) return;
            var top = _rows[first].ContentStart.GetCharacterRect(LogicalDirection.Forward);
            var bottom = _rows[last].ContentEnd.GetCharacterRect(LogicalDirection.Backward);
            if (top.IsEmpty || bottom.IsEmpty) return;
            var anchor = _highlight.Before.HasValue ? top.Top : _highlight.After.HasValue ? bottom.Bottom
                : bottom.Bottom - top.Top > ViewportHeight ? top.Top + ViewportHeight / 2 - 5 : (top.Top + bottom.Bottom) / 2;
            _target = Math.Clamp(VerticalOffset + anchor - ViewportHeight / 2, 0, Math.Max(0, ExtentHeight - ViewportHeight));
            if (force) ScrollToVerticalOffset(_target);
            else _move.Start();
        }, DispatcherPriority.Loaded);
    }
}
