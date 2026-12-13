using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using Brushes = System.Windows.Media.Brushes;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.PhotoNarrator;

internal sealed class NarratorFaceWindow : Window
{
    private static readonly string[] EyeStates = ["closed", "partly", "wide"];
    private readonly FeatureCanvas _canvas;
    private readonly Slider[] _sliders = new Slider[5];
    private readonly TextBox[] _numbers = new TextBox[5];
    private readonly CheckBox _eyeEnabled;
    private readonly StackPanel _fields;
    private readonly ComboBox _eyeState;
    private readonly ComboBox _part;
    private bool _sync;
    internal NarratorFace Face { get; private set; }

    internal NarratorFaceWindow(Window owner, BitmapSource source, NarratorFace suggestion, bool needsMouth,
        Func<string, string> l, Func<bool> dark)
    {
        Owner = owner;
        Face = suggestion with { Features = [.. suggestion.Features] };
        MusicWishUi.PrepareWindow(this, l("PhotoNarrator.Face"), "PhotoNarrator.Face.Window", 1040);
        Resources.MergedDictionaries.Insert(Resources.MergedDictionaries.Count - 1, owner.Resources);
        ShowInTaskbar = false;
        Height = 680;
        MinWidth = 740;
        MinHeight = 435;
        SourceInitialized += (_, _) => WindowTitleBarThemeService.Apply(this, dark());

        var root = new DockPanel { Margin = new(18) };
        Content = root;
        var hint = MusicWishUi.Text(l(needsMouth ? "PhotoNarrator.FaceHelpManual" : "PhotoNarrator.FaceHelp"));
        DockPanel.SetDock(hint, Dock.Top);
        root.Children.Add(hint);

        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var cancel = MusicWishUi.Button(l("PhotoNarrator.Cancel"), "PhotoNarrator.Face.Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        var apply = MusicWishUi.Button(l("PhotoNarrator.FaceConfirm"), "PhotoNarrator.Face.Apply", () => DialogResult = true);
        apply.IsEnabled = !needsMouth;
        apply.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        if (apply.Content is TextBlock caption)
            caption.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground") { Source = apply });
        actions.Children.Add(apply);

        var side = new StackPanel { Margin = new(10, 0, 0, 0) };
        var scroll = new ScrollViewer { Width = 328, Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        DockPanel.SetDock(scroll, Dock.Right);
        root.Children.Add(scroll);

        _part = new ComboBox { ItemsSource = new[] { l("PhotoNarrator.Mouth"), l("PhotoNarrator.LeftEye"), l("PhotoNarrator.RightEye") } };
        AutomationProperties.SetAutomationId(_part, "PhotoNarrator.Face.Feature");
        side.Children.Add(_part);
        _eyeEnabled = MusicWishUi.Check(l("PhotoNarrator.AnimateEye"), false, value =>
        {
            if (!_sync) Update(Current with { Enabled = value });
        });
        AutomationProperties.SetAutomationId(_eyeEnabled, "PhotoNarrator.Face.AnimateEye");
        side.Children.Add(_eyeEnabled);

        _fields = new StackPanel();
        side.Children.Add(_fields);
        AddField(0, "Horizontal", 0, source.PixelWidth - 1, l);
        AddField(1, "Vertical", 0, source.PixelHeight - 1, l);
        var limit = Math.Max(32, Math.Min(source.PixelWidth, source.PixelHeight) / 2);
        AddField(2, "FeatureWidth", 3, limit, l);
        AddField(3, "FeatureHeight", 3, limit, l);
        AddField(4, "Angle", -180, 180, l);

        side.Children.Add(MusicWishUi.Text(l("PhotoNarrator.EyeState")));
        _eyeState = new ComboBox { ItemsSource = EyeStates.Select(state => l("PhotoNarrator.EyeState." + state)).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(EyeStates, Face.EyeState)) };
        AutomationProperties.SetAutomationId(_eyeState, "PhotoNarrator.Face.EyeState");
        _eyeState.SelectionChanged += (_, _) =>
        {
            if (_eyeState.SelectedIndex >= 0) Face = Face with { EyeState = EyeStates[_eyeState.SelectedIndex] };
        };
        side.Children.Add(_eyeState);

        side.Children.Add(MusicWishUi.Text(l("PhotoNarrator.FaceZoom")));
        var zoom = new Slider { Minimum = 1, Maximum = 8, Value = 1, SmallChange = .25, LargeChange = 1 };
        AutomationProperties.SetAutomationId(zoom, "PhotoNarrator.Face.Zoom");
        side.Children.Add(zoom);

        _canvas = new FeatureCanvas(source, (x, y) =>
        {
            Update(Current with { X = x, Y = y, Enabled = true });
            if (_part.SelectedIndex == 0 && !apply.IsEnabled)
            {
                apply.IsEnabled = true;
                hint.Text = l("PhotoNarrator.FaceHelp");
            }
        });
        var border = new Border { Child = _canvas, BorderThickness = new(1), ClipToBounds = true };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.SetResourceReference(Border.BackgroundProperty, "SecondaryButtonBackgroundBrush");
        root.Children.Add(border);
        zoom.ValueChanged += (_, _) => { _canvas.Zoom = zoom.Value; _canvas.InvalidateVisual(); };
        _part.SelectionChanged += (_, _) => Refresh();
        _part.SelectedIndex = 0;
    }

    private NarratorFeature Current => Face.Features[_part.SelectedIndex];

    private void AddField(int index, string key, double min, double max, Func<string, string> l)
    {
        var row = new Grid { Margin = new(0, 4, 0, 0) };
        row.ColumnDefinitions.Add(new() { Width = new(109) });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new(59) });
        var label = l("PhotoNarrator." + key);
        row.Children.Add(MusicWishUi.Text(label));
        var slider = _sliders[index] = new Slider { Minimum = min, Maximum = max, SmallChange = 1, LargeChange = 5,
            Margin = new(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var number = _numbers[index] = new TextBox { Padding = new(4), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, label);
        AutomationProperties.SetName(number, label);
        AutomationProperties.SetAutomationId(slider, "PhotoNarrator.Face." + key);
        AutomationProperties.SetAutomationId(number, "PhotoNarrator.Face." + key + ".Value");
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(number, 2);
        row.Children.Add(slider);
        row.Children.Add(number);
        _fields.Children.Add(row);

        void Change(double value) => Update(index switch
        {
            0 => Current with { X = value },
            1 => Current with { Y = value },
            2 => Current with { Width = value },
            3 => Current with { Height = value },
            _ => Current with { Angle = value }
        });
        void Commit()
        {
            if (_sync || !number.IsEnabled) return;
            if (double.TryParse(number.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && double.IsFinite(value))
                Change(Math.Clamp(value, min, max));
            else Refresh();
        }
        slider.ValueChanged += (_, _) => { if (!_sync) Change(Math.Round(slider.Value, 1)); };
        number.LostKeyboardFocus += (_, _) => Commit();
        number.KeyDown += (_, args) => { if (args.Key == Key.Enter) { Commit(); args.Handled = true; } };
    }

    private void Update(NarratorFeature feature)
    {
        Face.Features[_part.SelectedIndex] = feature;
        Refresh();
    }

    private void Refresh()
    {
        if (_part.SelectedIndex < 0) return;
        _sync = true;
        try
        {
            _eyeEnabled.Visibility = _part.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
            _eyeEnabled.IsChecked = Current.Enabled;
            _fields.IsEnabled = Current.Enabled;
            _eyeState.IsEnabled = Face.Features.Skip(1).Any(eye => eye.Enabled);
            double[] values = [Current.X, Current.Y, Current.Width, Current.Height, Current.Angle];
            for (var i = 0; i < values.Length; i++)
            {
                _sliders[i].Value = values[i];
                _numbers[i].Text = values[i].ToString("0.#", CultureInfo.CurrentCulture);
            }
            _canvas.Show(Face.Features, _part.SelectedIndex);
        }
        finally { _sync = false; }
    }

    private sealed class FeatureCanvas(BitmapSource source, Action<double, double> place) : FrameworkElement
    {
        private readonly Pen _outline = new(Brushes.Black, 4);
        private readonly Pen _active = new(Brushes.DeepSkyBlue, 2);
        private readonly Pen _inactive = new(Brushes.White, 1.5);
        private NarratorFeature[] _features = [];
        private int _selected;
        private Rect _image;
        private double _scale;
        internal double Zoom { get; set; } = 1;

        internal void Show(NarratorFeature[] features, int selected)
        {
            _features = features;
            _selected = selected;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var host = new Rect(RenderSize);
            dc.DrawRectangle(Brushes.Transparent, null, host);
            if (host.IsEmpty || host.Width < 1 || host.Height < 1 || _features.Length == 0) return;
            _scale = Math.Min(host.Width / source.PixelWidth, host.Height / source.PixelHeight) * Zoom;
            var width = source.PixelWidth * _scale;
            var height = source.PixelHeight * _scale;
            var focus = _features[_selected];
            var x = width > host.Width ? Math.Clamp(host.Width / 2 - focus.X * _scale, host.Width - width, 0) : (host.Width - width) / 2;
            var y = height > host.Height ? Math.Clamp(host.Height / 2 - focus.Y * _scale, host.Height - height, 0) : (host.Height - height) / 2;
            _image = new Rect(x, y, width, height);
            dc.DrawImage(source, _image);
            for (var i = 0; i < _features.Length; i++)
            {
                var mark = _features[i];
                if (!mark.Enabled) continue;
                var center = new Point(x + mark.X * _scale, y + mark.Y * _scale);
                var pen = i == _selected ? _active : _inactive;
                dc.PushTransform(new RotateTransform(mark.Angle, center.X, center.Y));
                dc.DrawEllipse(null, _outline, center, mark.Width * _scale / 2, mark.Height * _scale / 2);
                dc.DrawEllipse(null, pen, center, mark.Width * _scale / 2, mark.Height * _scale / 2);
                if (i == _selected) dc.DrawEllipse(pen.Brush, null, center, 2, 2);
                dc.Pop();
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var point = e.GetPosition(this);
            if (_scale <= 0 || !_image.Contains(point)) return;
            place(Math.Round(Math.Clamp((point.X - _image.X) / _scale, 0, source.PixelWidth - 1), 1),
                Math.Round(Math.Clamp((point.Y - _image.Y) / _scale, 0, source.PixelHeight - 1), 1));
            e.Handled = true;
        }
    }
}
