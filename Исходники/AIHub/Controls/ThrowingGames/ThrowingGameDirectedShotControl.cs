using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal enum ThrowingGameDirectedShotAvailability { Loading, NoSurface, NoMarkers, Ready }
internal enum ThrowingGameTargetShotPreviewStatus { Calculating, Ready, Blocked }

internal sealed record ThrowingGameDirectedShotSettings(double Power = .55, double X = 0, double Y = 0, double Z = 0);

internal sealed class ThrowingGameDirectedShotControl : UserControl
{
    private const string Prefix = "ThrowingGames.Calibration.DirectedShot.";

    private readonly CheckBox _mode = new()
    {
        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
        Margin = new Thickness(0, 0, 16, 8)
    };
    private readonly CheckBox _targetMode = new()
    {
        Margin = new Thickness(0, 0, 16, 8)
    };
    private readonly TextBlock _status = new()
    {
        Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap
    };
    private readonly WrapPanel _tools = new();
    private readonly SliderField _power;
    private readonly SliderField _x;
    private readonly SliderField _y;
    private readonly SliderField _z;
    private readonly Button _fire;
    private readonly Button _reset;
    private Func<string, string> _localize;
    private ThrowingGameDirectedShotAvailability _availability;
    private string? _previewStatus;
    private bool _previewCanFire = true;
    private ThrowingGameTargetShotPreviewStatus _targetPreview;
    private string? _targetPreviewStatus;
    private bool _metric;
    private bool _side;
    private bool _restoring;

    internal ThrowingGameDirectedShotControl(Func<string, string> localize)
    {
        _localize = localize;
        var resources = new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        };
        _mode.Style = _targetMode.Style = (Style)resources[typeof(CheckBox)];
        var sliderStyle = (Style)resources[typeof(Slider)];
        _power = new("Power", 0, 100, 1, sliderStyle);
        _x = new("X", -1, 1, .01, sliderStyle);
        _y = new("Y", -1, 1, .01, sliderStyle);
        _z = new("Z", -1, 1, .01, sliderStyle);
        ToolTipService.SetShowOnDisabled(_z.Slider, true);
        _fire = ActionButton("Fire", (Style)resources["SettingsPrimaryActionStyle"]);
        _reset = ActionButton("Reset", (Style)resources["SettingsActionButtonStyle"]);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        SetId(this, "Workspace");
        SetId(_mode, "Toggle");
        SetId(_targetMode, "TargetToggle");
        SetId(_status, "Status");

        _tools.Children.Add(_power.Panel);
        _tools.Children.Add(_x.Panel);
        _tools.Children.Add(_y.Panel);
        _tools.Children.Add(_z.Panel);
        _tools.Children.Add(_fire);
        _tools.Children.Add(_reset);
        var modes = new WrapPanel();
        modes.Children.Add(_mode);
        modes.Children.Add(_targetMode);
        var layout = new StackPanel();
        layout.Children.Add(modes);
        layout.Children.Add(_status);
        layout.Children.Add(_tools);
        Content = layout;

        RestoreSettings();
        _power.Slider.ValueChanged += OnSliderChanged;
        _x.Slider.ValueChanged += OnSliderChanged;
        _y.Slider.ValueChanged += OnSliderChanged;
        _z.Slider.ValueChanged += OnSliderChanged;
        _mode.Checked += OnModeChanged;
        _mode.Unchecked += OnModeChanged;
        _targetMode.Checked += OnTargetModeChanged;
        _targetMode.Unchecked += OnTargetModeChanged;
        _fire.Click += (_, _) =>
        {
            if (CanFire) FireRequested?.Invoke(Settings);
        };
        _reset.Click += (_, _) => Reset();
        Configure(localize);
    }

    internal event Action<bool>? ModeChanged;
    internal event Action<bool>? TargetModeChanged;
    internal event Action<ThrowingGameDirectedShotSettings>? SettingsChanged;
    internal event Action<ThrowingGameDirectedShotSettings>? FireRequested;
    internal event Action? ResetRequested;

    internal bool ModeEnabled => _mode.IsChecked == true;
    internal bool TargetModeEnabled => ModeEnabled && _targetMode.IsChecked == true;
    internal ThrowingGameDirectedShotSettings Settings { get; private set; } = new();
    private bool CanFire => ModeEnabled && _availability == ThrowingGameDirectedShotAvailability.Ready
        && (TargetModeEnabled ? _targetPreview == ThrowingGameTargetShotPreviewStatus.Ready : _previewCanFire);

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _mode.Content = Local("Toggle");
        _targetMode.Content = Local("TargetToggle");
        _power.SetLabel(Local("Power"));
        _x.SetLabel(Local("X"));
        _y.SetLabel(Local("Y"));
        _z.SetLabel(Local("Z"));
        _fire.Content = Local("Fire");
        _reset.Content = Local("Reset");
        RefreshControls();
    }

    internal void SetMode(bool enabled) => _mode.IsChecked = enabled;

    internal void SetAvailability(ThrowingGameDirectedShotAvailability availability)
    {
        if (_availability == availability) return;
        _availability = availability;
        if (availability != ThrowingGameDirectedShotAvailability.Ready) ResetTargetPreview();
        RefreshControls();
    }

    internal void SetPreviewStatus(string? statusKey, bool fireEnabled = true)
    {
        if (_previewStatus == statusKey && _previewCanFire == fireEnabled) return;
        _previewStatus = statusKey;
        _previewCanFire = fireEnabled;
        RefreshControls();
    }

    internal void SetTargetPreviewStatus(ThrowingGameTargetShotPreviewStatus status, string? statusKey = null)
    {
        if (_targetPreview == status && _targetPreviewStatus == statusKey) return;
        _targetPreview = status;
        _targetPreviewStatus = statusKey;
        RefreshControls();
    }

    internal void SetScale(double maximumOffset, bool metric, bool side)
    {
        if (!(maximumOffset > 0) || !double.IsFinite(maximumOffset)) return;
        _metric = metric;
        _side = side;
        _restoring = true;
        _x.SetRange(maximumOffset);
        _y.SetRange(maximumOffset);
        _z.SetRange(maximumOffset);
        _z.Slider.IsEnabled = !side;
        if (side) _z.Slider.Value = 0;
        _restoring = false;
        UpdateSettingsFromSliders();
    }

    private void OnModeChanged(object sender, RoutedEventArgs args)
    {
        ResetTargetPreview();
        RefreshControls();
        ModeChanged?.Invoke(ModeEnabled);
    }

    private void OnTargetModeChanged(object sender, RoutedEventArgs args)
    {
        ResetTargetPreview();
        RefreshControls();
        TargetModeChanged?.Invoke(TargetModeEnabled);
    }

    private void ResetTargetPreview()
    {
        _targetPreview = ThrowingGameTargetShotPreviewStatus.Calculating;
        _targetPreviewStatus = null;
    }

    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (!_restoring) UpdateSettingsFromSliders();
    }

    private void UpdateSettingsFromSliders()
    {
        var settings = new ThrowingGameDirectedShotSettings(_power.Slider.Value / 100, _x.Slider.Value,
            _y.Slider.Value, _side ? 0 : _z.Slider.Value);
        var changed = Settings != settings;
        Settings = settings;
        RefreshControls();
        if (changed) SettingsChanged?.Invoke(Settings);
    }

    private void Reset()
    {
        if (TargetModeEnabled)
        {
            SetTargetPreviewStatus(ThrowingGameTargetShotPreviewStatus.Calculating);
            ResetRequested?.Invoke();
            return;
        }
        var previous = Settings;
        Settings = new();
        RestoreSettings();
        RefreshControls();
        ResetRequested?.Invoke();
        if (Settings != previous) SettingsChanged?.Invoke(Settings);
    }

    private void RestoreSettings()
    {
        _restoring = true;
        _power.Slider.Value = Settings.Power * 100;
        _x.Slider.Value = Settings.X;
        _y.Slider.Value = Settings.Y;
        _z.Slider.Value = Settings.Z;
        _restoring = false;
    }

    private void RefreshControls()
    {
        var showTools = ModeEnabled && _availability == ThrowingGameDirectedShotAvailability.Ready;
        _tools.Visibility = showTools ? Visibility.Visible : Visibility.Collapsed;
        _targetMode.Visibility = ModeEnabled ? Visibility.Visible : Visibility.Collapsed;
        var sliderVisibility = TargetModeEnabled ? Visibility.Collapsed : Visibility.Visible;
        _power.Panel.Visibility = _x.Panel.Visibility = _y.Panel.Visibility = _z.Panel.Visibility = sliderVisibility;
        _status.Visibility = ModeEnabled ? Visibility.Visible : Visibility.Collapsed;
        _fire.IsEnabled = CanFire;
        _power.Value.Text = Format("PowerValue", Settings.Power * 100);
        var units = _metric ? "OffsetMeters" : "OffsetUnits";
        _x.Value.Text = Format(units, Settings.X);
        _y.Value.Text = Format(units, Settings.Y);
        _z.Value.Text = Format(units, Settings.Z);
        _z.Slider.ToolTip = _side ? Local("PlanarDepth") : null;
        _status.Text = Local(_availability switch
        {
            ThrowingGameDirectedShotAvailability.Loading => "Loading",
            ThrowingGameDirectedShotAvailability.NoSurface => "NoSurface",
            ThrowingGameDirectedShotAvailability.NoMarkers => "NoMarkers",
            _ when TargetModeEnabled => _targetPreviewStatus ?? TargetStatusKey(),
            _ => _previewStatus ?? "Ready"
        });
    }

    private string TargetStatusKey() => _targetPreview switch
    {
        ThrowingGameTargetShotPreviewStatus.Ready => "TargetReady",
        ThrowingGameTargetShotPreviewStatus.Blocked => "TargetBlocked",
        _ => "TargetCalculating"
    };

    private string Local(string name) => _localize(Prefix + name);

    private string Format(string name, double value) => string.Format(CultureInfo.CurrentCulture, Local(name), value);

    private static void SetId(DependencyObject control, string name) => AutomationProperties.SetAutomationId(control, Prefix + name);

    private static Button ActionButton(string name, Style style)
    {
        var button = new Button
        {
            Style = style, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 8)
        };
        SetId(button, name);
        return button;
    }

    private sealed class SliderField
    {
        private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis };

        internal SliderField(string name, double minimum, double maximum, double step, Style style)
        {
            Slider = new Slider
            {
                Style = style, Minimum = minimum, Maximum = maximum,
                TickFrequency = step, SmallChange = step, LargeChange = step * 10,
                IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Margin = new Thickness(0, 3, 0, 0)
            };
            _label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            Value.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var caption = new DockPanel();
            DockPanel.SetDock(Value, System.Windows.Controls.Dock.Right);
            caption.Children.Add(Value);
            caption.Children.Add(_label);
            Panel.Children.Add(caption);
            Panel.Children.Add(Slider);
            SetId(Slider, name);
            AutomationProperties.SetLabeledBy(Slider, _label);
        }

        internal Slider Slider { get; }
        internal TextBlock Value { get; } = new()
        {
            Margin = new Thickness(8, 0, 0, 0), MaxWidth = 96, TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Right
        };
        internal StackPanel Panel { get; } = new() { Width = 208, Margin = new Thickness(0, 0, 16, 8) };

        internal void SetLabel(string label)
        {
            _label.Text = label;
            AutomationProperties.SetName(Slider, label);
        }

        internal void SetRange(double maximum)
        {
            Slider.Minimum = -maximum;
            Slider.Maximum = maximum;
            Slider.TickFrequency = Slider.SmallChange = maximum / 100;
            Slider.LargeChange = maximum / 10;
        }
    }
}
