using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameRoundTargetControl : UserControl
{
    internal const string Prefix = "ThrowingGames.RoundTarget.";
    private static readonly Material MountMaterial = ThrowingGameLauncherRig.Surface(93, 72, 53, 10);
    private readonly Func<string, CancellationToken, Task<string>>? _generateAsync;
    private readonly Dictionary<Button, string> _commands = [];
    private readonly List<ValueField> _fields = [];
    private readonly TextBlock _title = Note("Title");
    private readonly TextBlock _status = Note("Status");
    private readonly TextBlock _faceTitle = Note("Texture");
    private readonly TextBlock _faceStatus = Note("FaceStatus");
    private readonly TextBlock _promptLabel = Note("Prompt.Label");
    private readonly TextBox _prompt = new() { MinWidth = 140, MaxLength = ThrowingGameRoundTargetImageWork.MaximumPrompt };
    private readonly ComboBox _fit = new() { MinWidth = 140 };
    private readonly ComboBoxItem _fillMode = new();
    private readonly ComboBoxItem _stretchMode = new();
    private readonly StackPanel _fitControls = new();
    private readonly Model3DGroup _face = new();
    private readonly ThrowingGameLauncherViewport _view = new(ThrowingGameProjectileModel.Create());
    private readonly ContentControl _viewportHost = new()
    {
        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch, VerticalContentAlignment = System.Windows.VerticalAlignment.Stretch
    };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _rebuild = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Stopwatch _clock = new();
    private readonly Button _place;
    private readonly Button _test;
    private readonly Button _load;
    private readonly Button _defaultImage;
    private readonly Button _generate;
    private readonly Button _cancel;
    private Func<string, string> _localize;
    private string _statusKey = "Unplaced";
    private object[] _statusArgs = [];
    private string? _faceStatusKey;
    private bool _initializing = true;
    private BitmapSource? _image;
    private string? _pendingGeneratedPath;
    private CancellationTokenSource? _generation;
    private CancellationTokenSource? _placementRequest;
    private ThrowingGameLauncherScene? _scene;
    private ThrowingGameProjectileSettings _shovel = new();
    private ThrowingGameLauncherSettings _launcher = new();
    private ThrowingGameLauncherAnimation? _animation;
    private ThrowingGameLauncherTrial? _reference;
    private ThrowingGameRoundTargetPlacement? _placement;
    private int _sample;

    internal ThrowingGameRoundTargetControl(Func<string, string> localize, ThrowingGameRoundTargetSettings initial,
        Func<string, CancellationToken, Task<string>>? generate)
    {
        _localize = localize;
        Settings = initial;
        _generateAsync = generate;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        AutomationProperties.SetAutomationId(_view, Prefix + "Viewport");
        AutomationProperties.SetAutomationId(_prompt, Prefix + "Prompt");
        AutomationProperties.SetAutomationId(_fit, Prefix + "Fit");
        var root = new DockPanel();
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        Header(_title);
        header.Children.Add(_title);
        var tools = new WrapPanel { Margin = new(0, 3, 0, 6) };
        header.Children.Add(tools);
        _place = Command(tools, "Place", () => _ = PlaceAtTargetAsync());
        _test = Command(tools, "Trial", PlayTrial);

        var inspector = new StackPanel();
        var scroll = new ScrollViewer
        {
            Width = 302, Margin = new(12, 0, 0, 0), Content = inspector,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        DockPanel.SetDock(scroll, Dock.Right);
        root.Children.Add(scroll);
        AddValue(inspector, "Diameter", initial.DiameterInShovels, ThrowingGameRoundTargetSettings.MinimumDiameter,
            ThrowingGameRoundTargetSettings.MaximumDiameter, .1,
            value => SetSettings(Settings with { DiameterInShovels = value }, recheckPlacement: true));
        AddValue(inspector, "Softness", initial.CenterSoftness, 0, 100, 1,
            value => SetSettings(Settings with { CenterSoftness = value }, recheckPlacement: true));
        AddValue(inspector, "Points", initial.Points, 0, ThrowingGameRoundTargetSettings.MaximumPoints, 1,
            value => SetSettings(Settings with { Points = (int)value }));
        Header(_faceTitle);
        inspector.Children.Add(_faceTitle);
        inspector.Children.Add(CreateFacePreview());
        var faces = new WrapPanel { Margin = new(0, 3, 0, 4) };
        inspector.Children.Add(faces);
        _load = Command(faces, "LoadImage", LoadImage);
        _defaultImage = Command(faces, "DefaultImage", ResetImage);
        inspector.Children.Add(_promptLabel);
        inspector.Children.Add(_prompt);
        var generation = new WrapPanel { Margin = new(0, 2, 0, 4) };
        inspector.Children.Add(generation);
        _generate = Command(generation, "Generate", () => _ = GenerateImageAsync());
        _cancel = Command(generation, "Cancel", () => _generation?.Cancel());
        inspector.Children.Add(_faceStatus);
        inspector.Children.Add(_fitControls);
        _fit.Items.Add(_fillMode);
        _fit.Items.Add(_stretchMode);
        _fit.SelectedIndex = initial.Stretch ? 1 : 0;
        _fit.SelectionChanged += (_, _) => SetSettings(Settings with { Stretch = _fit.SelectedIndex == 1 });
        _fitControls.Children.Add(_fit);
        AddValue(_fitControls, "Zoom", initial.Zoom, 1, ThrowingGameRoundTargetSettings.MaximumZoom, .05,
            value => SetSettings(Settings with { Zoom = value }));
        AddValue(_fitControls, "ShiftX", initial.OffsetX, -1, 1, .05,
            value => SetSettings(Settings with { OffsetX = value }));
        AddValue(_fitControls, "ShiftY", initial.OffsetY, -1, 1, .05,
            value => SetSettings(Settings with { OffsetY = value }));

        var workspace = new DockPanel();
        _status.MinHeight = 34;
        DockPanel.SetDock(_status, Dock.Bottom);
        workspace.Children.Add(_status);
        _viewportHost.Content = _view;
        workspace.Children.Add(Framed(_viewportHost));
        root.Children.Add(workspace);
        Content = root;
        _timer.Tick += (_, _) => RenderTrial();
        _rebuild.Tick += (_, _) => _ = PlaceAtTargetAsync();
        Loaded += (_, _) => QueueSavedPlacement();
        Unloaded += (_, _) => StopStage();
        _initializing = false;
        Configure(localize);
        RenderImage();
        RefreshActions();
    }

    internal ThrowingGameRoundTargetSettings Settings { get; private set; }
    internal string? FaceImportPath { get; private set; }
    internal event Action? Changed;

    internal void SetContext(ThrowingGameLauncherScene? scene, MeshGeometry3D? geometry, BitmapSource? frame,
        ThrowingGameProjectileSettings shovel, ThrowingGameLauncherSettings launcher, Model3D appearance,
        BitmapSource? acceptedBitmap, ThrowingGameLauncherTrial? reference)
    {
        StopStage();
        _sideContext = null;
        _sidePlacement = null;
        _viewportHost.Content = _view;
        _test.Content = T("Trial");
        _placement = null;
        _reference = reference;
        _scene = geometry is null ? null : scene;
        _shovel = shovel;
        _launcher = launcher;
        _animation = _scene is { } current ? new(current.Run, current.Forward, current.FootAt, current.PlaceFoot, current.ModelScale) : null;
        SetAcceptedImage(acceptedBitmap);
        _view.SetShovel(appearance);
        if (_scene is { } stand && geometry is not null) _view.ShowStand(stand, geometry, frame);
        else _view.ShowPreview(0);
        _view.SetTarget(null);
        RenderIdle();
        RenderImage();
        SetStatus(_scene is null ? "NoScene" : "Unplaced");
        RefreshActions();
        QueueSavedPlacement();
    }

    private void SetAcceptedImage(BitmapSource? image)
    {
        if (FaceImportPath is not null) return;
        _image = image;
        if (_generation is not null) return;
        if (Settings.FaceFile is not null && _image is null) SetFaceStatus("LoadFailed");
        else if (_faceStatusKey == "LoadFailed") SetFaceStatus(null);
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        AutomationProperties.SetName(this, T("Title"));
        foreach (var (button, key) in _commands) button.Content = T(key);
        if (_sideContext is not null) _test.Content = T("SideTrial");
        foreach (var field in _fields) field.Configure(T(field.Key));
        _title.Text = T("Title");
        _faceTitle.Text = T("Texture");
        _promptLabel.Text = T("Prompt");
        AutomationProperties.SetName(_prompt, _promptLabel.Text);
        AutomationProperties.SetName(_fit, T("Fit"));
        _fillMode.Content = T("Fill");
        _stretchMode.Content = T("Stretch");
        _status.Text = Format(_statusKey, _statusArgs);
        _faceStatus.Text = _faceStatusKey is null ? "" : Resolve(_faceStatusKey);
    }

    private void SetSettings(ThrowingGameRoundTargetSettings next, bool recheckPlacement = false)
    {
        if (_initializing || !next.IsValid || next == Settings) return;
        Settings = next;
        Changed?.Invoke();
        if (recheckPlacement)
        {
            StopStage();
            _placement = null;
            _sidePlacement = null;
            _sideView?.SetSceneTarget(null);
            _view.SetTarget(null);
            _view.ShowTrail(null, default);
            RenderIdle();
            QueueSavedPlacement();
        }
        else if (_statusKey is "Hit" or "Embed")
        {
            if (_sidePlacement is not null) ReportSideTrial();
            else ReportTrial();
        }
        RenderImage();
        RefreshActions();
    }

    private Viewport3D CreateFacePreview()
    {
        var viewport = new Viewport3D
        {
            Width = 180, Height = 146,
            ClipToBounds = true,
            Camera = new OrthographicCamera(new(.18, .16, 2.8), new(-.18, -.16, -2.8), new(0, 1, 0), 2.65)
        };
        viewport.Children.Add(new ModelVisual3D
        {
            Content = new Model3DGroup
            {
                Children = { new AmbientLight(Colors.LightGray), new DirectionalLight(Colors.White, new(-.3, -.4, -1)), _face }
            }
        });
        AutomationProperties.SetAutomationId(viewport, Prefix + "FacePreview");
        return viewport;
    }

    private void RenderImage()
    {
        _face.Children.Clear();
        _face.Children.Add(MakeFace(default, new(0, 0, 1), 1, .14));
        if (_sideContext is not null) RenderSideTarget();
        if (_placement?.Target is { } target)
        {
            var model = MakeFace(target.Center, target.Normal, target.Radius, target.Thickness);
            if (_scene is { } scene && target.Center.Y - target.Radius > scene.Target.Y + .005)
            {
                var radius = Math.Clamp(target.Radius * .065, .004, .035);
                var under = target.Center - new Vector3D(0, target.Radius * .65, 0);
                model = new Model3DGroup
                {
                    Children = { ThrowingGameLauncherRig.Rod(scene.Target, under, radius, MountMaterial), model }
                };
            }
            _view.SetTarget(model);
        }
    }

    private Model3DGroup MakeFace(Point3D center, Vector3D normal, double radius, double thickness) =>
        ThrowingGameRoundTargetModel.Create(center, normal, radius, thickness, _image,
            Settings.Stretch, Settings.Zoom, Settings.OffsetX, Settings.OffsetY);

    private void RefreshActions()
    {
        _place.IsEnabled = (_scene is not null || _sideContext?.TargetAnchor is not null && _sideSettings is not null) && _placementRequest is null;
        _test.IsEnabled = (_placement is not null || _sidePlacement is not null) && !_timer.IsEnabled && _placementRequest is null;
        _load.IsEnabled = _generation is null;
        _generate.IsEnabled = _generation is null && _generateAsync is not null;
        _cancel.Visibility = _generation is null ? Visibility.Collapsed : Visibility.Visible;
        _defaultImage.IsEnabled = (_image is not null || Settings.FaceFile is not null) && _generation is null;
        _fitControls.Visibility = _image is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private string T(string key) => _localize(Prefix + key);
    private string Resolve(string key) => key.Contains('.') ? _localize(key) : T(key);
    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private void SetStatus(string key, params object[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        _status.Text = Format(key, args);
    }

    private void SetFaceStatus(string? key)
    {
        _faceStatusKey = key;
        _faceStatus.Text = key is null ? "" : Resolve(key);
        RefreshActions();
    }

    private Button Command(Panel panel, string key, Action action)
    {
        var button = new Button { Padding = new(9, 4, 9, 4), Margin = new(0, 2, 7, 2) };
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.Click += (_, _) => action();
        panel.Children.Add(button);
        _commands.Add(button, key);
        return button;
    }

    private static TextBlock Note(string key)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 3) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(text, Prefix + key);
        return text;
    }

    private static void Header(TextBlock text)
    {
        text.FontWeight = FontWeights.SemiBold;
        text.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
    }

    private static Border Framed(FrameworkElement child)
    {
        var frame = new Border { Child = child, BorderThickness = new(1), CornerRadius = new(7), ClipToBounds = true };
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return frame;
    }

    private void AddValue(Panel panel, string key, double value, double minimum, double maximum, double step, Action<double> changed) =>
        _fields.Add(new ValueField(panel, key, value, minimum, maximum, step, changed));

    private sealed class ValueField
    {
        private readonly TextBlock _label;
        private readonly Slider _slider;
        private readonly TextBox _number;
        private bool _sync;

        internal ValueField(Panel panel, string key, double value, double minimum, double maximum, double step, Action<double> changed)
        {
            Key = key;
            _label = Note(key + ".Label");
            panel.Children.Add(_label);
            var row = new DockPanel { Margin = new(0, 0, 0, 4) };
            panel.Children.Add(row);
            _number = new() { Width = 61, Text = Number(value), MaxLength = 12 };
            AutomationProperties.SetAutomationId(_number, Prefix + key);
            DockPanel.SetDock(_number, Dock.Right);
            row.Children.Add(_number);
            _slider = new()
            {
                Minimum = minimum, Maximum = maximum, Value = value, TickFrequency = step, SmallChange = step,
                LargeChange = step * 10, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 7, 0)
            };
            AutomationProperties.SetAutomationId(_slider, Prefix + key + ".Slider");
            row.Children.Add(_slider);
            _slider.ValueChanged += (_, _) => Update(_slider.Value);
            _number.LostKeyboardFocus += (_, _) => CommitNumber();
            _number.KeyDown += (_, args) =>
            {
                if (args.Key == System.Windows.Input.Key.Enter) CommitNumber();
            };

            void Update(double number)
            {
                if (_sync) return;
                _sync = true;
                _slider.Value = number;
                _number.Text = Number(number);
                _sync = false;
                changed(number);
            }

            void CommitNumber()
            {
                var culture = CultureInfo.CurrentCulture;
                if ((double.TryParse(_number.Text, NumberStyles.Float, culture, out var number)
                    || double.TryParse(_number.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                    && number >= minimum && number <= maximum)
                    Update(Math.Clamp(Math.Round(number / step) * step, minimum, maximum));
                else _number.Text = Number(_slider.Value);
            }
        }

        internal string Key { get; }

        internal void Configure(string label)
        {
            _label.Text = label;
            AutomationProperties.SetName(_slider, label);
            AutomationProperties.SetName(_number, label);
        }

        private static string Number(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
    }
}
