using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services.SongClip;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

internal sealed class SongClipFrameStrip : DockPanel
{
    private const int CellWidth = 68;
    private readonly StackPanel _cells = new() { Orientation = Orientation.Horizontal, ClipToBounds = true };
    private readonly Button _previous, _next, _follow;
    private readonly SongClipFrameHistory _history;
    private readonly Func<SongClipPreviewFrame, string> _caption;
    private readonly Action<int> _choose;
    private readonly Action _scrolled;
    private int _first;
    private int _selected = -1;
    private int _count;
    private bool _manual, _keepSelection;
    internal bool CanReturn => _follow.IsEnabled;
    private int Capacity => Math.Max(1, (int)(_cells.ActualWidth / CellWidth));

    internal SongClipFrameStrip(SongClipFrameHistory history, Func<string, string> l,
        Func<SongClipPreviewFrame, string> caption, Action<int> choose, Action follow, Action scrolled)
    {
        _history = history;
        _caption = caption;
        _choose = choose;
        _scrolled = scrolled;
        Visibility = Visibility.Collapsed;
        Height = 44;
        Margin = new(8, 5, 8, 0);
        AutomationProperties.SetAutomationId(this, "SongClip.Frames");
        _previous = Command("Earlier", "‹", () => Move(-Capacity));
        _next = Command("Later", "›", () => Move(Capacity));
        _follow = Command("Follow", "↦", follow);
        SetDock(_follow, Dock.Right);
        SetDock(_next, Dock.Right);
        Children.Add(_previous);
        Children.Add(_follow);
        Children.Add(_next);
        Children.Add(_cells);
        _cells.SizeChanged += (_, _) => Render();
        PreviewMouseWheel += (_, e) => { Move(e.Delta > 0 ? -1 : 1); e.Handled = true; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right)
            {
                Move(e.Key == Key.Left ? -1 : 1);
                e.Handled = true;
            }
        };

        Button Command(string key, string symbol, Action run)
        {
            var title = l("SongClip.Watch." + key);
            var button = new Button { Content = symbol, ToolTip = title, FontSize = 20, MinWidth = 0, MinHeight = 0,
                Padding = new(0), Margin = new(2), Width = 30 };
            AutomationProperties.SetName(button, title);
            AutomationProperties.SetAutomationId(button, "SongClip.Frames." + key);
            button.Click += (_, _) => run();
            return button;
        }
    }

    private void Move(int delta)
    {
        _manual = true;
        _keepSelection = false;
        _first = Math.Clamp(_first + delta, 0, Math.Max(0, _count - Capacity));
        _scrolled();
    }

    internal void Update(int count, int selected, bool timingManual, bool finished, string back, bool follow = false)
    {
        _count = count;
        Width = 102d + CellWidth * count;
        Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count == 0)
        {
            _cells.Children.Clear();
            _manual = false;
            _selected = -1;
            _first = 0;
            return;
        }
        if (follow) _manual = false;
        if (selected >= 0) _manual = true;
        if (_selected != selected) _keepSelection = selected >= 0;
        _selected = selected;
        _follow.IsEnabled = _manual || timingManual || selected >= 0;
        _follow.ToolTip = back;
        AutomationProperties.SetName(_follow, back);
        _follow.Content = finished && selected >= 0 ? "▶" : "↦";
        Render();
    }

    private void Render()
    {
        if (_count == 0 || _cells.ActualWidth < 1) return;
        var lastPage = Math.Max(0, _count - Capacity);
        _first = _manual ? Math.Min(_first, lastPage) : lastPage;
        if (_keepSelection && _selected >= 0)
            _first = Math.Clamp(_first, Math.Max(0, _selected - Capacity + 1), _selected);
        _previous.IsEnabled = _first > 0;
        _next.IsEnabled = _first < lastPage;
        var length = Math.Min(Capacity, _count - _first);
        while (_cells.Children.Count > length) _cells.Children.RemoveAt(length);
        var visible = _cells.Children.OfType<Button>().Where(b => b.Tag is int)
            .ToDictionary(b => (int)b.Tag, b => ((Image)((Border)b.Content).Child).Source);
        for (var i = 0; i < length; i++)
        {
            if (i == _cells.Children.Count) _cells.Children.Add(CreateCell());
            var button = (Button)_cells.Children[i];
            var index = _first + i;
            var frame = _history[index];
            var border = (Border)button.Content;
            border.BorderBrush = _selected == index ? Brushes.Gold
                : index == _count - 1 ? Brushes.MediumSeaGreen : Brushes.Transparent;
            if (button.Tag is int shown && shown == index) continue;
            button.Tag = index;
            var start = index == 0 || _history[index - 1].Scene != frame.Scene;
            button.BorderBrush = start ? Brushes.CornflowerBlue : Brushes.Transparent;
            var image = (Image)border.Child;
            image.Source = visible.GetValueOrDefault(index) ?? frame.Image;
            var name = _caption(frame);
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetAutomationId(button, "SongClip.Frame." + index);
            button.ToolTip = name;
        }
    }

    private Button CreateCell()
    {
        var image = new Image { Stretch = Stretch.Uniform };
        var border = new Border { Child = image, BorderThickness = new(2), Background = Brushes.Black };
        var button = new Button { Content = border, Style = null, Width = CellWidth, Padding = new(0),
            Margin = new(0), BorderThickness = new(3, 0, 0, 0), Background = Brushes.Transparent,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        button.Click += (_, _) => { if (button.Tag is int index) _choose(index); };
        return button;
    }
}
