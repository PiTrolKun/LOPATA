using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideCollisionControl : UserControl
{
    private const string Prefix = "ThrowingGames.SideCollision.";
    private const int DefaultBrushSize = 24;

    private enum Plane { Foreground, Middle, Background, Floor, Obstacle }

    private readonly TextBlock _title = CreateText();
    private readonly TextBlock _brushSize = CreateText();
    private readonly TextBlock _foregroundLabel = CreateText();
    private readonly TextBlock _backgroundLabel = CreateText();
    private readonly TextBlock _middleDepth = CreateText();
    private readonly TextBlock _collisionHint = CreateText(secondary: true);
    private readonly TextBlock _inputHint = CreateText(secondary: true);
    private readonly TextBlock _invalidDistance = CreateText();
    private readonly TextBox _foregroundDistance = CreateDistanceInput("ForegroundDistance");
    private readonly TextBox _backgroundDistance = CreateDistanceInput("BackgroundDistance");
    private readonly Slider _diameter = new()
    {
        Minimum = 1, Maximum = 128, Value = DefaultBrushSize, Width = 150, IsSnapToTickEnabled = true, TickFrequency = 1,
        SmallChange = 1, LargeChange = 8, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
    };
    private readonly RadioButton[] _planeButtons;
    private readonly TextBlock[] _planeLabels;
    private readonly RadioButton _brush;
    private readonly RadioButton _eraser;
    private readonly MaskCanvas _canvas;
    private Func<string, string> _localize;
    private ThrowingGameSideCollisionSettings _lastValidSettings = new();
    private Plane _activePlane = Plane.Middle;
    private bool _updatingSettings;

    internal ThrowingGameSideCollisionControl(Func<string, string> localize, BitmapSource source, ThrowingGameLayout layout,
        ThrowingGameSideCollisionData? initial = null)
    {
        _localize = localize;
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        AutomationProperties.SetAutomationId(_diameter, Prefix + "BrushSize");
        AutomationProperties.SetAutomationId(_invalidDistance, Prefix + "InvalidDistance");
        AutomationProperties.SetLiveSetting(_invalidDistance, AutomationLiveSetting.Polite);
        var image = Frame = ThrowingGamePerspectiveRaster.CropGameFrame(source, layout);
        _canvas = new MaskCanvas(image) { MinHeight = 220 };
        AutomationProperties.SetAutomationId(_canvas, Prefix + "Canvas");
        _canvas.MaskChanged += () => Changed?.Invoke();

        var groupId = Guid.NewGuid().ToString("N");
        var planes = Enum.GetValues<Plane>();
        _planeLabels = planes.Select(_ => CreateText()).ToArray();
        _planeButtons = planes.Select(plane => CreatePlaneButton(plane, groupId + ".Planes")).ToArray();
        _brush = CreateRadio("Brush", groupId + ".Tools");
        _eraser = CreateRadio("Eraser", groupId + ".Tools");
        _brush.Checked += (_, _) => UpdateBrush();
        _eraser.Checked += (_, _) => UpdateBrush();
        _diameter.ValueChanged += (_, _) => UpdateBrush();
        _planeButtons[(int)Plane.Middle].IsChecked = true;
        _brush.IsChecked = true;

        _title.Margin = new Thickness(0, 0, 0, 10);
        _title.FontWeight = FontWeights.SemiBold;
        _title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        _brushSize.VerticalAlignment = VerticalAlignment.Center;
        _brushSize.Margin = new Thickness(0, 0, 7, 0);
        _middleDepth.Margin = new Thickness(0, 0, 16, 7);
        _middleDepth.VerticalAlignment = VerticalAlignment.Center;
        _invalidDistance.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _invalidDistance.FontWeight = FontWeights.SemiBold;
        _foregroundDistance.TextChanged += (_, _) => DistanceChanged();
        _backgroundDistance.TextChanged += (_, _) => DistanceChanged();

        var plans = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
        foreach (var button in _planeButtons.Take(3)) plans.Children.Add(button);
        var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var button in _planeButtons.Skip(3)) tools.Children.Add(button);
        foreach (var item in new UIElement[] { _brush, _eraser, _brushSize, _diameter }) tools.Children.Add(item);
        var depth = new WrapPanel();
        depth.Children.Add(DistanceField(_foregroundLabel, _foregroundDistance));
        depth.Children.Add(_middleDepth);
        depth.Children.Add(DistanceField(_backgroundLabel, _backgroundDistance));
        var details = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        details.Children.Add(depth);
        details.Children.Add(_invalidDistance);
        details.Children.Add(_collisionHint);
        details.Children.Add(_inputHint);

        var frame = new Border { Child = _canvas, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) };
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        var root = new DockPanel();
        AddDock(root, _title, Dock.Top);
        AddDock(root, CreateSuggestionControls(), Dock.Top);
        AddDock(root, plans, Dock.Top);
        AddDock(root, tools, Dock.Top);
        AddDock(root, details, Dock.Bottom);
        root.Children.Add(frame);
        Content = root;

        SetSnapshot(initial ?? EmptyMasks(image.PixelWidth, image.PixelHeight));
        Configure(localize);
    }

    internal event Action? Changed;
    internal bool HasValidSettings { get; private set; } = true;
    internal BitmapSource Frame { get; }

    internal void SetGround(ThrowingGameSideGround? ground) =>
        SetSceneSettings(_lastValidSettings with { Ground = ground });

    internal void SetSceneSettings(ThrowingGameSideCollisionSettings settings)
    {
        if (settings == _lastValidSettings) return;
        _lastValidSettings = settings;
        Changed?.Invoke();
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _title.Text = T("Title");
        foreach (var plane in Enum.GetValues<Plane>())
        {
            var text = T(plane.ToString());
            _planeLabels[(int)plane].Text = text;
            AutomationProperties.SetName(_planeButtons[(int)plane], text);
        }

        _brush.Content = T("Brush");
        _eraser.Content = T("Eraser");
        _foregroundLabel.Text = T("ForegroundDistance");
        _backgroundLabel.Text = T("BackgroundDistance");
        _middleDepth.Text = T("MiddleDepth");
        _invalidDistance.Text = T("InvalidDistance");
        _collisionHint.Text = T("CollisionHint");
        _inputHint.Text = T("Hint");
        AutomationProperties.SetName(_canvas, T("Canvas"));
        AutomationProperties.SetName(_foregroundDistance, _foregroundLabel.Text);
        AutomationProperties.SetName(_backgroundDistance, _backgroundLabel.Text);
        UpdateBrush();
        ConfigureSuggestion();
    }

    internal ThrowingGameSideCollisionData GetSnapshot()
    {
        if (!HasValidSettings) throw new InvalidDataException(Prefix + "InvalidDistance");
        return _canvas.GetMasks(_lastValidSettings);
    }

    internal void SetSnapshot(ThrowingGameSideCollisionData data)
    {
        if (!ThrowingGameSideCollisionData.ValidSize(data.Width, data.Height) || !IsBinaryMask(data.Foreground) ||
            !IsBinaryMask(data.Middle) || !IsBinaryMask(data.Background)
            || (data.FloorOverrides is not null && !IsBinaryMask(data.FloorOverrides))
            || (data.ObstacleOverrides is not null && !IsBinaryMask(data.ObstacleOverrides))
            || data.Settings is not { IsValid: true })
            throw new InvalidDataException("ThrowingGames.Collision.InvalidData");

        CancelSuggestion();
        _canvas.SetMasks(data);
        _lastValidSettings = data.Settings;
        _updatingSettings = true;
        try
        {
            _foregroundDistance.Text = data.Settings.ForegroundDistance.ToString("G", CultureInfo.CurrentCulture);
            _backgroundDistance.Text = data.Settings.BackgroundDistance.ToString("G", CultureInfo.CurrentCulture);
        }
        finally { _updatingSettings = false; }
        HasValidSettings = true;
        _invalidDistance.Visibility = Visibility.Collapsed;

        bool IsBinaryMask(byte[]? mask) => mask is not null && mask.Length == data.Width * data.Height && mask.All(value => value <= 1);
    }

    private static ThrowingGameSideCollisionData EmptyMasks(int width, int height)
    {
        var scale = Math.Min(1d, (double)ThrowingGameSideCollisionData.MaximumSide / Math.Max(width, height));
        var columns = Math.Max(1, (int)Math.Round(width * scale));
        var rows = Math.Max(1, (int)Math.Round(height * scale));
        var cells = columns * rows;
        return new(columns, rows, new byte[cells], new byte[cells], new byte[cells], new());
    }

    private void DistanceChanged()
    {
        if (_updatingSettings) return;
        var previouslyValid = HasValidSettings;
        var frontValid = TryReadDistance(_foregroundDistance.Text, out var front);
        var backValid = TryReadDistance(_backgroundDistance.Text, out var back);
        HasValidSettings = frontValid && backValid;
        _invalidDistance.Visibility = HasValidSettings ? Visibility.Collapsed : Visibility.Visible;
        if (!HasValidSettings)
        {
            if (previouslyValid) Changed?.Invoke();
            return;
        }

        var current = _lastValidSettings with { ForegroundDistance = front, BackgroundDistance = back };
        if (!previouslyValid || current != _lastValidSettings)
        {
            _lastValidSettings = current;
            Changed?.Invoke();
        }
    }

    private static bool TryReadDistance(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && IsValidDistance(value);

    private static bool IsValidDistance(double value) => double.IsFinite(value) && value is >= 0 and <= ThrowingGameSideCollisionSettings.MaximumDistance;

    private string T(string key) => _localize(Prefix + key);

    private void UpdateBrush()
    {
        var diameter = (int)_diameter.Value;
        _brushSize.Text = string.Format(CultureInfo.CurrentCulture, T("BrushSize"), diameter);
        AutomationProperties.SetName(_diameter, _brushSize.Text);
        _canvas.SetTool(_activePlane, diameter, _eraser.IsChecked == true);
    }

    private RadioButton CreatePlaneButton(Plane plane, string group)
    {
        var button = CreateRadio(plane.ToString(), group);
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        row.Children.Add(new Border
        {
            Width = 11, Height = 11, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0),
            Background = new SolidColorBrush(Palette[(int)plane]), VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(_planeLabels[(int)plane]);
        button.Content = row;
        button.Checked += (_, _) =>
        {
            _activePlane = plane;
            UpdateBrush();
        };
        return button;
    }

    private static RadioButton CreateRadio(string key, string group)
    {
        var button = new RadioButton { GroupName = group, Margin = new Thickness(0, 4, 16, 4), VerticalAlignment = VerticalAlignment.Center };
        button.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        return button;
    }

    private static TextBox CreateDistanceInput(string key)
    {
        var input = new TextBox { MinWidth = 80, Width = 88, HorizontalAlignment = HorizontalAlignment.Left, MaxLength = 24 };
        AutomationProperties.SetAutomationId(input, Prefix + key);
        return input;
    }

    private static TextBlock CreateText(bool secondary = false)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush");
        return text;
    }

    private static StackPanel DistanceField(TextBlock label, TextBox input)
    {
        var field = new StackPanel { Margin = new Thickness(0, 0, 16, 7) };
        field.Children.Add(label);
        field.Children.Add(input);
        return field;
    }

    private static void AddDock(DockPanel panel, UIElement child, Dock dock)
    {
        DockPanel.SetDock(child, dock);
        panel.Children.Add(child);
    }
}
