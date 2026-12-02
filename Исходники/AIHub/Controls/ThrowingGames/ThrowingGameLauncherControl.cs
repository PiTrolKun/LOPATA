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
using Panel = System.Windows.Controls.Panel;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameLauncherControl : UserControl
{
    internal const string Prefix = "ThrowingGames.Launcher.";
    private static readonly ThrowingGameLauncherRun DemoRun = new(2.7);
    private static readonly ThrowingGameLauncherAnimation Demo = new(DemoRun, new(0, 0, 1), distance => new(0, 0, distance));
    private readonly ThrowingGameLauncherViewport _view;
    private readonly TextBlock _title = Note("Title");
    private readonly TextBlock _proportions = Note("Proportions");
    private readonly TextBlock _status = Note("Status");
    private readonly TextBlock _details = Note("Details");
    private readonly WrapPanel _previewActions = new();
    private readonly WrapPanel _standActions = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<Button, string> _commands = [];
    private readonly Button _animationButton;
    private readonly Button _standButton;
    private readonly Button _maximum;
    private readonly Field _force;
    private readonly Field _boost;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private ThrowingGameProjectileSettings _shovel;
    private ThrowingGameLauncherScene? _scene;
    private MeshGeometry3D? _geometry;
    private BitmapSource? _frame;
    private ThrowingGameLauncherAvailability _availability;
    private Func<string, string> _localize;
    private bool _stand;
    private bool _ready;
    private string? _statusKey;
    private object[] _statusArgs = [];
    private CancellationTokenSource? _search;
    private ThrowingGameLauncherTrial? _result;
    private ThrowingGameLauncherPlayback _mode;
    private ThrowingGameLauncherAnimation _playing = Demo;
    private ThrowingGameLauncherRun _demoRun = DemoRun;
    private ThrowingGameLauncherAnimation _demo = Demo;
    private ThrowingGameTopObjectSizes _sizes = new(ThrowingGameLauncherAnimation.ShovelLength);
    private int _sample;

    internal ThrowingGameLauncherControl(Func<string, string> localize, ThrowingGameLauncherSettings settings,
        ThrowingGameProjectileSettings shovel, Model3D appearance)
    {
        _localize = localize;
        Settings = settings;
        _shovel = shovel;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        _view = new(appearance);
        AutomationProperties.SetAutomationId(_view, Prefix + "Viewport");
        var root = new DockPanel();
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        _title.FontWeight = FontWeights.SemiBold;
        _title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        header.Children.Add(_title);
        header.Children.Add(_proportions);
        var switches = new WrapPanel { Margin = new(0, 3, 0, 5) };
        _animationButton = Command(switches, "Animation", () => Switch(false));
        _standButton = Command(switches, "Stand", () => Switch(true));
        header.Children.Add(switches);
        var fields = new WrapPanel();
        _force = new(fields, "Force", settings.ForceKgf, ThrowingGameLauncherSettings.MaximumForce, CheckSettings);
        _boost = new(fields, "Boost", settings.RunBoostPercent, ThrowingGameLauncherSettings.MaximumBoost, CheckSettings);
        header.Children.Add(fields);
        Command(_previewActions, "Run", () => Preview(ThrowingGameLauncherPlayback.Run));
        Command(_previewActions, "Throw", () => Preview(ThrowingGameLauncherPlayback.Throw));
        Command(_previewActions, "Combined", () => Preview(ThrowingGameLauncherPlayback.Combined));
        header.Children.Add(_previewActions);
        _maximum = Command(_standActions, "Maximum", () => _ = FindMaximumAsync());
        header.Children.Add(_standActions);
        var footer = new StackPanel { MinHeight = 54 };
        footer.Children.Add(_status);
        footer.Children.Add(_details);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var border = new Border { Child = _view, BorderThickness = new(1), CornerRadius = new(7), ClipToBounds = true };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        root.Children.Add(border);
        Content = root;
        _timer.Tick += (_, _) => Render();
        Unloaded += (_, _) => Stop();
        _ready = true;
        Configure(localize);
        Switch(false);
    }

    internal ThrowingGameLauncherSettings Settings { get; private set; }
    internal ThrowingGameLauncherTrial? Reference { get; private set; }
    internal bool IsInputValid { get; private set; } = true;
    internal event Action? Changed;
    internal event Action? ValidityChanged;

    internal void SetContext(ThrowingGameProjectileSettings shovel, Model3D appearance,
        ThrowingGameLauncherScene? scene, ThrowingGameLauncherAvailability availability, MeshGeometry3D? geometry, BitmapSource? frame,
        ThrowingGameTopObjectSizes sizes)
    {
        _scene = scene;
        Reference = null;
        _availability = availability;
        _geometry = geometry;
        _frame = frame;
        _shovel = shovel;
        _sizes = sizes;
        var scale = sizes.ShovelLength / ThrowingGameLauncherAnimation.ShovelLength;
        _demoRun = new(DemoRun.Distance * scale);
        _demo = new(_demoRun, new(0, 0, 1), distance => new(0, 0, distance), modelScale: scale);
        RefreshProportions();
        _view.SetShovel(appearance);
        Switch(_stand);
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        AutomationProperties.SetName(this, T("Title"));
        foreach (var (button, key) in _commands) button.Content = T(key);
        _force.Configure(T("Force"));
        _boost.Configure(T("Boost"));
        _title.Text = T("Title");
        RefreshProportions();
        if (_statusKey is not null) _status.Text = Format(_statusKey, _statusArgs);
        RefreshDetails();
    }

    private void RefreshProportions() => _proportions.Text = Format("Proportions", _sizes.ShovelLength, _sizes.ThrowerHeight);

    private void CheckSettings()
    {
        if (!_ready) return;
        var values = _force.Value is { } force && _boost.Value is { } boost
            ? new ThrowingGameLauncherSettings(force, boost) : null;
        var wasValid = IsInputValid;
        IsInputValid = values is { IsValid: true };
        if (wasValid != IsInputValid) ValidityChanged?.Invoke();
        if (!IsInputValid)
        {
            Stop();
            SetStatus("Invalid");
            RefreshButtons();
            return;
        }
        var changed = values != Settings;
        var refresh = changed || _statusKey == "Invalid";
        Settings = values!;
        if (changed)
        {
            Reference = null;
            Changed?.Invoke();
        }
        if (refresh) Switch(_stand);
    }

    private void Switch(bool stand)
    {
        Stop();
        _result = null;
        _stand = stand;
        _previewActions.Visibility = stand ? Visibility.Collapsed : Visibility.Visible;
        _standActions.Visibility = stand ? Visibility.Visible : Visibility.Collapsed;
        if (stand && _scene is { } scene && _geometry is { } mesh)
        {
            _view.ShowStand(scene, mesh, _frame);
            _playing = new(scene.Run, scene.Forward, scene.FootAt, scene.PlaceFoot, scene.ModelScale);
            SetStatus(IsInputValid ? "StandReady" : "Invalid");
        }
        else
        {
            _view.ShowPreview(stand ? 0 : _demoRun.Distance, _demo.ModelScale);
            _playing = _demo;
            SetStatus(!IsInputValid ? "Invalid" : stand ? _availability.ToString() : "AnimationReady");
        }
        _mode = ThrowingGameLauncherPlayback.Run;
        RenderIdle();
        RefreshDetails();
        RefreshButtons();
    }

    private void Preview(ThrowingGameLauncherPlayback mode)
    {
        if (!IsInputValid) return;
        Stop();
        _playing = _demo;
        _result = mode == ThrowingGameLauncherPlayback.Run ? null
            : ThrowingGameLauncherFlight.Preview(_demo, mode, Settings, _shovel,
                mode == ThrowingGameLauncherPlayback.Combined ? Settings.BoostAt(_demoRun.SpeedAtRelease) : 0);
        var previewLength = (mode == ThrowingGameLauncherPlayback.Throw ? 0 : _demoRun.Distance) + (_result?.Range ?? 0);
        _view.ShowPreview(Math.Max(1.8 * _demo.ModelScale, previewLength), _demo.ModelScale);
        SetStatus(mode.ToString());
        RefreshDetails();
        Play(mode);
    }

    private async Task FindMaximumAsync()
    {
        if (_search is not null || !IsInputValid || _scene is not { } scene) return;
        Stop();
        _result = null;
        _view.ShowTrail(null, default);
        _mode = ThrowingGameLauncherPlayback.Run;
        RenderIdle();
        using var search = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _search = search;
        var target = ThrowingGameLauncherViewport.CreateTarget(scene);
        var animation = _playing;
        var settings = Settings;
        var shovel = _shovel;
        SetStatus("Calculating");
        RefreshDetails();
        RefreshButtons();
        try
        {
            var result = await Task.Run(() => ThrowingGameLauncherFlight.Find(scene, target, animation, settings, shovel, search.Token), search.Token);
            if (!ReferenceEquals(search, _search) || search.IsCancellationRequested) return;
            _result = result;
            Reference = result;
            _view.ShowTrail(result, _shovel.Center.ToPoint());
            SetStatus("PlayingMaximum");
            RefreshDetails();
            Play(ThrowingGameLauncherPlayback.Combined);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            Trace.TraceWarning("Throwing game maximum throw: {0}.", error.GetType().Name);
            if (ReferenceEquals(search, _search)) SetStatus("OpenFailed");
        }
        finally
        {
            if (ReferenceEquals(search, _search)) _search = null;
            RefreshButtons();
        }
    }

    private void Stop()
    {
        _timer.Stop();
        _clock.Reset();
        _search?.Cancel();
        _search = null;
    }

    private void Play(ThrowingGameLauncherPlayback mode)
    {
        _mode = mode;
        _sample = 0;
        _clock.Restart();
        _timer.Start();
        Render();
    }

    private void RenderIdle()
    {
        var frame = _playing.Sample(0, 0, _mode);
        _view.Update(frame, frame.ShovelPose, _playing.ModelScale);
    }

    private void Render()
    {
        var time = _clock.Elapsed.TotalSeconds;
        var frame = _playing.Sample(time, _result?.Angle ?? 0, _mode, _result?.Heading);
        var shovel = frame.ShovelPose;
        var release = _playing.ReleaseTime(_mode);
        if (_result is { Samples.Length: > 0 } flight && time >= release)
        {
            var samples = flight.Samples;
            while (_sample + 1 < samples.Length && samples[_sample + 1].Time <= time - release) _sample++;
            shovel = samples[_sample].Pose;
        }
        _view.Update(frame, shovel, _playing.ModelScale);
        if (time < Math.Max(_playing.Duration(_mode), _result is null ? 0 : release + _result.Time)) return;
        _timer.Stop();
        _clock.Stop();
        if (_stand && _result is { } result) SetStatus(result.Result.ToString());
    }

    private void RefreshButtons()
    {
        _standButton.IsEnabled = !_stand;
        _animationButton.IsEnabled = _stand;
        _maximum.IsEnabled = _stand && _scene is not null && _search is null && IsInputValid;
        foreach (var button in _previewActions.Children.OfType<Button>()) button.IsEnabled = IsInputValid;
    }

    private void RefreshDetails()
    {
        if (_stand && _result is { } result && _scene is { } scene)
        {
            var details = Format("ResultDetails", result.Angle, scene.Run.ReleaseDistance, result.Boost, result.Range, result.Speed);
            if (result.Contact is { } impact)
            {
                var part = _localize("ThrowingGames.Projectile." + (impact.Part == ThrowingGameProjectilePart.Blade ? "Blade" : "Handle"));
                details += " " + Format("Damage", part, result.Remaining);
                if (result.EmbedChance is { } chance) details += " " + Format("EmbedChance", chance * 100);
            }
            _details.Text = details;
        }
        else _details.Text = _stand && _scene is { Scale: not 1 } ? T("InferredScale") : "";
    }

    private void SetStatus(string key, params object[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        _status.Text = Format(key, args);
    }

    private string T(string key) => _localize(Prefix + key);
    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private Button Command(Panel target, string key, Action action)
    {
        var button = new Button { Padding = new(9, 4, 9, 4), Margin = new(0, 2, 7, 2) };
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.Click += (_, _) => action();
        target.Children.Add(button);
        _commands.Add(button, key);
        return button;
    }

    private static TextBlock Note(string key)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 6, 3) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(text, Prefix + key);
        return text;
    }

    private sealed class Field
    {
        private readonly TextBlock _label;
        private readonly Slider _slider;
        private readonly TextBox _text;
        private readonly double _maximum;
        private bool _sync;

        internal Field(Panel root, string key, double value, double maximum, Action changed)
        {
            _maximum = maximum;
            var row = new WrapPanel { Margin = new(0, 4, 15, 5) };
            root.Children.Add(row);
            _label = Note(key + ".Label");
            _label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(_label);
            _slider = new Slider { Width = 104, Minimum = 0, Maximum = maximum, Value = value, SmallChange = 1,
                LargeChange = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 8, 0) };
            _text = new TextBox { Width = 66, MaxLength = 12, Text = Number(value) };
            AutomationProperties.SetAutomationId(_slider, Prefix + key + ".Slider");
            AutomationProperties.SetAutomationId(_text, Prefix + key);
            row.Children.Add(_slider);
            row.Children.Add(_text);
            _slider.ValueChanged += (_, _) =>
            {
                if (_sync) return;
                _sync = true;
                _text.Text = Number(Math.Round(_slider.Value, 1));
                _sync = false;
                changed();
            };
            _text.TextChanged += (_, _) =>
            {
                if (_sync) return;
                if (Value is { } number)
                {
                    _sync = true;
                    _slider.Value = number;
                    _sync = false;
                }
                changed();
            };
        }

        internal double? Value => (double.TryParse(_text.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
                || double.TryParse(_text.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            && value >= 0 && value <= _maximum ? value : null;

        internal void Configure(string label)
        {
            _label.Text = label;
            AutomationProperties.SetName(_slider, label);
            AutomationProperties.SetName(_text, label);
        }

        private static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
    }
}
