using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SkiaSharp;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;

namespace AIHub.Controls.ProfessionalImages;

internal sealed class ProfessionalImagePalette : Border
{
    private const int Diameter = 192;
    private const int Radius = Diameter / 2;
    private const int Inset = 8;
    private const int Center = Radius + Inset;
    private static readonly Lazy<BitmapSource> WheelImage = new(CreateWheelImage);
    internal static DrawingBrush Checkerboard { get; } = CreateCheckerboard();

    private readonly Canvas _wheel = new() { Width = Center * 2, Height = Center * 2,
        Focusable = true, Background = Brushes.Transparent };
    private readonly Grid _marker = new() { Width = 13, Height = 13, IsHitTestVisible = false };
    private readonly Slider _brightness = new() { Maximum = 100, SmallChange = 1, LargeChange = 10 };
    private readonly Slider _transparency = new() { Maximum = 100, SmallChange = 1, LargeChange = 10 };
    private readonly TextBlock _brightnessValue = new(), _transparencyValue = new(), _hex = new();
    private readonly Border _sample = new() { CornerRadius = new(3) };
    private readonly Action<Color> _changed;
    private float _hue, _saturation;
    private Color _color;
    private bool _synchronizing;

    internal ProfessionalImagePalette(Func<string, string> localize, Action<Color> changed)
    {
        _changed = changed;
        BorderThickness = new(1);
        CornerRadius = new(8);
        Padding = new(12);
        SetResourceReference(BackgroundProperty, "PanelBrush");
        SetResourceReference(BorderBrushProperty, "LineBrush");
        SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);

        var content = new StackPanel { Width = 224 };
        Child = content;
        var image = new Image { Source = WheelImage.Value, Width = Diameter, Height = Diameter, IsHitTestVisible = false };
        Canvas.SetLeft(image, Inset);
        Canvas.SetTop(image, Inset);
        _wheel.Children.Add(image);
        _marker.Children.Add(new Ellipse { Stroke = Brushes.Black, StrokeThickness = 2 });
        _marker.Children.Add(new Ellipse { Stroke = Brushes.White, StrokeThickness = 1, Margin = new(2) });
        _wheel.Children.Add(_marker);
        _wheel.ToolTip = localize("PaletteWheelHint");
        AutomationProperties.SetName(_wheel, localize("PaletteWheel"));
        AutomationProperties.SetHelpText(_wheel, (string)_wheel.ToolTip);
        AutomationProperties.SetAutomationId(_wheel, "ProfessionalImage.PaletteWheel");
        _wheel.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        content.Children.Add(_wheel);

        AddSlider(_brightness, _brightnessValue, "PaletteBrightness");
        AddSlider(_transparency, _transparencyValue, "PaletteTransparency");
        _transparency.ToolTip = localize("PaletteTransparencyHint");
        AutomationProperties.SetHelpText(_transparency, (string)_transparency.ToolTip);
        var sample = new Border { Background = Checkerboard, CornerRadius = new(3), Width = 52, Height = 22,
            Child = _sample, Margin = new(0, 0, 8, 0) };
        _hex.VerticalAlignment = VerticalAlignment.Center;
        var preview = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new(0, 6, 0, 0) };
        preview.Children.Add(sample);
        preview.Children.Add(_hex);
        content.Children.Add(preview);

        _wheel.MouseLeftButtonDown += (_, e) =>
        {
            var offset = e.GetPosition(_wheel) - new Point(Center, Center);
            if (offset.Length > Radius) return;
            _wheel.Focus();
            _wheel.CaptureMouse();
            Pick(offset);
            e.Handled = true;
        };
        _wheel.MouseMove += (_, e) =>
        {
            if (_wheel.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
                Pick(e.GetPosition(_wheel) - new Point(Center, Center));
        };
        _wheel.MouseLeftButtonUp += (_, e) =>
        {
            if (!_wheel.IsMouseCaptured) return;
            Pick(e.GetPosition(_wheel) - new Point(Center, Center));
            _wheel.ReleaseMouseCapture();
            e.Handled = true;
        };
        _wheel.KeyDown += (_, e) =>
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 3;
            var offset = e.Key switch
            {
                Key.Left => new Vector(-step, 0),
                Key.Right => new Vector(step, 0),
                Key.Up => new Vector(0, -step),
                Key.Down => new Vector(0, step),
                _ => default
            };
            if (offset.LengthSquared == 0) return;
            Pick(MarkerOffset() + offset);
            e.Handled = true;
        };
        _brightness.ValueChanged += (_, _) => { if (!_synchronizing) ApplyHsv(); };
        _transparency.ValueChanged += (_, _) =>
        {
            if (!_synchronizing) Show(Color.FromArgb(Alpha(), _color.R, _color.G, _color.B), publish: true);
        };

        void AddSlider(Slider slider, TextBlock value, string key)
        {
            var label = new TextBlock { Text = localize(key) };
            var row = new DockPanel { Margin = new(0, 2, 0, 1) };
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
            row.Children.Add(label);
            AutomationProperties.SetLabeledBy(slider, label);
            AutomationProperties.SetAutomationId(slider, "ProfessionalImage." + key);
            slider.IsMoveToPointEnabled = true;
            content.Children.Add(row);
            content.Children.Add(slider);
        }
    }

    internal void SelectColor(Color color)
    {
        new SKColor(color.R, color.G, color.B).ToHsv(out var hue, out var saturation, out var brightness);
        if (saturation > 0) _hue = hue;
        if (brightness > 0) _saturation = saturation;
        _synchronizing = true;
        _brightness.Value = brightness;
        if (Alpha() != color.A) _transparency.Value = (255 - color.A) * (100d / 255);
        _synchronizing = false;
        Show(color, publish: false);
    }

    internal void FocusWheel() => _wheel.Focus();

    private void Pick(Vector offset)
    {
        if (offset.LengthSquared > 0) _hue = Angle(offset.X, offset.Y);
        _saturation = (float)Math.Min(100, offset.Length * (100d / Radius));
        ApplyHsv();
    }

    private void ApplyHsv()
    {
        Show(HsvColor(_hue, _saturation, (float)_brightness.Value, Alpha()), publish: true);
    }

    private byte Alpha() => (byte)Math.Round((100 - _transparency.Value) * 255 / 100);

    private Vector MarkerOffset()
    {
        var (sin, cos) = Math.SinCos(_hue * (Math.PI / 180));
        return new Vector(-sin, -cos) * (_saturation * (Radius / 100d));
    }

    private void Show(Color color, bool publish)
    {
        _color = color;
        _sample.Background = new SolidColorBrush(color);
        _hex.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _brightnessValue.Text = $"{_brightness.Value:0}%";
        _transparencyValue.Text = $"{_transparency.Value:0}%";
        var offset = MarkerOffset();
        Canvas.SetLeft(_marker, Center + offset.X - _marker.Width / 2);
        Canvas.SetTop(_marker, Center + offset.Y - _marker.Height / 2);
        if (publish) _changed(color);
    }

    private static float Angle(double x, double y) => (float)((Math.Atan2(-x, -y) * (180 / Math.PI) + 360) % 360);

    private static Color HsvColor(float hue, float saturation, float brightness, byte alpha = 255)
    {
        var rgb = SKColorF.FromHsv(hue, saturation, brightness);
        return Color.FromArgb(alpha, ByteChannel(rgb.Red), ByteChannel(rgb.Green), ByteChannel(rgb.Blue));

        static byte ByteChannel(float value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }

    private static BitmapSource CreateWheelImage()
    {
        var pixels = new byte[Diameter * Diameter * 4];
        for (var y = 0; y < Diameter; y++)
            for (var x = 0; x < Diameter; x++)
            {
                var dx = x + .5 - Radius;
                var dy = y + .5 - Radius;
                var distance = Math.Sqrt(dx * dx + dy * dy);
                var coverage = Math.Clamp(Radius + .5 - distance, 0, 1);
                if (coverage == 0) continue;
                var color = HsvColor(Angle(dx, dy), (float)Math.Min(100, distance * (100d / Radius)), 100);
                var index = (y * Diameter + x) * 4;
                pixels[index] = color.B;
                pixels[index + 1] = color.G;
                pixels[index + 2] = color.R;
                pixels[index + 3] = (byte)Math.Round(coverage * 255);
            }
        var image = BitmapSource.Create(Diameter, Diameter, 96, 96, PixelFormats.Bgra32, null, pixels, Diameter * 4);
        image.Freeze();
        return image;
    }

    private static DrawingBrush CreateCheckerboard()
    {
        var tile = new Rect(0, 0, 8, 8);
        var drawing = new DrawingGroup();
        using (var canvas = drawing.Open())
        {
            canvas.DrawRectangle(Brushes.Gainsboro, null, tile);
            canvas.DrawRectangle(Brushes.Gray, null, new Rect(0, 0, 4, 4));
            canvas.DrawRectangle(Brushes.Gray, null, new Rect(4, 4, 4, 4));
        }
        var brush = new DrawingBrush(drawing) { Viewbox = tile, Viewport = tile, TileMode = TileMode.Tile,
            ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }
}
