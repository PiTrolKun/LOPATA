using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls;

internal sealed class MusicFtwGuidanceControl : Grid
{
    private const double Range = 1.6;
    private readonly ModelBubbleControl _bubble = new() { MaxWidth = 250, MaxHeight = 250 };
    private readonly MusicCircleDirections _directions;
    private readonly TextBlock _heading = MusicAudioUi.Text(13), _values = MusicAudioUi.Text(12), _seedLabel = MusicAudioUi.Text(12);
    private readonly CheckBox _separate = new(), _auto = new();
    private readonly Slider _seed = new() { Maximum = int.MaxValue, TickFrequency = 1, IsSnapToTickEnabled = true,
        SmallChange = 1, LargeChange = 1_000_000, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _seedValue = MusicAudioUi.Text(11);
    private readonly System.Windows.Controls.Button _reset;
    private readonly StackPanel _controls = new() { VerticalAlignment = VerticalAlignment.Center };
    private Func<string, string> _localize = key => key;
    private MusicExpertSettings? _settings;
    private long? _performedSeed;
    private int _manualSeed;
    private bool _refreshing;
    internal event Action<MusicExpertSettings>? SettingsChanged;

    internal MusicFtwGuidanceControl()
    {
        Visibility = Visibility.Collapsed;
        Margin = new(0, 4, 0, 0);
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        var heading = new Grid();
        heading.ColumnDefinitions.Add(new() { Width = new(1.2, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new());
        _heading.FontWeight = FontWeights.SemiBold;
        _heading.TextWrapping = TextWrapping.Wrap;
        heading.Children.Add(_heading);
        _values.Margin = new(8, 0, 0, 0);
        _values.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(_values, 1); heading.Children.Add(_values);
        Children.Add(heading);
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new() { Width = new(1.2, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _directions = new(_bubble); layout.Children.Add(_directions);
        var controls = _controls;
        _separate.Margin = new(0, 2, 0, 2); controls.Children.Add(_separate);
        controls.Children.Add(_seedLabel);
        var seedRow = new Grid();
        seedRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        seedRow.ColumnDefinitions.Add(new());
        seedRow.Children.Add(_auto);
        _seed.Margin = new(6, 0, 0, 0);
        Grid.SetColumn(_seed, 1); seedRow.Children.Add(_seed);
        controls.Children.Add(seedRow);
        _seedValue.TextWrapping = TextWrapping.Wrap;
        controls.Children.Add(_seedValue);
        _reset = MusicAudioUi.IconButton("Ftw.Guidance.Reset", "M5,8 A8,8 0 1 1 4,16 M5,3 V8 H10", Reset);
        _reset.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        _reset.VerticalAlignment = VerticalAlignment.Bottom;
        layout.Children.Add(controls);
        layout.Children.Add(_reset);
        Grid.SetRow(layout, 1); Children.Add(layout); ArrangeWidth(false);

        AutomationProperties.SetAutomationId(_bubble, "Music.Ftw.Guidance.Circle");
        AutomationProperties.SetAutomationId(_separate, "Music.Ftw.Guidance.SeparateLyrics");
        AutomationProperties.SetAutomationId(_auto, "Music.Ftw.ScoreSeed.Auto");
        AutomationProperties.SetAutomationId(_seed, "Music.Ftw.ScoreSeed");
        AutomationProperties.SetAutomationId(_seedValue, "Music.Ftw.ScoreSeed.Value");
        _bubble.PositionChanged += Move;
        _separate.Checked += (_, _) => SetSeparate(true);
        _separate.Unchecked += (_, _) => SetSeparate(false);
        _auto.Checked += (_, _) => SetSeed(null);
        _auto.Unchecked += (_, _) => SetSeed(_manualSeed);
        _seed.ValueChanged += (_, _) => SetSeed((int)Math.Round(_seed.Value));
    }

    internal void ArrangeWidth(bool wide)
    {
        Grid.SetColumnSpan(_directions, wide ? 1 : 2);
        Grid.SetColumn(_controls, wide ? 1 : 0); Grid.SetColumnSpan(_controls, wide ? 1 : 2);
        Grid.SetRow(_controls, wide ? 0 : 1);
        Grid.SetColumnSpan(_reset, wide ? 1 : 2);
        _controls.Margin = wide ? new(8, 0, 0, 0) : new(0, 2, 0, 0);
    }

    internal double AvailableCircleSize => _directions.AvailableCircleSize;

    internal void FitCircle(double size)
    {
        _bubble.MaxWidth = _bubble.MaxHeight = size;
    }

    internal void SetPerformedScoreSeed(long? seed)
    {
        _performedSeed = seed;
        _seedLabel.Text = seed.HasValue ? string.Format(CultureInfo.CurrentCulture, L("PerformedScoreSeed"), seed.Value) : L("ScoreSeed");
    }

    internal void Refresh(MusicExpertSettings settings, Func<string, string> localize)
    {
        Visibility = settings.Ftw is null ? Visibility.Collapsed : Visibility.Visible;
        if (settings.Ftw is not { } ftw) { _settings = null; return; }
        _localize = localize; _settings = settings;
        _refreshing = true;
        try
        {
            _heading.Text = L("Guidance");
            AutomationProperties.SetName(_bubble, _heading.Text);
            _directions.Update(L("StyleLeft"), L("StyleRight"), L("TextTop"), L("TextBottom"));
            if (_separate.Content is not TextBlock label || label.Text != L("SeparateLyrics"))
                _separate.Content = new TextBlock { Text = L("SeparateLyrics"), TextWrapping = TextWrapping.Wrap };
            _separate.ToolTip = L("SeparateLyricsHint");
            AutomationProperties.SetName(_separate, L("SeparateLyrics"));
            _separate.IsChecked = ftw.SeparateLyricsGuidance;
            _seed.ToolTip = L("ScoreSeedHint");
            AutomationProperties.SetName(_seed, L("ScoreSeed"));
            _auto.Content = L("Automatic"); _auto.IsChecked = ftw.ScoreSeed is null;
            _seed.IsEnabled = ftw.ScoreSeed is not null;
            if (ftw.ScoreSeed is int manual) _manualSeed = manual;
            _seed.Value = _manualSeed;
            _seedValue.Text = ftw.ScoreSeed?.ToString(CultureInfo.CurrentCulture) ?? L("ScoreSeedUsesMusic");
            SetPerformedScoreSeed(_performedSeed);
            MusicAudioUi.Label(_reset, L("ResetGuidance"));
            _bubble.IsEnabled = ftw.SeparateLyricsGuidance;
            var style = settings.Guidance;
            _values.Text = string.Format(CultureInfo.CurrentCulture, L("Values"), style, ftw.SeparateLyricsGuidance ? ftw.LyricsGuidance : style);
            _bubble.SetPosition(Math.Clamp((style - 2.4) / Range, -1, 1),
                ftw.SeparateLyricsGuidance ? Math.Clamp((ftw.LyricsGuidance - 1.6) / Range, -1, 1) : 0, true);
            AutomationProperties.SetHelpText(_bubble, _values.Text);
        }
        finally { _refreshing = false; }
    }

    private void Move(double x, double y)
    {
        if (_settings?.Ftw is not { SeparateLyricsGuidance: true } ftw) return;
        var next = _settings.Snapshot();
        next.Values["cfg_scale"] = Math.Round(2.4 + Range * x, 2);
        ftw = ftw with { LyricsGuidance = Math.Round(Math.Max(0, 1.6 + Range * y), 2) };
        SettingsChanged?.Invoke(next with { Ftw = ftw });
    }

    private void Reset()
    {
        if (_settings?.Ftw is not { } ftw) return;
        var next = _settings.Snapshot();
        var defaults = MusicFtwCatalog.Defaults(next.Variation);
        next.Values["cfg_scale"] = defaults.Get("cfg_scale");
        SettingsChanged?.Invoke(next with { Ftw = ftw with { SeparateLyricsGuidance = true, LyricsGuidance = defaults.Ftw!.LyricsGuidance, ScoreSeed = null } });
    }

    private void SetSeparate(bool enabled)
    {
        if (!_refreshing && _settings?.Ftw is { } ftw && ftw.SeparateLyricsGuidance != enabled)
            SettingsChanged?.Invoke(_settings with { Ftw = ftw with { SeparateLyricsGuidance = enabled } });
    }

    private void SetSeed(int? value)
    {
        if (!_refreshing && _settings?.Ftw is { } ftw && ftw.ScoreSeed != value)
            SettingsChanged?.Invoke(_settings with { Ftw = ftw with { ScoreSeed = value } });
    }

    private string L(string key) => _localize("Music.Ftw." + key);
}
