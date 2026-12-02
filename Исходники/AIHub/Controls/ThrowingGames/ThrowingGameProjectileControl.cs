using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Panel = System.Windows.Controls.Panel;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameProjectileControl : UserControl
{
    private const string Prefix = "ThrowingGames.Projectile.";
    private readonly ThrowingGameProjectileViewport _viewport = new();
    private readonly Dictionary<string, TextBox> _fields = [];
    private readonly List<(ContentControl Control, string Key)> _commands = [];
    private readonly List<(TextBlock Text, string Key)> _labels = [];
    private readonly List<(Slider Slider, string Key)> _sliders = [];
    private readonly TextBlock _error = Note("Validation");
    private readonly TextBlock _status = Note("TrialStatus");
    private readonly TextBlock _textureStatus = Note("TextureStatus");
    private readonly TextBox _style = new() { MinWidth = 210, MaxLength = ThrowingGameProjectileTextureWork.MaximumStyle };
    private readonly Button _drop;
    private readonly Button _throw;
    private readonly Button _generate;
    private readonly Button _cancelGeneration;
    private readonly Button _applyTexture;
    private readonly Button _discardTexture;
    private readonly Button _resetTexture;
    private Func<string, string> _localize;
    private readonly Func<string, CancellationToken, Task<ThrowingGameProjectileTextures>>? _generateAsync;
    private CancellationTokenSource? _generation;
    private ThrowingGameProjectileTextures? _applied;
    private ThrowingGameProjectileTextures? _preview;
    private bool _initializing;
    private string _impactDetails = "";
    private string? _textureStatusKey;

    internal ThrowingGameProjectileControl(Func<string, string> localize, ThrowingGameProjectileSettings settings,
        ThrowingGameProjectileTextures? textures, Func<string, CancellationToken, Task<ThrowingGameProjectileTextures>>? generateAsync)
    {
        _localize = localize;
        _initializing = true;
        Settings = settings;
        _applied = textures;
        _generateAsync = generateAsync;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        AutomationProperties.SetAutomationId(_viewport, Prefix + "Viewport");
        AutomationProperties.SetAutomationId(_style, Prefix + "TextureStyle");

        var root = new DockPanel();
        var heading = Heading("Title");
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var hint = Label("Hint");
        DockPanel.SetDock(hint, Dock.Top);
        root.Children.Add(hint);

        var settingsPanel = new StackPanel { Margin = new(0, 0, 13, 0) };
        var physics = new ScrollViewer
        {
            Content = settingsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Width = 310
        };
        DockPanel.SetDock(physics, Dock.Right);
        root.Children.Add(physics);
        settingsPanel.Children.Add(Heading("Physics"));
        AddField(settingsPanel, "Mass", settings.MassKg, (.01, 100, .1, 10000));
        AddField(settingsPanel, "BladeDurability", settings.BladeDurability, (1, 250, 1, 100000));
        AddField(settingsPanel, "HandleDurability", settings.HandleDurability, (1, 250, 1, 100000));
        AddField(settingsPanel, "ContactDamage", settings.ContactDamage, (0, 100, 1, 100000));
        AddField(settingsPanel, "Deviation", settings.GuaranteedDeviation, (0, 89.9, .1, 89.999));
        AddField(settingsPanel, "ThresholdChance", settings.ChanceAtThreshold, (0, 100, 1, 100));

        settingsPanel.Children.Add(Heading("Center"));
        AddField(settingsPanel, "CenterX", settings.Center.X);
        AddField(settingsPanel, "CenterY", settings.Center.Y);
        AddField(settingsPanel, "CenterZ", settings.Center.Z);
        settingsPanel.Children.Add(Command("ResetCenter", ResetCenter));
        settingsPanel.Children.Add(_error);

        settingsPanel.Children.Add(Heading("Texture"));
        settingsPanel.Children.Add(Label("TextureStyle"));
        _style.Margin = new(0, 0, 0, 5);
        settingsPanel.Children.Add(_style);
        var textureTools = new WrapPanel();
        _generate = Command("Generate", () => _ = GenerateAsync());
        _cancelGeneration = Command("CancelGeneration", () => _generation?.Cancel());
        _applyTexture = Command("ApplyTexture", ApplyTexture);
        _discardTexture = Command("DiscardTexture", DiscardTexture);
        _resetTexture = Command("ResetTexture", ResetTexture);
        foreach (var item in new[] { _generate, _cancelGeneration, _applyTexture, _discardTexture, _resetTexture })
            textureTools.Children.Add(item);
        settingsPanel.Children.Add(textureTools);
        settingsPanel.Children.Add(_textureStatus);

        var preview = new DockPanel { Margin = new(13, 0, 0, 0) };
        var previewTools = new WrapPanel { Margin = new(0, 0, 0, 3) };
        var collider = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 10, 3) };
        collider.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(collider, Prefix + "Collider");
        collider.Checked += (_, _) => _viewport.SetCollider(true);
        collider.Unchecked += (_, _) => _viewport.SetCollider(false);
        _commands.Add((collider, "Collider"));
        previewTools.Children.Add(collider);
        previewTools.Children.Add(Command("Spin", () => { _status.Text = T("TrialReady"); _viewport.Spin(); }));
        var dropAngle = AddField(previewTools, "DropAngle", 0, (0, 90, 1, 90));
        var dropHeight = AddField(previewTools, "DropHeight", ThrowingGameProjectileTrial.DefaultClearance,
            (ThrowingGameProjectileTrial.MinimumClearance, ThrowingGameProjectileTrial.MaximumClearance, .1,
                ThrowingGameProjectileTrial.MaximumClearance));
        dropHeight.TextChanged += (_, _) =>
        {
            if (!TryDropHeight(dropHeight.Text, out var clearance)) return;
            _viewport.SetReleaseClearance(clearance);
            _status.Text = T("TrialReady");
        };
        _drop = Command("Drop", () => StartTrial(false));
        _throw = Command("Throw", () => StartTrial(true));
        previewTools.Children.Add(_drop);
        previewTools.Children.Add(_throw);
        previewTools.Children.Add(Command("ResetView", () => { _viewport.ResetView(); _status.Text = T("TrialReady"); }));

        void StartTrial(bool horizontalThrow)
        {
            var angle = 0d;
            if (!horizontalThrow && (!TryNumber(dropAngle.Text, out angle) || angle is not (>= 0 and <= 90)))
            {
                _status.Text = T("DropAngleInvalid");
                return;
            }
            if (!TryDropHeight(dropHeight.Text, out var clearance))
            {
                _status.Text = T("DropHeightInvalid");
                return;
            }
            _viewport.SetReleaseClearance(clearance);
            ShowInFlight(0, horizontalThrow);
            _viewport.StartDrop(Settings, angle, horizontalThrow);
        }
        DockPanel.SetDock(previewTools, Dock.Top);
        preview.Children.Add(previewTools);
        _status.MinHeight = 42;
        DockPanel.SetDock(_status, Dock.Bottom);
        preview.Children.Add(_status);
        var border = new Border { Child = _viewport, BorderThickness = new(1), CornerRadius = new(7), ClipToBounds = true };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        preview.Children.Add(border);
        root.Children.Add(preview);
        Content = root;
        _viewport.SetCenter(settings.Center);
        _viewport.CenterEdited += SetCenterFields;
        _viewport.Impact += ShowImpact;
        _viewport.InFlight += ShowInFlight;
        _viewport.MotionObserved += ShowMotion;
        _initializing = false;
        Configure(localize);
        RenderTexture(textures);
        if (settings.Textures is not null && textures is null) SetTextureStatus("TextureFailed");
    }

    internal ThrowingGameProjectileSettings Settings { get; private set; }
    internal ThrowingGameProjectileTextures? AcceptedImport { get; private set; }
    internal bool IsInputValid { get; private set; } = true;
    internal event Action? Changed;
    internal event Action? ValidityChanged;

    internal void MarkSaved(ThrowingGameProjectileSettings saved, ThrowingGameProjectileTextures? files)
    {
        Settings = saved;
        if (AcceptedImport is { } imported)
        {
            _applied = files;
            MarkTextureHandled(imported);
        }
        AcceptedImport = null;
        RefreshTextureButtons();
    }

    internal bool PreviewRestored(ThrowingGameProjectileTextures files)
    {
        if (Equals(_preview, files)) return true;
        if (_generation is not null || _preview is not null || AcceptedImport is not null
            || Equals(_applied, files) || !RenderTexture(files)) return false;
        _preview = files;
        SetTextureStatus("TextureReady");
        return true;
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        AutomationProperties.SetName(this, T("Title"));
        AutomationProperties.SetName(_style, T("TextureStyle"));
        foreach (var (control, key) in _commands) control.Content = T(key);
        _throw.ToolTip = T("ThrowHint");
        foreach (var (text, key) in _labels) text.Text = T(key);
        foreach (var (key, field) in _fields) AutomationProperties.SetName(field, T(key));
        foreach (var (slider, key) in _sliders) AutomationProperties.SetName(slider, T(key));
        _error.Text = IsInputValid ? "" : T("Invalid");
        if (string.IsNullOrEmpty(_status.Text)) _status.Text = T("TrialReady");
        SetTextureStatus(_textureStatusKey);
    }

    private void ValidateSettings()
    {
        if (_initializing) return;
        var values = new Dictionary<string, double>();
        foreach (var (key, field) in _fields)
            if (TryNumber(field.Text, out var value)) values.Add(key, value);
        var next = values.Count == _fields.Count ? Settings with
        {
            Center = new(values["CenterX"], values["CenterY"], values["CenterZ"]),
            MassKg = values["Mass"], BladeDurability = Whole(values["BladeDurability"]),
            HandleDurability = Whole(values["HandleDurability"]), ContactDamage = Whole(values["ContactDamage"]),
            GuaranteedDeviation = values["Deviation"], ChanceAtThreshold = values["ThresholdChance"]
        } : null;
        IsInputValid = next is { IsValid: true } && ThrowingGameProjectileCenterConstraint.Contains(next.Center);
        _error.Text = IsInputValid ? "" : T("Invalid");
        _drop.IsEnabled = _throw.IsEnabled = IsInputValid;
        ValidityChanged?.Invoke();
        if (!IsInputValid || next is null) return;
        next = next with { Center = ThrowingGameProjectileCenterConstraint.Clamp(next.Center.ToPoint()) };
        if (next == Settings) return;
        var changedCenter = next.Center != Settings.Center;
        Settings = next;
        if (changedCenter)
        {
            _viewport.SetCenter(next.Center);
            _status.Text = T("TrialReady");
        }
        Changed?.Invoke();

        static int Whole(double value) => value is >= 0 and <= 100000 && value == Math.Truncate(value) ? (int)value : -1;
    }

    private void ResetCenter() => SetCenterFields(new());

    private void SetCenterFields(ThrowingGameProjectilePoint point)
    {
        _initializing = true;
        _fields["CenterX"].Text = Format(point.X);
        _fields["CenterY"].Text = Format(point.Y);
        _fields["CenterZ"].Text = Format(point.Z);
        _initializing = false;
        ValidateSettings();
    }

    private void ShowImpact(ThrowingGameProjectileImpact value)
    {
        var result = !value.Tip ? T("ImpactContact") : value.Stuck ? T("ImpactStuck") : T("ImpactBounce");
        _impactDetails = string.Format(CultureInfo.CurrentCulture, T("Impact"),
            T(value.Part == ThrowingGameProjectilePart.Blade ? "Blade" : "Handle"), value.Damage, value.Remaining, result);
        if (value.Tip)
            _impactDetails += " " + string.Format(CultureInfo.CurrentCulture, T("ImpactAngle"), value.Deviation, value.Chance * 100);
    }

    private void ShowInFlight(double airTurn, bool horizontalThrow)
    {
        var text = string.Format(CultureInfo.CurrentCulture, T(horizontalThrow ? "Throwing" : "Falling"), airTurn);
        if (_status.Text != text) _status.Text = text;
    }

    private void ShowMotion(double airTurn, double impactTurn, double rebound, bool resting)
    {
        var motion = string.Format(CultureInfo.CurrentCulture, T("ImpactMotion"), airTurn, impactTurn, rebound * 100);
        var text = _impactDetails + " " + motion;
        if (resting) text += " " + T("TrialRested");
        if (_status.Text != text) _status.Text = text;
    }

    private TextBox AddField(Panel target, string key, double value,
        (double Minimum, double Maximum, double Step, double InputLimit)? range = null)
    {
        var field = new TextBox { Width = 80, Text = Format(value), Margin = new(0, 1, 0, 1), MaxLength = 16 };
        AutomationProperties.SetAutomationId(field, Prefix + key);
        AutomationProperties.SetName(field, T(key));
        if (key is not ("DropAngle" or "DropHeight"))
        {
            _fields.Add(key, field);
            field.TextChanged += (_, _) => ValidateSettings();
        }
        var row = new DockPanel { Margin = new(0, 2, 8, 2), LastChildFill = true };
        DockPanel.SetDock(field, Dock.Right);
        row.Children.Add(field);
        var label = Label(key);
        if (range is { } limits)
        {
            label.Width = key is "DropAngle" or "DropHeight" ? 112 : 129;
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            row.Children.Add(NewSlider(field, key, value, limits));
        }
        else row.Children.Add(label);
        target.Children.Add(row);
        return field;
    }

    private Slider NewSlider(TextBox field, string key, double value,
        (double Minimum, double Maximum, double Step, double InputLimit) limits)
    {
        var slider = new Slider
        {
            Minimum = limits.Minimum, Maximum = Math.Max(value, limits.Maximum), Value = value,
            SmallChange = limits.Step, LargeChange = limits.Step * 10, VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 48, Margin = new(0, 0, 9, 0)
        };
        if (key == "DropAngle") slider.Width = 95;
        AutomationProperties.SetAutomationId(slider, Prefix + key + ".Slider");
        _sliders.Add((slider, key));
        var synchronizing = false;
        slider.ValueChanged += (_, args) =>
        {
            if (synchronizing) return;
            var rounded = Math.Round(args.NewValue / limits.Step) * limits.Step;
            field.Text = Format(Math.Clamp(rounded, limits.Minimum, slider.Maximum));
        };
        field.TextChanged += (_, _) =>
        {
            if (!TryNumber(field.Text, out var current) || !double.IsFinite(current)
                || current < limits.Minimum || current > limits.InputLimit) return;
            synchronizing = true;
            try
            {
                if (current > slider.Maximum) slider.Maximum = current;
                slider.Value = current;
            }
            finally { synchronizing = false; }
        };
        return slider;
    }

    private Button Command(string key, Action action)
    {
        var button = new Button { Padding = new(8, 4, 8, 4), Margin = new(0, 2, 6, 2) };
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.Click += (_, _) => action();
        _commands.Add((button, key));
        return button;
    }

    private TextBlock Label(string key)
    {
        var label = Note(key + ".Label");
        _labels.Add((label, key));
        return label;
    }

    private TextBlock Heading(string key)
    {
        var title = Label(key);
        title.FontWeight = FontWeights.SemiBold;
        title.Margin = new(0, 6, 0, 4);
        title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return title;
    }

    private static TextBlock Note(string key)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 6, 4), VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(text, Prefix + key);
        return text;
    }

    private static bool TryNumber(string input, out double value) =>
        double.TryParse(input, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool TryDropHeight(string input, out double value) => TryNumber(input, out value)
        && value is >= ThrowingGameProjectileTrial.MinimumClearance and <= ThrowingGameProjectileTrial.MaximumClearance;

    private static string Format(double value) => value.ToString("0.######", CultureInfo.CurrentCulture);
    private string T(string key) => _localize(Prefix + key);
}
