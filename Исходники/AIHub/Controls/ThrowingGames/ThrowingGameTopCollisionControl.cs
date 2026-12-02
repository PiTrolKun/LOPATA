using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameTopCollisionControl : UserControl
{
    private const string Prefix = "ThrowingGames.Collision.Top.";
    private static readonly int[] Densities = [64, 128, 256, 512, 1024];
    private static readonly double InitialYaw = Math.Atan2(.83, 1.38);
    private static readonly double InitialPitch = Math.Atan2(1.20, Math.Sqrt(.83 * .83 + 1.38 * 1.38));

    private readonly Action<ThrowingGameTopCollisionSettings> _changed;
    private readonly TextBlock _title = Text(heading: true);
    private readonly TextBlock _status = Text(secondary: true);
    private readonly TextBlock _help = Text(secondary: true);
    private readonly TextBlock _heightLabel = Text();
    private readonly TextBlock _densityLabel = Text();
    private readonly TextBlock _lightAzimuthLabel = Text();
    private readonly TextBlock _lightElevationLabel = Text();
    private readonly ComboBox _density = new()
    {
        MinWidth = 112, Margin = new Thickness(6, 3, 0, 3),
        DisplayMemberPath = nameof(DensityOption.Caption), SelectedValuePath = nameof(DensityOption.Value)
    };
    private readonly Slider _height = SliderFor(ThrowingGameTopCollisionSettings.MinimumHeightFactor,
        ThrowingGameTopCollisionSettings.MaximumHeightFactor, 1, .05);
    private readonly Slider _lightAzimuth = SliderFor(0, 360, 315, 1);
    private readonly Slider _lightElevation = SliderFor(5, 85, 28, 1);
    private readonly RadioButton _clay = new() { GroupName = "ThrowingGameTopCollisionMaterial", IsChecked = true };
    private readonly RadioButton _photo = new() { GroupName = "ThrowingGameTopCollisionMaterial" };
    private readonly CheckBox _wire = new();
    private readonly Button _reset = new() { MinHeight = 30, Padding = new Thickness(10, 5, 10, 5) };
    private readonly WrapPanel _options = new();
    private readonly Viewport3D _viewport = new() { IsHitTestVisible = false };
    private readonly Border _viewFrame = new()
    {
        ClipToBounds = true, Focusable = true, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), MinHeight = 265
    };
    private readonly GeometryModel3D _surface = new();
    private readonly ScaleTransform3D _verticalScale = new(1, 1, 1);
    private readonly PerspectiveCamera _camera = new() { UpDirection = new(0, 1, 0) };
    private readonly DirectionalLight _light = new(System.Windows.Media.Color.FromRgb(132, 122, 110), new(-1, -1, -1));

    private Func<string, string> _localize;
    private ThrowingGameTerrainResult? _terrain;
    private ThrowingGameCollisionHeightmap? _heightmap;
    private BitmapSource? _texture;
    private BitmapSource? _wireTexture;
    private CancellationTokenSource? _build;
    private CancellationTokenSource? _wireBuild;
    private Rect3D _bounds;
    private string _statusKey = "NeedTerrain";
    private bool _busy;
    private bool _changingSettings;
    private Point? _drag;
    private double _yaw = InitialYaw;
    private double _pitch = InitialPitch;
    private double _zoom = 1;
    private double _meshHeightFactor = 1;
    private ThrowingGameTopCollisionSettings? _meshSettings;

    private sealed record DensityOption(int Value, string Caption);

    internal ThrowingGameTopCollisionControl(Func<string, string> localize, Action<ThrowingGameTopCollisionSettings> changed)
    {
        _localize = localize;
        _changed = changed;
        SetId(this, "Workspace");
        SetId(_viewport, "Viewport");
        SetId(_height, "HeightFactor");
        SetId(_density, "Density");
        SetId(_lightAzimuth, "LightAzimuth");
        SetId(_lightElevation, "LightElevation");
        SetId(_clay, "Clay");
        SetId(_photo, "Texture");
        SetId(_wire, "Wire");
        SetId(_reset, "ResetView");
        SetId(_status, "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        ApplyThemeResources();

        var model = new Model3DGroup();
        model.Children.Add(new AmbientLight(System.Windows.Media.Color.FromRgb(101, 98, 94)));
        model.Children.Add(new DirectionalLight(System.Windows.Media.Color.FromRgb(20, 27, 34), new(0, -1, 0)));
        model.Children.Add(_light);
        _surface.Transform = _verticalScale;
        model.Children.Add(_surface);
        _viewport.Camera = _camera;
        _viewport.Children.Add(new ModelVisual3D { Content = model });
        _viewFrame.MouseLeftButtonDown += BeginDrag;
        _viewFrame.MouseLeftButtonUp += EndDrag;
        _viewFrame.MouseMove += MoveCamera;
        _viewFrame.LostMouseCapture += (_, _) =>
        {
            _drag = null;
            _viewFrame.ClearValue(CursorProperty);
        };
        _viewFrame.PreviewMouseWheel += ZoomCamera;
        _viewport.SizeChanged += (_, _) => UpdateCamera();

        foreach (var element in new FrameworkElement[] { _clay, _photo, _wire, _reset })
        {
            element.Margin = new Thickness(0, 3, 12, 3);
            element.VerticalAlignment = VerticalAlignment.Center;
            _options.Children.Add(element);
        }

        _options.Children.Add(Option(_heightLabel, _height));
        _options.Children.Add(Option(_densityLabel, _density));
        _options.Children.Add(Option(_lightAzimuthLabel, _lightAzimuth));
        _options.Children.Add(Option(_lightElevationLabel, _lightElevation));
        _clay.Checked += (_, _) => ApplyMaterial();
        _photo.Checked += (_, _) => ApplyMaterial();
        _wire.Checked += (_, _) => UpdateWire();
        _wire.Unchecked += (_, _) => UpdateWire();
        _reset.Click += (_, _) => ResetCamera();
        _density.SelectionChanged += (_, _) => ChangeSettings();
        _height.ValueChanged += (_, _) => ChangeSettings();
        _lightAzimuth.ValueChanged += (_, _) => UpdateLight();
        _lightElevation.ValueChanged += (_, _) => UpdateLight();
        Unloaded += (_, _) =>
        {
            _build?.Cancel();
            _wireBuild?.Cancel();
        };
        Loaded += (_, _) =>
        {
            if (_terrain is not null && (CurrentMesh is null || _meshSettings != Settings)
                && _build is not { IsCancellationRequested: false })
                QueueBuild();
            else
                UpdateWire();
        };

        _viewFrame.Child = _viewport;
        _viewFrame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        _viewFrame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        var root = new DockPanel { LastChildFill = true };
        Dock(root, _title, System.Windows.Controls.Dock.Top);
        Dock(root, _options, System.Windows.Controls.Dock.Top);
        Dock(root, _help, System.Windows.Controls.Dock.Top);
        Dock(root, _status, System.Windows.Controls.Dock.Bottom);
        root.Children.Add(_viewFrame);
        Content = root;
        Configure(localize);
        ApplyMaterial();
        UpdateLight();
    }

    internal ThrowingGameCollisionMesh? CurrentMesh { get; private set; }
    internal ThrowingGameTopCollisionSettings Settings { get; private set; } = new();
    internal Task WhenReady { get; private set; } = Task.CompletedTask;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _title.Text = T("Title");
        _densityLabel.Text = T("Density");
        _help.Text = T("Help");
        _clay.Content = T("Clay");
        _photo.Content = T("Texture");
        _wire.Content = T("Wire");
        _reset.Content = T("ResetView");
        foreach (var (input, key) in new (DependencyObject, string)[]
        {
            (_viewport, "Viewport"), (_height, "HeightFactor"), (_density, "Density"),
            (_lightAzimuth, "LightAzimuth"), (_lightElevation, "LightElevation")
        }) AutomationProperties.SetName(input, T(key));
        UpdateSettingsInputs(Settings);
        UpdateStatus();
        UpdateEnabled();
    }

    internal void SetTerrain(ThrowingGameTerrainResult? result, ThrowingGameTopCollisionSettings settings,
        ThrowingGameCollisionHeightmap? prepared = null)
    {
        if (_terrain == result && Settings == settings && (CurrentMesh is not null || _build is not null)) return;
        if (_terrain != result)
        {
            _heightmap = prepared;
            _texture = null;
            _wireTexture = null;
            CurrentMesh = null;
            _surface.Geometry = null;
            _clay.IsChecked = true;
            _wire.IsChecked = false;
            ResetCamera();
        }

        _terrain = result;
        Settings = settings;
        UpdateSettingsInputs(settings);
        QueueBuild();
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateEnabled();
    }

    private void UpdateSettingsInputs(ThrowingGameTopCollisionSettings settings)
    {
        _changingSettings = true;
        _height.Value = settings.HeightFactor;
        const int original = ThrowingGameTopCollisionSettings.OriginalDensity;
        _density.ItemsSource = Densities.Append(settings.Density).Where(value => value != original).Distinct().Order()
            .Select(value => new DensityOption(value, value.ToString(CultureInfo.CurrentCulture)))
            .Append(new DensityOption(original, T("OriginalDensity"))).ToArray();
        _density.SelectedValue = settings.Density;
        _changingSettings = false;
        UpdateValueCaptions();
    }

    private void ChangeSettings()
    {
        if (_changingSettings || _terrain is null || _density.SelectedValue is not int density) return;
        var selected = new ThrowingGameTopCollisionSettings(_height.Value, density);
        if (selected == Settings) return;
        Settings = selected;
        _verticalScale.ScaleY = selected.HeightFactor / _meshHeightFactor;
        UpdateValueCaptions();
        QueueBuild();
        _changed(selected);
    }

    private void QueueBuild()
    {
        _build?.Cancel();
        if (_terrain is not { } terrain)
        {
            _build = null;
            WhenReady = Task.CompletedTask;
            _statusKey = "NeedTerrain";
        }
        else
        {
            _build = new();
            _statusKey = "Loading";
            WhenReady = LoadAsync(terrain, Settings, _heightmap, _texture, _build);
        }

        UpdateStatus();
        UpdateEnabled();
    }

    private async Task LoadAsync(ThrowingGameTerrainResult terrain, ThrowingGameTopCollisionSettings settings,
        ThrowingGameCollisionHeightmap? heightmap, BitmapSource? texture, CancellationTokenSource build)
    {
        try
        {
            await Task.Delay(70, build.Token);
            var preview = await Task.Run(() => BuildPreview(terrain, settings, heightmap, texture, build.Token), build.Token);
            build.Token.ThrowIfCancellationRequested();
            if (_build != build) return;
            CurrentMesh = preview.Mesh;
            _meshSettings = settings;
            _heightmap = preview.Heightmap;
            _texture = preview.Texture;
            _wireTexture = null;
            _bounds = preview.Bounds;
            _meshHeightFactor = settings.HeightFactor;
            _verticalScale.ScaleY = 1;
            _surface.Geometry = preview.Geometry;
            _statusKey = preview.Mesh.TriangleCount == 0 ? "Empty" : "Counts";
            UpdateWire();
            UpdateCamera();
        }
        catch (OperationCanceledException) when (build.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            if (_build != build) return;
            CurrentMesh = null;
            _surface.Geometry = null;
            _statusKey = "Unavailable";
        }
        finally
        {
            if (_build == build)
            {
                _build = null;
                UpdateStatus();
                UpdateEnabled();
            }

            build.Dispose();
        }
    }

    private void UpdateEnabled()
    {
        _options.IsEnabled = !_busy && _terrain is not null;
        _photo.IsEnabled = _texture is not null;
        _clay.IsEnabled = _wire.IsEnabled = _reset.IsEnabled = CurrentMesh is { TriangleCount: > 0 };
    }

    private void UpdateStatus()
    {
        var culture = CultureInfo.CurrentCulture;
        if (_statusKey != "Counts" || CurrentMesh is not { } mesh || _heightmap is not { } map || _terrain is not { } terrain)
        {
            _status.Text = T(_statusKey);
            return;
        }

        _status.Text = string.Format(culture, T("Counts"), mesh.Vertices.Length, mesh.TriangleCount, map.Width, map.Height);
        if (map.StitchedSamples > 0)
            _status.Text += Environment.NewLine + string.Format(culture, T("Stitched"), map.StitchedSamples);
        if (!terrain.Summary.Metric || terrain.Scale is not { } reference) return;

        var summary = terrain.Summary;
        var dx = (reference.X2 - reference.X1) * summary.SourceWidth;
        var dy = (reference.Y2 - reference.Y1) * summary.SourceHeight;
        var length = Math.Sqrt(dx * dx + dy * dy);
        var hint = length < 16 ? "ShortReference" : "Reference";
        _status.Text += Environment.NewLine + string.Format(culture, T(hint), reference.Meters, length);
    }

    private void UpdateValueCaptions()
    {
        _heightLabel.Text = $"{T("HeightFactor")} {Settings.HeightFactor:0.##}×";
        _lightAzimuthLabel.Text = $"{T("LightAzimuth")} {_lightAzimuth.Value:0}°";
        _lightElevationLabel.Text = $"{T("LightElevation")} {_lightElevation.Value:0}°";
    }

    private string T(string name) => _localize(Prefix + name);

    private void ApplyThemeResources()
    {
        var settings = new ResourceDictionary
        { Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) };
        var toggles = new ResourceDictionary
        { Source = new Uri("/AIHub;component/Controls/MusicPoetryLibraryResources.xaml", UriKind.Relative) };
        _density.Style = (Style)settings[typeof(ComboBox)];
        _density.ItemContainerStyle = (Style)settings[typeof(ComboBoxItem)];
        _height.Style = _lightAzimuth.Style = _lightElevation.Style = (Style)settings[typeof(Slider)];
        _wire.Style = (Style)settings[typeof(CheckBox)];
        _reset.Style = (Style)settings["SettingsActionButtonStyle"];
        _clay.Style = _photo.Style = (Style)toggles["MusicLibraryToggleStyle"];
        _clay.Padding = _photo.Padding = new Thickness(12, 5, 12, 5);
    }

    private static Slider SliderFor(double min, double max, double value, double tick) => new()
    {
        Minimum = min, Maximum = max, Value = value, TickFrequency = tick, SmallChange = tick,
        IsSnapToTickEnabled = true, Width = 92, Margin = new Thickness(6, 3, 0, 3)
    };

    private static StackPanel Option(TextBlock label, FrameworkElement control)
    {
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0) };
        label.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(label);
        panel.Children.Add(control);
        return panel;
    }

    private static TextBlock Text(bool heading = false, bool secondary = false)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
        block.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush");
        if (heading)
        {
            block.FontSize = 18;
            block.FontWeight = FontWeights.SemiBold;
        }

        return block;
    }

    private static void Dock(DockPanel root, UIElement child, System.Windows.Controls.Dock side)
    {
        DockPanel.SetDock(child, side);
        root.Children.Add(child);
    }

    private static void SetId(DependencyObject control, string name) => AutomationProperties.SetAutomationId(control, Prefix + name);
}
