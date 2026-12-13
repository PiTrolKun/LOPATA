using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Services.PhotoNarrator;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.PhotoNarrator;

internal sealed class NarratorLayerEditor : Expander
{
    private readonly Slider[] _sliders = new Slider[4];
    private readonly TextBox[] _numbers = new TextBox[4];
    private readonly CheckBox _mirror;
    private readonly TextBlock _file;
    private readonly StackPanel _geometry;
    private bool _sync;
    private int _width = 720, _height = 1080;
    internal NarratorLayer Layer { get; }
    internal NarratorTransform Transform { get; private set; } = new();
    internal event Action<NarratorTransform>? TransformChanged;

    internal NarratorLayerEditor(NarratorLayer role, Func<string, string> l, Action choose, Action clear)
    {
        Layer = role;
        SetResourceReference(StyleProperty, typeof(Expander));
        Margin = new(0, 0, 0, 7);
        AutomationProperties.SetAutomationId(this, "PhotoNarrator.Layer." + role);
        var title = MusicWishUi.Text(l("PhotoNarrator." + role));
        title.FontWeight = FontWeights.SemiBold;
        _file = MusicWishUi.Text(l("PhotoNarrator.NoFile"));
        _file.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _file.TextTrimming = TextTrimming.CharacterEllipsis;
        _file.TextWrapping = TextWrapping.NoWrap;
        var header = new DockPanel();
        title.Margin = new(0, 0, 14, 0);
        _file.Margin = new(0);
        header.Children.Add(title);
        header.Children.Add(_file);
        Header = header;
        var body = new StackPanel();
        var files = new WrapPanel();
        files.Children.Add(MusicWishUi.Button(l("PhotoNarrator.ChooseImage"), "PhotoNarrator.Choose." + role, choose));
        if (role != NarratorLayer.Portrait)
            files.Children.Add(MusicWishUi.Button(l("PhotoNarrator.Remove"), "PhotoNarrator.Remove." + role, clear));
        body.Children.Add(files);
        _geometry = new StackPanel { IsEnabled = false, Margin = new(0, 7, 0, 0) };
        body.Children.Add(_geometry);
        var fields = new[] { "Horizontal", "Vertical", "Scale", "Angle" };
        for (var index = 0; index < fields.Length; index++)
            _geometry.Children.Add(BuildRow(index, fields[index], l));

        var footer = new DockPanel { Margin = new(0, 6, 0, 0) };
        var reset = MusicWishUi.Button(l("PhotoNarrator.ResetLayer"), "PhotoNarrator.Reset." + role, () => Set(new()));
        DockPanel.SetDock(reset, Dock.Right);
        footer.Children.Add(reset);
        _mirror = MusicWishUi.Check(l("PhotoNarrator.Mirror"), false, value =>
        {
            if (!_sync) Set(Transform with { Mirror = value });
        });
        _mirror.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(_mirror, "PhotoNarrator.Mirror." + role);
        footer.Children.Add(_mirror);
        _geometry.Children.Add(footer);
        Content = body;
        Set(new());
    }

    private Grid BuildRow(int index, string field, Func<string, string> l)
    {
        var row = new Grid { Margin = new(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new() { Width = new(137) });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new(73) });
        var title = MusicWishUi.Text(l("PhotoNarrator." + field));
        title.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(title);
        var slider = _sliders[index] = new Slider
        {
            SmallChange = 1, LargeChange = index < 2 ? 10 : 5, TickFrequency = 1,
            IsSnapToTickEnabled = true, Margin = new(4, 0, 8, 0)
        };
        AutomationProperties.SetName(slider, title.Text);
        AutomationProperties.SetAutomationId(slider, $"PhotoNarrator.{Layer}.{field}");
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        var value = _numbers[index] = new TextBox { Padding = new(4, 5, 4, 5), HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(value, title.Text + " " + l("PhotoNarrator.Value"));
        AutomationProperties.SetAutomationId(value, $"PhotoNarrator.{Layer}.{field}.Value");
        Grid.SetColumn(value, 2);
        row.Children.Add(value);
        slider.ValueChanged += (_, _) =>
        {
            if (!_sync) Set(With(index, slider.Value));
        };
        void Commit()
        {
            var raw = value.Text.TrimEnd('%', '°').Trim().Replace('−', '-');
            if (double.TryParse(raw, CultureInfo.CurrentCulture, out var next) && double.IsFinite(next))
                Set(With(index, Math.Clamp(next, slider.Minimum, slider.Maximum)));
            else WriteValue(index, slider.Value);
        }
        value.LostKeyboardFocus += (_, _) => Commit();
        value.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        return row;
    }

    private NarratorTransform With(int i, double value) => i switch
    {
        0 => Transform with { X = value },
        1 => Transform with { Y = value },
        2 => Transform with { Scale = value },
        _ => Transform with { Angle = value }
    };

    internal void SetFile(NarratorImage? image, string empty)
    {
        _file.Text = image?.Name ?? empty;
        _file.ToolTip = image?.Name;
        _geometry.IsEnabled = image is not null;
        Set(new());
    }

    internal void ResizeCanvas(int width, int height)
    {
        _width = width;
        _height = height;
        Set(Transform);
    }

    internal void Set(NarratorTransform value)
    {
        _sync = true;
        try
        {
            var extent = Math.Max(1d, value.Scale / 100);
            var x = Math.Max(_width * extent, Math.Abs(value.X));
            var y = Math.Max(_height * extent, Math.Abs(value.Y));
            double[] values = [value.X, value.Y, value.Scale, value.Angle];
            double[] bounds = [x, y, 2000, 180];
            for (var i = 0; i < _sliders.Length; i++)
            {
                var slider = _sliders[i];
                slider.Minimum = i == 2 ? 1 : -bounds[i];
                slider.Maximum = bounds[i];
                slider.Value = values[i];
                WriteValue(i, values[i]);
            }
            _mirror.IsChecked = value.Mirror;
            Transform = value;
        }
        finally { _sync = false; }
        TransformChanged?.Invoke(value);
    }

    private void WriteValue(int index, double value) =>
        _numbers[index].Text = value.ToString("0.#", CultureInfo.CurrentCulture) + (index == 2 ? "%" : index == 3 ? "°" : "");
}
