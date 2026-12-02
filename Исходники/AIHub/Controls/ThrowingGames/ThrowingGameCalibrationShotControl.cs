using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal enum ThrowingGameCalibrationShotAvailability { Loading, Unavailable, Ready }

internal sealed record ThrowingGameCalibrationShotSetup(ThrowingGameImagePoint? Start = null,
    ThrowingGameImagePoint? Direction = null, double Height = .5, double Power = 0);

internal sealed class ThrowingGameCalibrationShotControl : UserControl
{
    private const string Prefix = "ThrowingGames.Calibration.Shot.";

    private readonly CheckBox _mode = new()
    {
        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 16, 8)
    };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _tools = new();
    private readonly Slider _height = CreateSlider(3, .05);
    private readonly Slider _power = CreateSlider(100, 1);
    private readonly TextBlock _heightLabel = Text();
    private readonly TextBlock _heightValue = Text(secondary: true);
    private readonly TextBlock _powerLabel = Text();
    private readonly TextBlock _powerValue = Text(secondary: true);
    private readonly StackPanel _heightPanel;
    private readonly StackPanel _powerPanel;
    private readonly Button _fire = ActionButton();
    private readonly Button _reset = ActionButton();

    private Func<string, string> _localize;
    private ThrowingGameCalibrationShotAvailability _availability;
    private string? _outcome;
    private bool _metricHeight = true;
    private bool _pointRejected;
    private bool _restoringControls;

    internal ThrowingGameCalibrationShotControl(Func<string, string> localize)
    {
        _localize = localize;
        var resources = new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        };
        _mode.Style = (Style)resources[typeof(CheckBox)];
        _height.Style = _power.Style = (Style)resources[typeof(Slider)];
        _fire.Style = (Style)resources["SettingsPrimaryActionStyle"];
        _reset.Style = (Style)resources["SettingsActionButtonStyle"];
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        SetId(this, "Workspace");
        SetId(_mode, "Toggle");
        SetId(_height, "Height");
        SetId(_power, "Power");
        SetId(_fire, "Fire");
        SetId(_reset, "Reset");
        SetId(_status, "Status");
        AutomationProperties.SetLabeledBy(_height, _heightLabel);
        AutomationProperties.SetLabeledBy(_power, _powerLabel);

        _heightPanel = SliderPanel(_height, _heightLabel, _heightValue);
        _powerPanel = SliderPanel(_power, _powerLabel, _powerValue);
        _tools.Children.Add(_heightPanel);
        _tools.Children.Add(_powerPanel);
        _tools.Children.Add(_fire);
        _tools.Children.Add(_reset);

        var layout = new StackPanel();
        layout.Children.Add(_mode);
        layout.Children.Add(_status);
        layout.Children.Add(_tools);
        Content = layout;

        UpdateSliderValues();
        _height.ValueChanged += SliderChanged;
        _power.ValueChanged += SliderChanged;
        _mode.Checked += OnModeChanged;
        _mode.Unchecked += OnModeChanged;
        _fire.Click += (_, _) =>
        {
            if (CanFire) FireRequested?.Invoke(Setup);
        };
        _reset.Click += (_, _) => Reset();
        Configure(localize);
    }

    internal event Action<bool>? ModeChanged;
    internal event Action<ThrowingGameCalibrationShotSetup>? SetupChanged;
    internal event Action<ThrowingGameCalibrationShotSetup>? FireRequested;
    internal event Action? ResetRequested;

    internal bool ModeEnabled => _mode.IsChecked == true;
    internal void SetMode(bool enabled) => _mode.IsChecked = enabled;
    internal ThrowingGameCalibrationShotSetup Setup { get; private set; } = new();
    private bool _nextPickStartsNew;

    private bool CanFire => ModeEnabled && _availability == ThrowingGameCalibrationShotAvailability.Ready
        && Setup.Start is not null && (Setup.Power == 0 || Setup.Direction is not null);

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _mode.Content = Local("Toggle");
        _heightLabel.Text = Local("Height");
        _powerLabel.Text = Local("Power");
        _fire.Content = Local("Fire");
        _reset.Content = Local("Reset");
        AutomationProperties.SetName(_height, _heightLabel.Text);
        AutomationProperties.SetName(_power, _powerLabel.Text);
        RefreshControls();
    }

    internal void SetAvailability(ThrowingGameCalibrationShotAvailability availability)
    {
        if (_availability == availability) return;
        _availability = availability;
        _pointRejected = false;
        RefreshControls();
    }

    internal void SetHeightScale(double maximum, bool metric)
    {
        if (!(maximum > 0) || !double.IsFinite(maximum)) return;
        var previous = Setup;
        Setup = Setup with { Height = Setup.Start is null ? maximum / 6 : Math.Min(Setup.Height, maximum) };
        _metricHeight = metric;
        _restoringControls = true;
        _height.Maximum = maximum;
        _height.TickFrequency = _height.SmallChange = maximum / 60;
        _height.LargeChange = maximum / 6;
        UpdateSliderValues();
        RefreshControls();
        if (Setup != previous) SetupChanged?.Invoke(Setup);
    }

    internal bool PlacePoint(double u, double v)
    {
        if (!ModeEnabled || _availability != ThrowingGameCalibrationShotAvailability.Ready
            || u is not (>= 0 and <= 1) || v is not (>= 0 and <= 1)) return false;
        var point = new ThrowingGameImagePoint(u, v);
        var newStart = Setup.Start is null || _nextPickStartsNew;
        _nextPickStartsNew = false;
        if (newStart) _outcome = null;
        UpdateSetup(newStart ? Setup with { Start = point, Direction = null, Power = 0 } : Setup with { Direction = point });
        return true;
    }

    internal void MarkFired()
    {
        _nextPickStartsNew = true;
        _pointRejected = false;
        RefreshControls();
    }

    internal void RejectPoint()
    {
        if (!ModeEnabled || _availability != ThrowingGameCalibrationShotAvailability.Ready) return;
        _pointRejected = true;
        RefreshControls();
    }

    internal void SetOutcome(string? key)
    {
        if (_outcome == key) return;
        _outcome = key;
        RefreshControls();
    }

    internal void Reset()
    {
        var changed = ClearSetup();
        ResetRequested?.Invoke();
        if (changed) SetupChanged?.Invoke(Setup);
    }

    private bool ClearSetup()
    {
        var previous = Setup;
        Setup = new ThrowingGameCalibrationShotSetup(Height: _height.Maximum / 6);
        _pointRejected = false;
        _outcome = null;
        _nextPickStartsNew = false;
        UpdateSliderValues();
        RefreshControls();
        return Setup != previous;
    }

    private void SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (_restoringControls) return;
        UpdateSetup(Setup with { Height = _height.Value, Power = _power.Value / 100 });
    }

    private void OnModeChanged(object sender, RoutedEventArgs args)
    {
        if (ModeEnabled) RefreshControls();
        else ClearSetup();
        ModeChanged?.Invoke(ModeEnabled);
    }

    private void UpdateSetup(ThrowingGameCalibrationShotSetup setup)
    {
        var changed = Setup != setup;
        Setup = setup;
        _pointRejected = false;
        UpdateSliderValues();
        RefreshControls();
        if (changed) SetupChanged?.Invoke(Setup);
    }

    private void UpdateSliderValues()
    {
        _restoringControls = true;
        _height.Value = Setup.Height;
        _power.Value = Setup.Power * 100;
        _restoringControls = false;
    }

    private void RefreshControls()
    {
        var hasStart = Setup.Start is not null;
        var hasDirection = Setup.Direction is not null;
        _tools.Visibility = ModeEnabled && _availability == ThrowingGameCalibrationShotAvailability.Ready
            ? Visibility.Visible : Visibility.Collapsed;
        _heightPanel.Visibility = _fire.Visibility = _reset.Visibility = hasStart ? Visibility.Visible : Visibility.Hidden;
        _powerPanel.Visibility = hasDirection ? Visibility.Visible : Visibility.Hidden;
        _fire.IsEnabled = CanFire;
        _heightValue.Text = string.Format(CultureInfo.CurrentCulture,
            Local(_metricHeight ? "HeightValue" : "HeightSceneValue"), Setup.Height);
        _powerValue.Text = string.Format(CultureInfo.CurrentCulture, Local("PowerValue"), Setup.Power * 100);
        _power.ToolTip = Setup.Power == 0 ? Local("Drop") : null;
        var statusKey = _availability switch
        {
            ThrowingGameCalibrationShotAvailability.Loading => "Loading",
            ThrowingGameCalibrationShotAvailability.Unavailable => "Unavailable",
            _ when _pointRejected => hasStart ? "PickAimSurface" : "PickSurface",
            _ when _outcome is not null => _outcome,
            _ when _nextPickStartsNew => "PickNewStart",
            _ when !hasStart => "PickStart",
            _ when !hasDirection => "PickDirection",
            _ => null
        };
        _status.Visibility = !ModeEnabled ? Visibility.Collapsed : statusKey is null ? Visibility.Hidden : Visibility.Visible;
        _status.Text = Local(statusKey ?? "PickDirection");
    }

    private string Local(string key) => _localize(Prefix + key);

    private static void SetId(DependencyObject control, string name) => AutomationProperties.SetAutomationId(control, Prefix + name);

    private static Slider CreateSlider(double maximum, double step) => new()
    {
        Maximum = maximum,
        TickFrequency = step,
        SmallChange = step,
        LargeChange = step * 10,
        IsSnapToTickEnabled = true,
        IsMoveToPointEnabled = true,
        Margin = new Thickness(0, 3, 0, 0)
    };

    private static Button ActionButton() => new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 12, 8)
    };

    private static TextBlock Text(bool secondary = false)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush");
        return text;
    }

    private static StackPanel SliderPanel(Slider slider, TextBlock label, TextBlock value)
    {
        var panel = new StackPanel { Width = 208, Margin = new Thickness(0, 0, 16, 8) };
        var caption = new DockPanel();
        value.Margin = new Thickness(8, 0, 0, 0);
        value.TextAlignment = TextAlignment.Right;
        DockPanel.SetDock(value, System.Windows.Controls.Dock.Right);
        caption.Children.Add(value);
        caption.Children.Add(label);
        panel.Children.Add(caption);
        panel.Children.Add(slider);
        return panel;
    }
}
