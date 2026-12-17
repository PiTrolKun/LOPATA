using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Slider = System.Windows.Controls.Slider;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly CheckBox _ultraToggle = new();
    private readonly Slider _ultraSlider = new()
    {
        Minimum = 1, Maximum = 4, Value = 2, TickFrequency = 1, IsSnapToTickEnabled = true,
        IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 1
    };
    private readonly DockPanel _ultraPanel = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left, Margin = new(3, 0, 8, 0)
    };
    private readonly List<UltraStop> _ultraStops = [];
    private Button _modelDownload = null!, _ultraRetry = null!, _ultraHelp = null!;
    private bool _syncingUltra;
    private int _hoveredStop = -1;

    private sealed record UltraStop(Border Pill, TextBlock Name, Border Point, SolidColorBrush Color);

    private FrameworkElement BuildUltraToggle()
    {
        _ultraToggle.Content = new TextBlock { Text = _l("SongClip.Ultra.Legacy") };
        _ultraToggle.SetResourceReference(StyleProperty, "SongClipUltraToggle");
        _ultraToggle.Margin = new(4, 2, 8, 2);
        AutomationProperties.SetAutomationId(_ultraToggle, "SongClip.Ultra.Toggle");
        AutomationProperties.SetName(_ultraToggle, SongClipUltra.Title);
        _ultraToggle.Click += async (_, _) => await ToggleUltraAsync();
        return new Viewbox
        {
            HorizontalAlignment = HorizontalAlignment.Left, StretchDirection = StretchDirection.DownOnly,
            Child = _ultraToggle
        };
    }

    private FrameworkElement BuildUltraSlider()
    {
        _ultraHelp = Button("Ultra.Help", OpenUltraHelp, "Ultra.Help");
        _ultraHelp.ToolTip = _ultraHelp.Content;
        _ultraHelp.Content = "?";
        _ultraHelp.Margin = new(8, 2, 2, 2);
        _ultraHelp.Padding = new(6, 2, 6, 2);
        _ultraHelp.MinHeight = _ultraHelp.MinWidth = 34;
        DockPanel.SetDock(_ultraHelp, Dock.Right);
        _ultraPanel.Children.Add(_ultraHelp);

        var stops = new UniformGrid { Rows = 1, Columns = 4 };
        foreach (var color in new[] { Color.FromRgb(64, 217, 148), Color.FromRgb(255, 215, 72),
            Color.FromRgb(255, 156, 63), Color.FromRgb(255, 99, 114) })
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var point = new Border
            {
                Width = 12, Height = 12, CornerRadius = new(6), Background = brush,
                VerticalAlignment = VerticalAlignment.Center
            };
            var name = new TextBlock
            {
                Text = _l(SongClipUltra.NameKey(SongClipUltra.Profiles[_ultraStops.Count])),
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap,
                FontWeight = FontWeights.SemiBold, Margin = new(6, 0, 0, 0)
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(point);
            row.Children.Add(name);
            var pill = new Border
            {
                Child = new Viewbox { Child = row, StretchDirection = StretchDirection.DownOnly },
                Margin = new(1), Padding = new(6, 3, 6, 3), CornerRadius = new(7), BorderThickness = new(1)
            };
            stops.Children.Add(pill);
            _ultraStops.Add(new(pill, name, point, brush));
        }

        _ultraSlider.SetResourceReference(StyleProperty, "SongClipUltraSlider");
        AutomationProperties.SetAutomationId(_ultraSlider, "SongClip.Ultra.Slider");
        _ultraSlider.Tag = stops;
        _ultraSlider.MouseMove += (_, e) =>
        {
            if (stops.ActualWidth > 0)
                HoverUltraStop(Math.Clamp((int)(4 * e.GetPosition(stops).X / stops.ActualWidth), 0, 3));
        };
        _ultraSlider.MouseLeave += (_, _) => HoverUltraStop(-1);
        _ultraSlider.ValueChanged += (_, e) => ChangeUltraStop(e.NewValue);
        _ultraPanel.Children.Add(_ultraSlider);
        return _ultraPanel;
    }

    private void HoverUltraStop(int position)
    {
        if (_hoveredStop == position) return;
        _hoveredStop = position;
        PaintUltraStops();
    }

    private void PaintUltraStops()
    {
        var current = (int)_ultraSlider.Value - 1;
        for (var index = 0; index < _ultraStops.Count; index++)
        {
            var stop = _ultraStops[index];
            var selected = index == current;
            var hover = index == _hoveredStop;
            stop.Name.Visibility = selected || hover ? Visibility.Visible : Visibility.Collapsed;
            stop.Point.BorderThickness = new Thickness(selected ? 3 : 0);
            stop.Point.BorderBrush = System.Windows.Media.Brushes.Black;
            stop.Pill.BorderBrush = selected || hover ? stop.Color : null;
            if (selected)
            {
                stop.Name.Foreground = System.Windows.Media.Brushes.Black;
                stop.Pill.Background = stop.Color;
            }
            else
            {
                stop.Name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                if (hover) stop.Pill.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                else stop.Pill.Background = null;
            }
        }
        AutomationProperties.SetName(_ultraSlider, SongClipUltra.Title + " · " + _ultraStops[current].Name.Text);
    }

    private void RefreshUltraSelection()
    {
        _ultraToggle.IsChecked = IsUltra;
        var selected = IsUltra && SongClipUltraSwitch.Supported(_project.Settings.Deno);
        _ultraPanel.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        if (!selected) return;
        _syncingUltra = true;
        try
        {
            _ultraSlider.Value = 1 + Array.IndexOf(SongClipUltra.Profiles, _project.Settings.Deno!.UltraProfile);
            _hoveredStop = -1;
            PaintUltraStops();
        }
        finally { _syncingUltra = false; }
    }

    private void ChangeUltraStop(double value)
    {
        if (_syncingUltra || _loading || !IsUltra) return;
        var current = _project.Settings.Deno!;
        if (_busy || _openingScreenwriter || OwnOperation || ScriptOperation is not null || !SongClipUltraSwitch.Supported(current))
        {
            RefreshUltraSelection();
            return;
        }
        var position = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        if (value != position) { _ultraSlider.Value = position; return; }
        var profile = SongClipUltra.Profiles[position - 1];
        _project.Settings.Deno = SongClipUltra.Create(profile, current.Width, current.Height, current.LipSync);
        PaintUltraStops();
        if (Checkpoint()) return;
        _project.Settings.Deno = _project.UltraSettings = current;
        RefreshUltraSelection();
    }
}
