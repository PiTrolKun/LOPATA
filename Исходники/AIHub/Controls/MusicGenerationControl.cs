using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Models;
using Button = System.Windows.Controls.Button;
using UserControl = System.Windows.Controls.UserControl;
using TextBox = System.Windows.Controls.TextBox;
using Brushes = System.Windows.Media.Brushes;
using Orientation = System.Windows.Controls.Orientation;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Size = System.Windows.Size;

namespace AIHub.Controls;

public sealed record MusicGenerationOptions(string Title, int Variants, int? DurationSeconds)
{
    public string Artist { get; init; } = "";
    public string Comment { get; init; } = "";
    public MusicOutputSettings Output { get; init; } = new();
    public bool SeparateTracks { get; init; }
    public MusicAudioTask AudioTask { get; init; } = new();
    public MusicMelody Melody { get; init; } = new();
    internal bool UsesSourceDuration => Melody.Enabled || AudioTask.Enabled && AudioTask.UsesSourceDuration;
}

public sealed class MusicGenerationControl : UserControl
{
    private readonly MusicIdentityInput _titleInput = new("Music.Generation.Title"), _artistInput = new("Music.Generation.Artist"),
        _commentInput = new("Music.Generation.Comment", true);
    private TextBox _title => _titleInput.Input;
    private readonly MusicOutputControl _output = new();
    private readonly DispatcherTimer _saveOutput = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Exception? _outputError;
    private readonly MusicOutputPreferences _outputPreferences;
    private readonly ComboBox _count = new() { Width = 65, MinHeight = 30 }, _duration = new() { Width = 190, MinHeight = 30 };
    private const int CustomDurationOption = -1;
    private int? _durationSeconds;
    private bool _refreshingDuration;
    private (int Manual, int Automatic) _displayedDurationLimits;
    private readonly TextBlock _durationLimit = MusicAudioUi.Text(11);
    private readonly DockPanel _layout = new() { Margin = new(12) };
    private readonly Border _toolbar;
    private readonly Button _start, _cancel, _poetry, _expert, _recipes, _video;
    private readonly MusicFlashPreviewButton _flashPreview = new() { Margin = new(0, 0, 18, 0) };
    private readonly MusicPoetryButtonIndicator _poetryIndicator;
    private MusicExpertSettings _expertSettings = new();
    private Exception? _expertLoadError;
    private ModelExpertWindow? _expertWindow;
    public MusicTuningControl Tuning { get; } = new();
    private readonly Grid _tuningArea = new();
    private MusicHybridPanel? _hybrid;
    private bool _studioAvailable;
    private bool IsHybrid => MusicHybridCatalog.IsHybrid(Variation);
    private static bool UsesCircle(string variation) =>
        !MusicHybridCatalog.IsHybrid(variation) && !MusicHeartMuLaCatalog.NoCircle(variation);
    private readonly DispatcherTimer _saveTuning = new() { Interval = TimeSpan.FromMilliseconds(300) };
    public MusicExpertSettings ExpertSettings => _expertSettings.Snapshot();
    public string Variation => _expertSettings.Variation;
    public void ConfigureVariation(string variation, MusicExpertSettings? settings = null)
    {
        if (variation == Variation && settings is null) return;
        var next = settings ?? ModelExpertPresets.For(variation).Current(); next.Validate();
        if (next.Variation != variation) throw new System.IO.InvalidDataException("Settings variation mismatch.");
        FlushTuning(); if (UsesCircle(variation)) Tuning.ConfigureVariation(variation);
        SetExpertSettings(next, false);
    }
    private readonly TextBlock _heading = MusicAudioUi.Text(15), _titleLabel = MusicAudioUi.Text(12),
        _countLabel = MusicAudioUi.Text(12), _durationLabel = MusicAudioUi.Text(12), _readiness = MusicAudioUi.Text(11);
    private readonly Grid _settings = new();
    private readonly TextBlock _hardware = MusicAudioUi.Text(11);
    private Func<string, string> _l = key => key;
    private bool _busy, _paused, _retryFailed, _runtimeReady, _canStart;
    public Func<Task>? StartPause { get; set; }
    public Func<Task>? Cancel { get; set; }
    public event Action? OptionsChanged;
    public Action? OpenPoetry { get; set; }
    public Action? OpenVideo { get; set; }
    internal Action? OpenResing { get; set; }
    internal Button ResingButton { get; }
    public Button LoraButton { get; }
    public Button AudioTaskButton { get; }
    public Button MelodyButton { get; }
    public Button ScorePlansButton { get; }
    internal Button CharacterButton { get; }
    private MusicScoreWorkspace _scores=new();
    private AIHub.Services.MusicAceIdeas.MusicAceIdeaWorkspace _aceIdeas=new();
    public AIHub.Services.MusicAceIdeas.MusicAceIdeaWorkspace AceIdeas {get=>_aceIdeas.Snapshot();set{value.Validate();_aceIdeas=value.Snapshot();OptionsChanged?.Invoke();}}
    public MusicScoreWorkspace Scores {get=>_scores.Snapshot();set{value.Validate();_scores=value.Snapshot();RefreshScores();OptionsChanged?.Invoke();}}
    private void RefreshScores() {
        var ftw = MusicFtwCatalog.IsFtw(Variation);
        var supported=ftw||AIHub.Services.MusicScore.MusicScorePipeline.Supported(Variation)||MusicAceCatalog.IsAce(Variation);
        ScorePlansButton.IsEnabled=supported&&!_busy&&!_paused&&!_commandsDisabled;
        var hint=ftw?_l("Music.Ftw.Intro.Title"):supported?_l("Music.Score.Plans"):_l("Music.Score.Unsupported");
        MusicAudioUi.Label(ScorePlansButton,hint);AutomationProperties.SetHelpText(ScorePlansButton,hint);
        ToolTipService.SetShowOnDisabled(ScorePlansButton,true);
    }
    private MusicMelody _melody = new();
    private bool _commandsDisabled;
    public MusicMelody Melody { get => _melody.Snapshot(); set { value.Validate(); _melody = value.Snapshot(); RefreshMelody(); OptionsChanged?.Invoke(); } }
    private void RefreshMelody() {
        MusicAudioUi.Label(MelodyButton, _l("Music.Midi.Title") + " · " + _l(_melody.Enabled ? "Music.Midi.On" : "Music.Midi.Off") + " · " + _melody.Notes.Length);
        MelodyButton.Opacity = _melody.Enabled ? 1 : .7;
    }
    private readonly TextBlock _audioTaskCount = new() { FontSize = 9, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    private MusicAudioTask _audioTask = new();
    public MusicAudioTask AudioTask { get => IsHybrid ? _audioTask.Snapshot() with { Enabled = false } : _audioTask.Snapshot(); set { _audioTask = value.Snapshot(); RefreshAudioTask(); UpdateDurationLimit(); OptionsChanged?.Invoke(); } }
    public bool SeparateTracks { get => _output.SeparateTracks; set { _output.SeparateTracks = value; OptionsChanged?.Invoke(); } }
    public bool CanSeparate { set => _output.CanSeparate = value; }
    public Func<Task<bool>>? PrepareSeparation { get => _output.PrepareSeparation; set => _output.PrepareSeparation = value; }
    public MusicGenerationOptions Options => new(_title.Text.Trim(), (int)(_count.SelectedItem ?? 1), _durationSeconds)
        { Artist = _artistInput.Input.Text.Trim(), Comment = _commentInput.Input.Text, Output = _output.Settings, SeparateTracks = SeparateTracks,
            Melody = MusicFlashCatalog.IsFlash(Variation) || IsHybrid ? Melody with { Enabled = false } : Melody,
            AudioTask = _audioTask.SupportedBy(Variation) ? AudioTask : AudioTask with { Enabled = false } };

    public MusicGenerationControl(MusicOutputPreferences? outputPreferences = null)
    {
        _outputPreferences = outputPreferences ?? MusicOutputPreferences.Default;
        AutomationProperties.SetAutomationId(this, "Music.Generation");
        var root = _layout;
        var top = new Grid(); top.ColumnDefinitions.Add(new()); top.ColumnDefinitions.Add(new() { Width = new(70) });
        for (var i = 0; i < 3; i++) top.RowDefinitions.Add(new() { Height = GridLength.Auto });
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        _settings.Margin = new(0, 0, 12, 0);
        _settings.ColumnDefinitions.Add(new()); _settings.ColumnDefinitions.Add(new());
        for (var i = 0; i < 3; i++) _settings.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new Grid(); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); header.ColumnDefinitions.Add(new());
        _heading.FontWeight = FontWeights.SemiBold; _heading.Margin = new(0, 0, 10, 0); header.Children.Add(_heading);
        Grid.SetColumn(_commentInput, 1); header.Children.Add(_commentInput); Add(header, 0, 0, 2);
        Add(_titleLabel, 0, 1, 2);
        var identity = new Grid(); identity.ColumnDefinitions.Add(new()); identity.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); identity.ColumnDefinitions.Add(new());
        identity.Children.Add(_artistInput); var separator = MusicAudioUi.Text(); separator.Text = "—"; separator.Margin = new(6, 0, 6, 0);
        Grid.SetColumn(separator, 1); identity.Children.Add(separator); Grid.SetColumn(_titleInput, 2); identity.Children.Add(_titleInput); Add(identity, 0, 2, 2);
        var choices = new WrapPanel();
        _countLabel.Width = _count.Width;
        _durationLabel.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding(nameof(Width)) { Source = _duration });
        var counts = new StackPanel { Margin = new(0, 4, 12, 0) }; counts.Children.Add(_countLabel); counts.Children.Add(_count);
        var durations = new StackPanel { Margin = new(0, 4, 0, 0) };
        durations.Children.Add(_durationLabel);
        durations.Children.Add(_duration);
        _durationLimit.SetBinding(FrameworkElement.WidthProperty, new System.Windows.Data.Binding(nameof(Width)) { Source = _duration });
        _durationLimit.Margin = new(0, 3, 0, 0);
        durations.Children.Add(_durationLimit);
        _output.Margin = new(0, 4, 0, 0); durations.Margin = new(0, 4, 12, 0);
        choices.Children.Add(counts); choices.Children.Add(durations); choices.Children.Add(_output);
        Grid.SetRow(choices, 1); Grid.SetColumnSpan(choices, 2); top.Children.Add(choices);
        top.SizeChanged += (_, _) => SizeChoices(top.ActualWidth);
        var notices = new StackPanel();
        _hardware.TextWrapping = TextWrapping.Wrap; notices.Children.Add(_hardware);
        AutomationProperties.SetAutomationId(_hardware, "Music.Generation.Hardware");
        _readiness.TextWrapping = TextWrapping.Wrap; _readiness.Margin = new(0, 8, 0, 0);
        notices.Children.Add(_readiness);
        Grid.SetRow(notices, 2); Grid.SetColumnSpan(notices, 2); top.Children.Add(notices);
        top.Children.Add(_settings);
        foreach (var value in Enumerable.Range(1, 8)) _count.Items.Add(value); _count.SelectedIndex = 0;
        _start = new Button { Width = 56, Height = 56, MinWidth = 0, MinHeight = 0, Padding = new(0),
            Background = Brushes.Red, Foreground = Brushes.White, BorderThickness = new(0), HorizontalAlignment = HorizontalAlignment.Center };
        _start.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
              <Grid><Ellipse Fill="{TemplateBinding Background}"/><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Grid>
              <ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
                <Trigger Property="IsMouseOver" Value="True"><Setter Property="Opacity" Value="0.85"/></Trigger></ControlTemplate.Triggers>
            </ControlTemplate>
            """);
        _cancel = MusicAudioUi.IconButton("CancelGeneration", "M1,1 L15,15 M15,1 L1,15", () => { });
        if (_cancel.Content is Viewbox cross) cross.Width = cross.Height = 14;
        _cancel.HorizontalContentAlignment = HorizontalAlignment.Center;
        _cancel.Width = _cancel.Height = 26; _cancel.Padding = new(3); _cancel.Margin = new(0);
        var secondary = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new(0, 8, 0, 0) };
        secondary.Children.Add(_flashPreview);
        secondary.Children.Add(_cancel);
        _flashPreview.ToggledByUser += enabled => {
            if (!MusicFlashPreviewButton.SupportsPreview(_expertSettings)) return;
            var settings = ExpertSettings;
            settings.Values["preview"] = enabled ? 1 : 0;
            SetExpertSettings(settings);
        };
        var actions = new StackPanel { Orientation = Orientation.Vertical };
        actions.Children.Add(_start); actions.Children.Add(secondary);
        Grid.SetColumn(actions, 1); top.Children.Add(actions);
        var lower = new Grid(); lower.ColumnDefinitions.Add(new()); lower.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        lower.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        lower.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _poetry = MusicAudioUi.IconButton("PoetryChat", "M2,3 H22 V16 H10 L5,21 V16 H2 Z M9,12 L16,5 L19,8 L12,15 H9 Z", () => OpenPoetry?.Invoke());
        _poetryIndicator = new(_poetry);
        _poetry.Width = _poetry.Height = 42;
        _poetry.HorizontalAlignment = HorizontalAlignment.Left;
        var leftTools = new StackPanel { Orientation = Orientation.Horizontal }; leftTools.Children.Add(_poetry); lower.Children.Add(leftTools);
        LoraButton = MusicAudioUi.IconButton("LoRA", "M7,5 H17 V19 H7 Z M4,8 H7 M4,12 H7 M4,16 H7 M17,8 H21 L23,5 M17,12 H23 M17,16 H21 L23,19 M10,2 V5 M14,2 V5 M10,19 V22 M14,19 V22 M10,9 H14 V15 H10 Z", () => { });
        LoraButton.Width = LoraButton.Height = 42; leftTools.Children.Add(LoraButton);
        AutomationProperties.SetAutomationId(LoraButton, "Music.Lora.Open");
        AudioTaskButton = MusicAudioUi.IconButton("Transform", "M3,12 A9,9 0 1 1 12,21 M3,12 V4 M3,12 H11 M10,8 L18,12 L10,17 Z", () => { });
        AudioTaskButton.Width = AudioTaskButton.Height = 42;
        var audioTaskIcon = (UIElement)AudioTaskButton.Content; AudioTaskButton.Content = null; var audioTaskGrid = new Grid(); audioTaskGrid.Children.Add(audioTaskIcon);
        _audioTaskCount.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush"); audioTaskGrid.Children.Add(_audioTaskCount); AudioTaskButton.Content = audioTaskGrid;
        leftTools.Children.Add(AudioTaskButton);
        AutomationProperties.SetAutomationId(AudioTaskButton, "Music.Transform.Open");
        MelodyButton = MusicAudioUi.IconButton("Midi", "M3,4 H21 V20 H3 Z M7,4 V14 H10 V4 M14,4 V14 H17 V4 M9,14 V20 M15,14 V20", () => { });
        MelodyButton.Width = MelodyButton.Height = 42; leftTools.Children.Add(MelodyButton);
        AutomationProperties.SetAutomationId(MelodyButton, "Music.Midi.Open");
        ScorePlansButton=MusicAudioUi.IconButton("ScorePlans","M3,3 H16 V20 H3 Z M7,7 H13 M7,11 H13 M19,6 H22 V23 H8",()=>{});
        ScorePlansButton.Width=ScorePlansButton.Height=36;leftTools.Children.Add(ScorePlansButton);
        AutomationProperties.SetAutomationId(ScorePlansButton,"Music.Score.Open.Plans");
        CharacterButton = MusicAudioUi.IconButton("Characters", "M3,3 H21 V21 H3 Z M12,6 A3,3 0 1 1 12,12 A3,3 0 1 1 12,6 M6,18 Q12,12 18,18", () => { });
        CharacterButton.Width = CharacterButton.Height = 36; leftTools.Children.Add(CharacterButton);
        AutomationProperties.SetAutomationId(CharacterButton, "Music.Characters.Pick");
        ResingButton = MusicAudioUi.IconButton("Resing", "M9,4 Q9,1 12,1 Q15,1 15,4 V10 Q15,13 12,13 Q9,13 9,10 Z M6,9 V10 A6,6 0 0 0 18,10 M12,16 V22 M8,22 H16 M17,17 H22 L20,15 M22,17 L20,19", () => OpenResing?.Invoke());
        ResingButton.Width = ResingButton.Height = 36;
        AutomationProperties.SetAutomationId(ResingButton, "Music.Resing.Open");
        leftTools.Children.Add(ResingButton);
        _expert = MusicAudioUi.IconButton("Expert", "M12,2 L14,5 L17,5 L19,7 L19,10 L22,12 L19,14 L19,17 L17,19 L14,19 L12,22 L10,19 L7,19 L5,17 L5,14 L2,12 L5,10 L5,7 L7,5 L10,5 Z M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12", OpenExpert);
        _recipes = MusicAudioUi.IconButton("Recipes", "M3,3 H11 L12,5 L13,3 H21 V20 H13 L12,22 L11,20 H3 Z M12,5 V22 M6,7 H9 M6,11 H9 M15,7 H18 M15,11 H18", Tuning.OpenRecipes);
        _video = MusicAudioUi.IconButton("Video", "M3,4 H21 V20 H3 Z M9,8 L16,12 L9,16 Z M3,8 H6 M3,16 H6 M18,8 H21 M18,16 H21", () => OpenVideo?.Invoke());
        _video.Width = _video.Height = 42; Grid.SetColumn(_video, 1); lower.Children.Add(_video);
        _recipes.Width = _recipes.Height = 42; Grid.SetColumn(_recipes, 2); lower.Children.Add(_recipes);
        _expert.Width = _expert.Height = 42; Grid.SetColumn(_expert, 3); lower.Children.Add(_expert);
        var toolScroll=new ScrollViewer{Content=lower,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var toolbar = _toolbar = new Border { Child = toolScroll, CornerRadius = new(10), BorderThickness = new(1),
            Padding = new(3), Margin = new(0, 12, 0, 0) };
        toolbar.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        toolbar.SizeChanged+=(_,_)=>lower.MinWidth=Math.Max(0,toolbar.ActualWidth-8);
        DockPanel.SetDock(toolbar, Dock.Bottom);
        root.Children.Insert(0, toolbar);
        _tuningArea.Children.Add(Tuning);
        root.Children.Add(_tuningArea);
        try { _expertSettings = ModelExpertPresets.Default.Current(); }
        catch (Exception e) when (e is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { _expertLoadError = e; }
        Tuning.Refresh(_expertSettings);
        ApplyPanelSpacing();
        try { _output.Set(_outputPreferences.Load()); }
        catch (Exception error) when (error is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { _outputError = error; }
        _output.Changed += () => { _saveOutput.Stop(); _saveOutput.Start(); OptionsChanged?.Invoke(); };
        _output.SeparationChanged += () => OptionsChanged?.Invoke();
        _saveOutput.Tick += (_, _) => { _saveOutput.Stop(); PersistOutput(); };
        Unloaded += (_, _) => { if (_saveOutput.IsEnabled) { _saveOutput.Stop(); PersistOutput(); } };
        Tuning.SettingsChanged += settings => SetExpertSettings(settings);
        Tuning.EditingStarted += FlushTuning;
        _saveTuning.Tick += (_, _) => { _saveTuning.Stop(); PersistTuning(); };
        Unloaded += (_, _) => { if (_saveTuning.IsEnabled) { _saveTuning.Stop(); PersistTuning(); } };
        AutomationProperties.SetAutomationId(_start, "Music.Generation.StartPause");
        AutomationProperties.SetAutomationId(_title, "Music.Generation.Title");
        AutomationProperties.SetAutomationId(_count, "Music.Generation.Variants");
        AutomationProperties.SetAutomationId(_duration, "Music.Generation.Duration");
        AutomationProperties.SetAutomationId(_durationLimit, "Music.Generation.DurationLimit");
        ToolTipService.SetShowOnDisabled(_duration, true);
        ToolTipService.SetShowOnDisabled(_start, true);
        _start.Click += async (_, _) => { if (StartPause is not null) await StartPause(); };
        _cancel.Click += async (_, _) => { if (Cancel is not null) await Cancel(); };
        _title.TextChanged += (_, _) => OptionsChanged?.Invoke(); _count.SelectionChanged += (_, _) => OptionsChanged?.Invoke();
        _artistInput.Input.TextChanged += (_, _) => OptionsChanged?.Invoke(); _commentInput.Input.TextChanged += (_, _) => OptionsChanged?.Invoke();
        _duration.SelectionChanged += (_, _) => DurationChanged();
        Content = root; UpdateState(false, false, false, false);
    }
    public void SetHardware(string text) => _hardware.Text = text;
    public void SetPoetryState(bool open, bool working) => _poetryIndicator.SetState(open, working);
    public void SetOptions(MusicGenerationOptions options)
    {
        _title.Text = options.Title; _artistInput.Input.Text = options.Artist; _commentInput.Input.Text = options.Comment;
        _count.SelectedItem = options.Variants;
        _durationSeconds = options.DurationSeconds == 0 ? null : options.DurationSeconds;
        RefreshDuration();
        _output.Set(options.Output); _output.SeparateTracks = options.SeparateTracks; AudioTask = options.AudioTask; Melody = options.Melody; OptionsChanged?.Invoke();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsFinite(availableSize.Width)) SizeChoices(availableSize.Width - 24);
        return base.MeasureOverride(availableSize);
    }
    private void SizeChoices(double available)
    {
        // Reserve the complete output group, including its permanent two-layer heading.
        _duration.Width = available >= 395 ? Math.Clamp(available - 322, 70, 165) : Math.Clamp(available - 89, 70, 165);
        _output.Width = Math.Clamp(available, 149, 238);
    }

    public void Localize(Func<string, string> localize)
    {
        MusicAudioUi.Label(_video, localize("LyricVideo.Title"));
        MusicAudioUi.Label(CharacterButton, localize("Characters.Pick"));
        _l = localize;
        _heading.Text = L("Heading"); _titleLabel.Text = L("Title"); _countLabel.Text = L("Variants");
        _title.ToolTip = L("TitleHint");
        _titleInput.Localize(_l("Music.Output.Title")); _artistInput.Localize(_l("Music.Output.Artist"));
        _commentInput.Localize(_l("Music.Output.Comment")); _output.Localize(localize);
        MusicAudioUi.Label(_poetry, L("Poetry")); MusicAudioUi.Label(_cancel, L("Cancel"));
        _flashPreview.Localize(localize);
        _hybrid?.Localize(localize);
        MusicAudioUi.Label(_expert, _l("Music.Expert.Title"));
        MusicAudioUi.Label(_recipes, _l("Music.Tuning.Recipes"));
        Tuning.Localize(localize); RefreshDuration();
        RefreshAudioTask();
        RefreshMelody();
        RefreshScores();
        UpdateCaption();
    }
    public void UpdateState(bool canStart, bool busy, bool paused, bool runtimeReady, bool commandsDisabled = false, bool retryFailed = false)
    {
        _poetry.IsEnabled = OpenPoetry is not null;
        _canStart = canStart;
        _retryFailed = paused && retryFailed;
        _busy = busy; _paused = paused; _commandsDisabled=commandsDisabled; _runtimeReady = runtimeReady; _settings.IsEnabled = !busy && !paused && !commandsDisabled;
        if (_displayedDurationLimits != DurationLimits()) RefreshDuration();
        _expert.IsEnabled = !busy && !paused && !commandsDisabled;
        _recipes.IsEnabled = !busy && !paused && !commandsDisabled;
        CharacterButton.IsEnabled = !busy && !paused && !commandsDisabled;
        Tuning.IsEnabled = !busy && !paused && !commandsDisabled;
        if (_hybrid is not null) _hybrid.IsEnabled = Tuning.IsEnabled;
        RefreshAudioTask();
        AudioTaskButton.IsEnabled = !busy && !paused && !commandsDisabled;
        MelodyButton.IsEnabled = !busy && !paused && !commandsDisabled;
        RefreshScores();
        _cancel.IsEnabled = !commandsDisabled && (busy || paused);
        UpdateCaption();
    }

    private (int Manual, int Automatic) DurationLimits()
    {
        var studioRevision = Variation == MusicStudioRuntime.Variation ? MusicStudioRuntime.SelectedProfile.Revision : null;
        return (MusicDurationPolicy.MaximumManualSeconds(Variation, studioRevision),
            MusicDurationPolicy.AutomaticSeconds(Variation, studioRevision));
    }

    private void RefreshDuration()
    {
        _displayedDurationLimits = DurationLimits();
        var maximum = _displayedDurationLimits.Manual;
        var current = _durationSeconds ?? 0;
        _refreshingDuration = true;
        try
        {
            _duration.Items.Clear();
            _duration.Items.Add(DurationItem(L("Automatic"), 0));
            var choices = Enumerable.Range(1, maximum / 60).Select(minutes => minutes * 60)
                .Prepend(30).Append(maximum).Where(seconds => seconds >= 1 && seconds <= maximum);
            if (current != 0) choices = choices.Append(current);
            foreach (var seconds in choices.Distinct().Order())
            {
                var label = seconds switch
                {
                    30 => L("ThirtySeconds"),
                    _ when seconds % 60 == 0 => string.Format(L("Minutes"), seconds / 60),
                    _ => DurationText(seconds)
                };
                _duration.Items.Add(DurationItem(label, seconds));
            }
            _duration.Items.Add(DurationItem(L("DurationCustom"), CustomDurationOption));
            _duration.SelectedItem = _duration.Items.Cast<ComboBoxItem>().First(item => (int)item.Tag == current);
        }
        finally { _refreshingDuration = false; }
        UpdateDurationLimit();
        UpdateCaption();
    }

    private static string DurationText(int seconds) => MusicAudioUi.Time(TimeSpan.FromSeconds(seconds));

    private void UpdateDurationLimit()
    {
        _durationLabel.Text = L(MusicAceCatalog.IsAce(Variation) ? "Duration" : "DurationCeiling");
        var seconds = _durationSeconds is null ? _displayedDurationLimits.Automatic : _displayedDurationLimits.Manual;
        var flash = MusicFlashCatalog.IsFlash(Variation) && _audioTask.Enabled;
        var sourceDuration = flash && _audioTask.Mode == MusicAudioTaskMode.Cover;
        if (flash && _audioTask is { Mode: MusicAudioTaskMode.StyleAndVoice, Source: { End: { } end } sample } &&
            double.IsFinite(end - sample.Start) && end - sample.Start is >= 5 and <= 30)
            seconds -= (int)Math.Ceiling(end - sample.Start);
        _duration.IsEnabled = !sourceDuration;
        _durationLimit.Text = sourceDuration ? _l("Music.Transform.FlashSourceDuration") : string.Format(L("DurationUpTo"), DurationText(seconds));
        var help = sourceDuration ? _l("Music.Transform.FlashHint") : L(_durationSeconds is null ? "DurationHint" : "DurationManualHint");
        _duration.ToolTip = help + " " + _durationLimit.Text;
        AutomationProperties.SetName(_duration, _durationLabel.Text);
        AutomationProperties.SetHelpText(_duration, (string)_duration.ToolTip);
    }

    private bool IsDurationValid => !IsHybrid && (!MusicFlashCatalog.IsFlash(Variation) && _melody.Enabled || _audioTask.Enabled && _audioTask.UsesSourceDuration && _audioTask.SupportedBy(Variation))
        || _durationSeconds is null || _durationSeconds >= 1 && _durationSeconds <= _displayedDurationLimits.Manual;

    private void DurationChanged()
    {
        if (_refreshingDuration || _duration.SelectedItem is not ComboBoxItem { Tag: int seconds }) return;
        if (seconds == CustomDurationOption)
        {
            _duration.IsDropDownOpen = false;
            ChooseCustomDuration();
            RefreshDuration();
        }
        else
        {
            _durationSeconds = seconds == 0 ? null : seconds;
            UpdateDurationLimit();
            UpdateCaption();
        }
        OptionsChanged?.Invoke();
    }

    private void ChooseCustomDuration()
    {
        var maximum = _displayedDurationLimits.Manual;
        var window = new Window { ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, SizeToContent = SizeToContent.Height };
        PromptDialogUi.Configure(window, Window.GetWindow(this), L("DurationCustom"));
        window.MinWidth = 320;
        window.Width = 390;
        window.MinHeight = 0;
        window.Height = double.NaN;
        var hint = string.Format(L("DurationCustomHint"), maximum);
        var label = MusicAudioUi.Text();
        label.Text = hint;
        label.TextWrapping = TextWrapping.Wrap;
        var input = new TextBox { Text = (_durationSeconds ?? Math.Min(60, maximum)).ToString(CultureInfo.CurrentCulture),
            Margin = new(0, 8, 0, 8), MaxLength = 9, MinHeight = 32 };
        AutomationProperties.SetAutomationId(input, "Music.Generation.DurationSecondsInput");
        AutomationProperties.SetName(input, hint);
        var apply = PromptDialogUi.Button(_l("Music.Wishes.Apply"), () => window.DialogResult = true, true);
        var cancel = PromptDialogUi.Button(_l("Common.Cancel"), () => window.DialogResult = false);
        apply.IsDefault = true;
        cancel.IsCancel = true;
        var value = 0;
        void Validate() => apply.IsEnabled = int.TryParse(input.Text, NumberStyles.None, CultureInfo.CurrentCulture, out value)
            && value >= 1 && value <= maximum;
        input.TextChanged += (_, _) => Validate();
        Validate();
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(apply);
        footer.Children.Add(cancel);
        var root = new StackPanel { Margin = new(16) };
        root.Children.Add(label);
        root.Children.Add(input);
        root.Children.Add(footer);
        window.Content = root;
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        if (window.ShowDialog() == true) _durationSeconds = value;
    }

    private static ComboBoxItem DurationItem(string label, int seconds) => new() {
        Content = new TextBlock { Text = label, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis },
        Tag = seconds, ToolTip = label
    };
    private void RefreshAudioTask()
    {
        var active = _audioTask.Enabled && _audioTask.SupportedBy(Variation);
        AudioTaskButton.Opacity = active ? 1 : .55;
        if (MusicFlashCatalog.IsFlash(Variation))
        {
            _audioTaskCount.Text = "";
            MusicAudioUi.Label(AudioTaskButton, _l("Music.Transform.FlashTitle") + " · " +
                _l(active ? "Music.Transform.Mode." + _audioTask.Mode : "Music.Transform.Inactive") + " · " + _l("Music.Transform.ButtonHint"));
            return;
        }
        var count = MusicAudioInputPolicy.ActiveReferences(_audioTask, Variation).Count(); _audioTaskCount.Text = count > 0 ? count.ToString() : "";
        MusicAudioUi.Label(AudioTaskButton, Variation != MusicAceCatalog.Variation && Variation != MusicStudioRuntime.Variation ? _l("Music.Transform.GenericHint") : _l("Music.Transform.Title") + " · " + _l(_audioTask.Enabled ? "Music.Transform.Active" : "Music.Transform.Inactive")
            + " · " + count + " · " + _l("Music.Transform.ButtonHint"));
    }
    private void UpdateCaption()
    {
        _readiness.Text = _retryFailed ? L("WaitingAfterError") : !IsDurationValid ? string.Format(L("DurationInvalid"), DurationText(_durationSeconds!.Value),
            DurationText(_displayedDurationLimits.Manual)) : _outputError is not null ? _l("Music.Output.Invalid")
            : _expertLoadError is not null ? _l("Music.Expert.Invalid") : _runtimeReady ? "" : L("RuntimeMissing");
        _start.IsEnabled = !_commandsDisabled && (_paused || _busy || _canStart && _runtimeReady
            && _expertLoadError is null && _outputError is null && IsDurationValid);
        var key = _retryFailed ? "RetryFailed" : _paused ? "Resume" : _busy ? "Pause" : "Start";
        _start.Content = _busy && !_paused ? Icon("M7,4 V20 M17,4 V20") : Icon("M7,4 L20,12 L7,20 Z");
        MusicAudioUi.Label(_start, L(key));
    }
    private void OpenExpert()
    {
        if (_expertWindow is not null) { _expertWindow.Activate(); return; }
        FlushTuning(); var before = _expertSettings.Snapshot(); var beforeError = _expertLoadError; var accepted = false;
        try {
            if (_expertLoadError is not null) System.Windows.MessageBox.Show(Window.GetWindow(this),
                _l("Music.Expert.Invalid") + "\n" + _expertLoadError.Message, _l("Music.Expert.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            var window = new ModelExpertWindow(before, _l) { Owner = Window.GetWindow(this) };
            window.PreviewChanged += settings => SetExpertSettings(settings, false);
            _expertWindow = window;
            if (window.ShowDialog() == true) { SetExpertSettings(window.Result); accepted = true; }
        }
        catch (Exception error) when (error is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException) {
            System.Windows.MessageBox.Show(Window.GetWindow(this), _l("Music.Expert.Invalid") + "\n" + error.Message,
                _l("Music.Expert.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally {
            _expertWindow = null;
            if (!accepted) {
                _expertSettings = before; _expertLoadError = beforeError;
                _flashPreview.Refresh(before);
                if (UsesCircle(before.Variation)) Tuning.Refresh(before);
                OptionsChanged?.Invoke(); UpdateCaption();
            }
        }
    }
    private void FlushTuning() { if (_saveTuning.IsEnabled) { _saveTuning.Stop(); PersistTuning(); } }
    public void SetExpertSettings(MusicExpertSettings settings, bool persist = true)
    {
        if (settings.Variation != Variation) { settings.Validate(); FlushTuning(); if (UsesCircle(settings.Variation)) Tuning.ConfigureVariation(settings.Variation); }
        settings.Validate(); _expertSettings = settings.Snapshot(); _expertLoadError = null;
        ApplyPanelSpacing();
        var flash = MusicFlashCatalog.IsFlash(settings.Variation);
        _flashPreview.Refresh(_expertSettings);
        Tuning.Visibility = UsesCircle(settings.Variation) ? Visibility.Visible : Visibility.Collapsed;
        _recipes.Visibility = flash ? Visibility.Collapsed : Tuning.Visibility;
        LoraButton.Visibility = MelodyButton.Visibility = flash || IsHybrid ? Visibility.Collapsed : Visibility.Visible;
        _expert.Visibility = AudioTaskButton.Visibility = ScorePlansButton.Visibility = ResingButton.Visibility =
            IsHybrid ? Visibility.Collapsed : Visibility.Visible;
        RefreshHybrid();
        RefreshDuration();
        if (UsesCircle(settings.Variation)) Tuning.Refresh(_expertSettings);
        OptionsChanged?.Invoke();
        RefreshScores();
        if (persist) { _saveTuning.Stop(); _saveTuning.Start(); }
    }

    private void RefreshHybrid()
    {
        if (!IsHybrid)
        {
            if (_hybrid is not null)
            {
                _hybrid.SetStep(0, "reset");
                _tuningArea.Children.Remove(_hybrid);
                _hybrid = null;
            }
            return;
        }
        if (_hybrid is null)
        {
            _hybrid = new MusicHybridPanel(_l) { IsEnabled = Tuning.IsEnabled };
            _hybrid.SetStudioAvailable(_studioAvailable);
            _hybrid.Changed += value => SetExpertSettings(ExpertSettings with { Hybrid = value });
            _tuningArea.Children.Add(_hybrid);
        }
        _hybrid.Refresh(_expertSettings.Hybrid!);
    }

    internal void SetHybridStudioAvailable(bool available)
    {
        _studioAvailable = available;
        _hybrid?.SetStudioAvailable(available);
    }

    internal void SetHybridStep(int step, string state) => _hybrid?.SetStep(step, state);

    private void ApplyPanelSpacing()
    {
        var ftw = MusicFtwCatalog.IsFtw(Variation) || IsHybrid;
        _layout.Margin = ftw ? new(12, 6, 12, 6) : new(12);
        _toolbar.Margin = new(0, ftw ? 4 : 12, 0, 0);
        _readiness.Margin = new(0, ftw ? 3 : 8, 0, 0);
    }

    private void PersistTuning()
    {
        try { ModelExpertPresets.For(Variation).SetCurrent(_expertSettings); }
        catch (Exception error) when (error is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException) {
            _expertLoadError = error; UpdateCaption(); OptionsChanged?.Invoke();
        }
    }
    private void PersistOutput()
    {
        try { _outputPreferences.Save(_output.Settings); _outputError = null; }
        catch (Exception error) when (error is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException) { _outputError = error; }
        UpdateCaption(); OptionsChanged?.Invoke();
    }
    private static UIElement Icon(string geometry) => new Viewbox { Width = 22, Height = 22,
        Child = new System.Windows.Shapes.Path { Data = Geometry.Parse(geometry), Stroke = Brushes.White, StrokeThickness = 2.5 } };
    private string L(string key) => _l("Music.Generation." + key);
    private void Add(UIElement child, int column, int row, int span = 1)
    {
        Grid.SetColumn(child, column); Grid.SetRow(child, row); Grid.SetColumnSpan(child, span);
        if (child is FrameworkElement element && child != _readiness) element.Margin = new(0, 4, 8, 0);
        _settings.Children.Add(child);
    }
}
