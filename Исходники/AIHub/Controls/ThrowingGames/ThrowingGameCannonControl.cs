using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameCannonControl : UserControl
{
    internal const string Prefix = "ThrowingGames.Cannon.";
    private readonly ThrowingGameCannon _scene;
    private readonly ThrowingGameProjectileSettings _shovel;
    private readonly ThrowingGameSideSceneViewport _view = new() { MinHeight = 250 };
    private readonly ThrowingGameCannonModel _model;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private readonly Dictionary<FrameworkElement, string> _labels = [];
    private readonly StackPanel _fields = new();
    private readonly ComboBox _style = new() { MinWidth = 140, Margin = new(0, 0, 8, 0) };
    private readonly TextBlock _barrelLength = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 0) };
    private readonly Button _fire;
    private readonly Button _stop;
    private Func<string, string> _localize;
    private CancellationTokenSource? _request;
    private string _statusKey = "Ready";
    private bool _inspect;
    private Rect3D _aimBounds;

    internal ThrowingGameCannonControl(Func<string, string> localize, ThrowingGameCannon scene,
        BitmapSource frame, Model3D appearance, ThrowingGameProjectileSettings shovel, ThrowingGameCannonSettings settings)
    {
        _localize = localize;
        _scene = scene;
        _shovel = shovel;
        Settings = settings with { X = Math.Clamp(settings.X, scene.Left, scene.Right) };
        _model = new(scene, appearance);
        _view.SetScene(frame, scene.Surface.SideAssembly!);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        Identify(this, "Title", "Workspace");
        AutomationProperties.SetAutomationId(_status, Prefix + "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        var root = new DockPanel();
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var title = Label("Title");
        title.FontWeight = FontWeights.SemiBold;
        title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        header.Children.Add(title);
        header.Children.Add(_barrelLength);
        header.Children.Add(_fields);
        var placement = new WrapPanel { Margin = new(0, 5, 0, 0) };
        var aiming = new WrapPanel { Margin = new(0, 3, 0, 0) };
        _fields.Children.Add(placement);
        _fields.Children.Add(aiming);
        Number(placement, "Position", scene.Left * 100, scene.Right * 100, Settings.X * 100,
            value => SetSettings(Settings with { X = value / 100 }));
        Number(placement, "Depth", -100, 100, Settings.Depth * 100, value => SetSettings(Settings with { Depth = value / 100 }));
        placement.Children.Add(Label("Style"));
        Identify(_style, "Style", "Style");
        placement.Children.Add(_style);
        _style.SelectionChanged += (_, _) =>
        {
            if (_style.SelectedIndex >= 0) SetSettings(Settings with { Style = (ThrowingGameCannonStyle)_style.SelectedIndex });
        };
        Number(aiming, "Angle", -15, 80, Settings.Angle, value => SetSettings(Settings with { Angle = value }));
        Number(aiming, "Power", 0, 100, Settings.Power, value => SetSettings(Settings with { Power = value }));
        var left = new CheckBox { IsChecked = Settings.FacesLeft, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        Identify(left, "FacesLeft", "FacesLeft");
        left.Checked += (_, _) => SetSettings(Settings with { FacesLeft = true });
        left.Unchecked += (_, _) => SetSettings(Settings with { FacesLeft = false });
        aiming.Children.Add(left);
        var actions = new WrapPanel { Margin = new(0, 5, 0, 5) };
        header.Children.Add(actions);
        _fire = Command(actions, "Fire", () => _ = FireAsync(), true);
        _stop = Command(actions, "Stop", Stop);
        Command(actions, "Front", () => _view.SetFrontView(true));
        Command(actions, "Orbit", () => _view.SetFrontView(false));
        Command(actions, "Detail", () =>
        {
            _inspect = true;
            _view.SetFrontView(false);
            FrameCannon();
        });
        Command(actions, "Scene", () =>
        {
            _inspect = false;
            _view.FrameDetails(null);
        });

        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        footer.Children.Add(_status);
        footer.Children.Add(Label("Hint"));
        root.Children.Add(footer);
        var frameBorder = new Border { Child = _view, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        frameBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        root.Children.Add(frameBorder);
        Content = root;
        _timer.Tick += (_, _) => Playback();
        Unloaded += (_, _) => Stop();
        Configure(localize);
        RefreshActions();
        ShowAim();
    }

    internal ThrowingGameCannonSettings Settings { get; private set; }
    internal ThrowingGameCannonTrial? Trial { get; private set; }
    internal event Action? Changed;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        foreach (var (element, key) in _labels)
        {
            var title = T(key);
            if (element is TextBlock block) block.Text = title;
            if (element is Button button) button.Content = title;
            if (element is CheckBox check) check.Content = title;
            AutomationProperties.SetName(element, title);
        }
        var selectedStyle = (int)Settings.Style;
        _style.ItemsSource = new[] { T("BlackClassic"), T("Gold") };
        _style.SelectedIndex = selectedStyle;
        _barrelLength.Text = string.Format(CultureInfo.CurrentCulture, T(_scene.Surface.Metric ? "LengthMeters" : "LengthRatio"),
            _scene.Surface.Metric ? _scene.BarrelLength : _scene.BarrelLength / _scene.ShovelLength * 100);
        SetStatus(_statusKey);
    }

    private void SetSettings(ThrowingGameCannonSettings settings)
    {
        if (settings == Settings) return;
        Settings = settings;
        Trial = null;
        ShowAim();
        SetStatus("Ready");
        Changed?.Invoke();
    }

    private void ShowAim()
    {
        _view.SetSceneActor(_model.Visual, _scene.Foot(Settings).Z * _model.Units);
        _model.Render(Settings, Settings.Angle, -1, null, hideProjectile: false);
        _aimBounds = _model.Visual.Bounds;
        if (_inspect && !_timer.IsEnabled) FrameCannon();
    }

    private void FrameCannon() => _view.FrameDetails(_aimBounds);

    private async Task FireAsync()
    {
        if (_request is not null || _timer.IsEnabled || !IsEnabled) return;
        var settings = Settings;
        Trial = null;
        ShowAim();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _request = request;
        SetStatus("Calculating");
        RefreshActions();
        try
        {
            var trial = await Task.Run(() => _scene.Fire(settings, _shovel, request.Token), request.Token);
            if (_request != request || request.IsCancellationRequested) return;
            Trial = trial;
            _clock.Restart();
            _timer.Start();
            SetStatus("Playing");
            Playback();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            Trace.TraceWarning("Throwing game cannon trial: {0}.", error.GetType().Name);
            if (_request == request) SetStatus("Failed");
        }
        finally
        {
            if (_request == request) _request = null;
            RefreshActions();
        }
    }

    private void Playback()
    {
        if (Trial is not { } trial) return;
        var elapsed = _clock.Elapsed.TotalSeconds;
        var sample = Math.Max(0, ThrowingGameStandSequence.SampleIndex(trial.Samples, elapsed, static item => item.Time));
        _model.Render(Settings, ThrowingGameCannon.BarrelAngleAt(Settings.Angle, elapsed), elapsed, trial.Samples[sample].Pose,
            trial.Exited && elapsed >= trial.Duration);
        if (elapsed < Math.Max(.56, trial.Duration)) return;
        _clock.Stop();
        _timer.Stop();
        SetStatus(trial.Contact switch
        {
            ThrowingGameProjectilePart.Blade => "BladeContact",
            ThrowingGameProjectilePart.Handle => "HandleContact",
            _ => trial.Exited ? "Exited" : "Ended"
        });
        RefreshActions();
    }

    private void Stop()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
        _timer.Stop();
        _clock.Reset();
        ShowAim();
        SetStatus("Ready");
        RefreshActions();
    }

    private void RefreshActions()
    {
        var busy = _request is not null || _timer.IsEnabled;
        _fields.IsEnabled = _fire.IsEnabled = !busy;
        _stop.IsEnabled = busy;
    }

    private void Number(Panel parent, string key, double min, double max, double value, Action<double> change)
    {
        parent.Children.Add(Label(key));
        var slider = new Slider { Minimum = min, Maximum = max, Width = 96, Value = value, VerticalAlignment = VerticalAlignment.Center };
        var text = new TextBox { Width = 60, MaxLength = 12, Margin = new(5, 0, 12, 0), Text = Format(value) };
        Identify(slider, key, key + ".Slider");
        Identify(text, key, key);
        var synchronizing = false;
        slider.ValueChanged += (_, args) =>
        {
            if (!synchronizing)
            {
                synchronizing = true;
                text.Text = Format(args.NewValue);
                synchronizing = false;
            }
            change(args.NewValue);
        };
        text.TextChanged += (_, _) =>
        {
            if (!synchronizing && (double.TryParse(text.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var number)
                 || double.TryParse(text.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                && number >= min && number <= max && slider.Value != number)
            {
                synchronizing = true;
                slider.Value = number;
                synchronizing = false;
            }
        };
        text.LostKeyboardFocus += (_, _) => text.Text = Format(slider.Value);
        parent.Children.Add(slider);
        parent.Children.Add(text);

        static string Format(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
    }

    private Button Command(Panel parent, string key, Action action, bool primary = false)
    {
        var button = new Button { Margin = new(0, 0, 6, 0) };
        button.SetResourceReference(StyleProperty, primary ? "SettingsPrimaryActionStyle" : "SettingsActionButtonStyle");
        Identify(button, key, key);
        button.Click += (_, _) => action();
        parent.Children.Add(button);
        return button;
    }

    private TextBlock Label(string key)
    {
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 6, 3) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Identify(label, key, key + "Label");
        return label;
    }

    private void Identify(FrameworkElement element, string key, string id)
    {
        _labels[element] = key;
        AutomationProperties.SetAutomationId(element, Prefix + id);
    }

    private string T(string key) => _localize(Prefix + key);
    private void SetStatus(string key)
    {
        _statusKey = key;
        _status.Text = T(key);
    }
}
