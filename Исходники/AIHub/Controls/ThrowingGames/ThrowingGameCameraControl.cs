using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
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

internal sealed partial class ThrowingGameCameraControl : UserControl
{
    internal const string Prefix = "ThrowingGames.Camera.";
    private readonly ThrowingGameStandControl _stand;
    private readonly FrameworkElement _view;
    private readonly ThrowingGameCameraPlayback _playback;
    private readonly ComboBox _aim = new() { MinWidth = 160, MaxWidth = 350, Margin = new(0, 0, 14, 0) };
    private readonly Slider _speed = new()
    {
        Minimum = ThrowingGameCameraSettings.MinSpeed, Maximum = ThrowingGameCameraSettings.MaxSpeed,
        TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 10, Width = 140
    };
    private readonly TextBox _speedText = new() { Width = 52, Margin = new(6, 0, 0, 0), MaxLength = 3 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 0) };
    private readonly Dictionary<FrameworkElement, string> _labels = [];
    private readonly Dictionary<int, ThrowingGameStandTrial> _trials = [];
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Button _play;
    private readonly Button _stop;
    private readonly Button _reset;
    private Func<string, string> _localize;
    private ThrowingGameCameraStage _stage;
    private ThrowingGameStandTrial? _trial;
    private CancellationTokenSource? _request;
    private string _statusKey = "Preparing";
    private object[] _statusArgs = [];
    private bool _refreshing;

    internal ThrowingGameCameraControl(Func<string, string> localize, ThrowingGameStandControl stand,
        ThrowingGameCameraSettings? saved)
    {
        _localize = localize;
        _stand = stand;
        var aimId = stand.LastTrial is not null && stand.LastAim is { } index ? stand.CameraInstances[index].Placement.Id : (Guid?)null;
        Settings = saved ?? new(AimId: aimId);
        if (Settings.AimId is { } aim && !stand.CameraInstances.Any(item => item.Placement.Id == aim))
            Settings = Settings with { AimId = null };
        _playback = stand.IsSide ? new ThrowingGameSideCameraPlayback(stand.CreateSideCameraView())
            : new ThrowingGameTopCameraPlayback(stand);
        _view = _playback.Viewport;
        _playback.EnableEditor(EditStagePose, RefreshCards);
        _playback.Idle();
        Identify(this, "Title", "Workspace");
        Identify(_view, "View", "Viewport");
        Identify(_status, "Status", "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });

        var root = new DockPanel();
        var header = new Grid();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var optionsPanel = new StackPanel();
        header.Children.Add(optionsPanel);
        var title = Label("Title");
        title.FontWeight = FontWeights.SemiBold;
        title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        optionsPanel.Children.Add(title);
        var options = new WrapPanel { Margin = new(0, 6, 0, 4) };
        optionsPanel.Children.Add(options);
        options.Children.Add(Label("Aim"));
        Identify(_aim, "Aim", "Aim");
        options.Children.Add(_aim);
        options.Children.Add(Label("Speed"));
        Identify(_speed, "Speed", "SpeedSlider");
        Identify(_speedText, "Speed", "SpeedValue");
        options.Children.Add(_speed);
        options.Children.Add(_speedText);
        _speed.Value = Settings.SpeedPercent;
        RefreshSpeedText();

        var actions = new WrapPanel { Margin = new(0, 0, 0, 4) };
        optionsPanel.Children.Add(actions);
        _play = Command(actions, "Play", Start, primary: true);
        _stop = Command(actions, "Stop", Stop);
        _reset = Command(actions, "Reset", () =>
        {
            EditStagePose(DefaultPose(_stage));
            ShowStageFrame();
            _view.Focus();
        });
        ArrangeCameraHeader(header, BuildCards());
        var footer = new StackPanel { Margin = new(0, 2, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        footer.Children.Add(_status);
        footer.Children.Add(Label("Controls"));
        root.Children.Add(footer);
        var border = new Border { Child = _view, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        root.Children.Add(border);
        Content = root;
        Configure(localize);
        _aim.SelectionChanged += (_, _) =>
        {
            if (_refreshing || _aim.SelectedIndex < 0) return;
            var id = _aim.SelectedIndex == 0 ? (Guid?)null : _stand.CameraInstances[_aim.SelectedIndex - 1].Placement.Id;
            Change(Settings with { AimId = id });
            _ = PrepareAsync();
        };
        _speed.ValueChanged += (_, _) =>
        {
            Change(Settings with { SpeedPercent = (int)_speed.Value });
            RefreshSpeedText();
        };
        _speedText.LostKeyboardFocus += (_, _) => CommitSpeedText();
        _speedText.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            CommitSpeedText();
            args.Handled = true;
        };
        Loaded += (_, _) => _ = PrepareAsync();
        Unloaded += (_, _) =>
        {
            CancelPreparation();
            _timer.Stop();
            _clock.Reset();
        };
        _timer.Tick += (_, _) => RenderPreview();
        RefreshActions();
        ShowStageFrame();
    }

    internal ThrowingGameCameraSettings Settings { get; private set; }
    internal ThrowingGameStandTrial? Trial => _trial;
    internal event Action? Changed;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        foreach (var (element, key) in _labels)
        {
            if (ReferenceEquals(element, _status)) continue;
            var text = T(key);
            if (element is TextBlock block) block.Text = text;
            if (element is Button button) button.Content = text;
            AutomationProperties.SetName(element, text);
        }
        var choices = new[] { T("Target") }.Concat(_stand.CameraInstances.Select((instance, index) =>
            Format("Object", index + 1, instance.Part.Name))).ToArray();
        _refreshing = true;
        _aim.ItemsSource = choices;
        _aim.SelectedIndex = 1 + Array.FindIndex(_stand.CameraInstances, instance => instance.Placement.Id == Settings.AimId);
        _refreshing = false;
        RefreshCards();
        SetStatus(_statusKey, _statusArgs);
    }

    private async Task PrepareAsync()
    {
        CancelPreparation();
        var choice = _aim.SelectedIndex;
        if (_trials.TryGetValue(choice, out var cached))
        {
            SetTrial(cached);
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _request = request;
        _trial = null;
        _playback.Idle();
        ShowStageFrame();
        SetStatus("Preparing");
        RefreshActions();
        try
        {
            var trial = await _stand.CameraTrialAsync(choice <= 0 ? null : choice - 1, request.Token);
            if (!ReferenceEquals(request, _request) || request.IsCancellationRequested) return;
            _trials[choice] = trial;
            SetTrial(trial);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            Trace.TraceWarning("Throwing game camera preview: {0}.", error.GetType().Name);
            if (ReferenceEquals(request, _request)) SetStatus("Failed");
        }
        finally
        {
            if (ReferenceEquals(request, _request)) _request = null;
            RefreshActions();
        }
    }

    private void SetTrial(ThrowingGameStandTrial trial)
    {
        _trial = trial;
        SetStatus("Ready");
        ShowStageFrame();
        RefreshActions();
    }

    private void CancelPreparation()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
    }

    private void Start()
    {
        if (_trial is null || _request is not null || _timer.IsEnabled) return;
        _playback.Idle();
        _clock.Restart();
        _timer.Start();
        SetStatus("Playing");
        RefreshActions();
        RenderPreview();
    }

    private void Stop()
    {
        _timer.Stop();
        _clock.Reset();
        ShowStageFrame();
        SetStatus("Ready");
        RefreshActions();
    }

    private void RenderPreview()
    {
        if (_trial is not { } trial) return;
        var elapsed = _clock.Elapsed.TotalSeconds;
        var timeline = new ThrowingGameCameraTimeline(_playback.ReleaseTime, trial.Flight.Time, Settings.SpeedPercent / 100d);
        _playback.Render(trial, elapsed, timeline.SampleTime(elapsed));
        _playback.ShowCamera(timeline.CameraAt(elapsed, Pose(ThrowingGameCameraStage.Release),
            Pose(ThrowingGameCameraStage.Flight), Pose(ThrowingGameCameraStage.Landing)));
        var afterFlight = ThrowingGameStandSequence.LastAction(trial) - trial.Flight.Time;
        if (elapsed < Math.Max(_playback.RigDuration, timeline.LandingTime + afterFlight + .65)) return;
        _timer.Stop();
        _clock.Stop();
        SelectStage(ThrowingGameCameraStage.Landing, showFrame: false);
        SetStatus(trial.Hit switch
        {
            ThrowingGameStandHit.Direct => "DirectHit",
            ThrowingGameStandHit.Chain => "ChainHit",
            _ when trial.FirstPart is not null => "PartHit",
            _ when trial.Flight.Result == ThrowingGameLauncherResult.Obstacle => "TerrainHit",
            _ => "Miss"
        }, trial.Points);
        RefreshActions();
    }

    private void ShowStageFrame()
    {
        if (_timer.IsEnabled) return;
        if (_trial is { } trial) _playback.RenderStage(trial, _stage);
        _playback.ShowCamera(EditingPose(_stage));
    }

    private ThrowingGameCameraPose Pose(ThrowingGameCameraStage stage) => Settings.Pose(stage) ?? DefaultPose(stage);

    private ThrowingGameCameraPose DefaultPose(ThrowingGameCameraStage stage) => _playback.DefaultPose(stage, _trial);

    private void RefreshActions()
    {
        var playing = _timer.IsEnabled;
        _aim.IsEnabled = !playing;
        _play.IsEnabled = !playing && _trial is not null && _request is null;
        _stop.IsEnabled = playing;
        _reset.IsEnabled = !playing && _trial is not null;
        _playback.SetEditable(_reset.IsEnabled);
        _speed.IsEnabled = _speedText.IsEnabled = !playing;
        RefreshCards();
    }

    private void CommitSpeedText()
    {
        if (int.TryParse(_speedText.Text, out var value))
            _speed.Value = Math.Clamp(value, ThrowingGameCameraSettings.MinSpeed, ThrowingGameCameraSettings.MaxSpeed);
        RefreshSpeedText();
    }

    private void RefreshSpeedText() => _speedText.Text = Settings.SpeedPercent.ToString(CultureInfo.CurrentCulture);

    private void Change(ThrowingGameCameraSettings settings)
    {
        if (Settings == settings) return;
        Settings = settings;
        Changed?.Invoke();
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
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 6, 3) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Identify(label, key, key + "Label");
        return label;
    }

    private void Identify(FrameworkElement element, string key, string id)
    {
        _labels[element] = key;
        AutomationProperties.SetAutomationId(element, Prefix + id);
    }

    private string T(string key) =>
        _localize(Prefix + (_stand.IsSide && key is ("Title" or "Aim" or "View" or "Release" or "Play" or "Preparing" or "Playing")
            ? "Side" + key : key));
    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private void SetStatus(string key, params object[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        _status.Text = Format(key, args);
    }
}
