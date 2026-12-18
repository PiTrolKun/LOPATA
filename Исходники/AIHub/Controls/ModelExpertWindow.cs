using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls;

/// <summary>Shared expert surface: parameter descriptions and controls are driven by an engine catalog.</summary>
public sealed partial class ModelExpertWindow : Window
{
    private readonly Func<string, string> _l;
    private readonly ModelExpertPresets _store;
    private readonly StackPanel _parameters = new();
    private readonly TextBlock _modified = MusicWishUi.Text("");
    private MusicExpertSettings _draft;
    private readonly Dictionary<string, Button> _pinButtons = new();
    public event Action<MusicExpertSettings>? PreviewChanged;
    public MusicExpertSettings Result { get; private set; }
    public ModelExpertWindow(MusicExpertSettings settings, Func<string, string> localize, ModelExpertPresets? store = null)
    {
        _l = localize; _store = store ?? ModelExpertPresets.For(settings.Variation);
        _draft = settings.Snapshot(); Result = settings.Snapshot();
        MusicWishUi.PrepareWindow(this, (_store.Collection == "Simple" ? _l("Music.Tuning.Library") : L("Title")) + " · " + MusicModelVariants.Name(settings.Variation), "Music.Expert.Window", 880);
        var root = new DockPanel { Margin = new(16), LastChildFill = true };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        footer.Children.Add(MusicWishUi.Button(L("Reset"), "Music.Expert.Reset", () => { _draft = MusicModelVariants.Defaults(_draft.Variation); _selected = null; Reload(); Render(); Changed(); }));
        footer.Children.Add(MusicWishUi.Button(L("Apply"), "Music.Expert.Apply", Apply));
        footer.Children.Add(MusicWishUi.Button(L("Cancel"), "Music.Expert.Cancel", () => { DialogResult = false; }));
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var header = BuildPresets(); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        root.Children.Add(new ScrollViewer { Content = _parameters, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = root; Render(); Changed();
    }
    private string L(string key) => _l("Music.Expert." + key);
    private string ParameterKey(string key) => key[(key.LastIndexOf('.') + 1)..];
    private void Render()
    {
        _parameters.Children.Clear();
        _pinButtons.Clear();
        if (MusicFlashCatalog.IsFlash(_draft.Variation)) { RenderFlash(); return; }
        if (MusicHeartMuLaCatalog.IsHeart(_draft.Variation)) { RenderHeartMuLa(); return; }
        if (MusicDiffRhythmCatalog.IsDiff(_draft.Variation)) { RenderDiffRhythm(); return; }
        if (MusicAceCatalog.IsAce(_draft.Variation)) { RenderAce(); return; }
        if (_store.Collection == "Simple") {
            _parameters.Children.Add(MusicWishUi.Text(_l("Music.Tuning.FullSnapshot")));
            if (_draft.Variation == MusicStudioRuntime.Variation || MusicFtwCatalog.IsFtw(_draft.Variation))
                _parameters.Children.Add(MusicWishUi.Text(L("StudioSolver") + ": "
                    + L(_draft.StudioSolver == "ab2" ? "Choice.Ab2" : "Choice.Midpoint")));
            foreach (var p in MusicExpertCatalog.Parameters.Where(p => MusicModelVariants.SupportsParameter(_draft.Variation, p.Key))) _parameters.Children.Add(MusicWishUi.Text(
                L("Parameter." + ParameterKey(p.Key)) + " (" + p.Key + "): " + Number(_draft.Get(p.Key))));
            if (_selected?.Recipe is { } recipe) _parameters.Children.Add(MusicWishUi.Text(recipe.Source + "\n" + recipe.Adaptation));
            return;
        }
        _parameters.Children.Add(MusicWishUi.Text(L("Warning")));
        if (_draft.Variation == MusicStudioRuntime.Variation || MusicFtwCatalog.IsFtw(_draft.Variation)) RenderStudioSolver();
        if (MusicFtwCatalog.IsFtw(_draft.Variation))
            RenderFtwSettings();
        foreach (var group in MusicExpertCatalog.Parameters.Where(p => MusicModelVariants.SupportsParameter(_draft.Variation, p.Key)).GroupBy(p => p.Group))
        {
            _parameters.Children.Add(MusicWishUi.Text(L("Group." + group.Key), true));
            foreach (var parameter in group) AddParameter(parameter);
        }
        _parameters.Children.Add(MusicWishUi.Text(L("Managed")));
    }

    private void RenderFtwSettings()
    {
        var ftw = _draft.Ftw!;
        _parameters.Children.Add(MusicWishUi.Text(_l("Music.Ftw.ExpertHint")));
        var decoderLabel = _l("Music.Ftw.Decoder");
        _parameters.Children.Add(MusicWishUi.Text(decoderLabel));
        var decoder = new System.Windows.Controls.ComboBox
        {
            ItemsSource = MusicFtwDecoders.Profiles,
            DisplayMemberPath = nameof(MusicFtwDecoderInfo.DisplayName),
            SelectedItem = MusicFtwDecoders.Get(ftw.Decoder),
            ToolTip = _l("Music.Ftw.DecoderHint"),
            MinWidth = 160,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            Margin = new(0, 0, 0, 6)
        };
        AutomationProperties.SetAutomationId(decoder, "Music.Expert.Ftw.Decoder");
        AutomationProperties.SetName(decoder, decoderLabel);
        decoder.SelectionChanged += (_, _) =>
        {
            if (decoder.SelectedItem is not MusicFtwDecoderInfo choice) return;
            _draft = _draft with { Ftw = _draft.Ftw! with { Decoder = choice.Kind } };
            Changed();
        };
        _parameters.Children.Add(decoder);
        var separate = MusicWishUi.Check(_l("Music.Ftw.SeparateLyrics"), ftw.SeparateLyricsGuidance, enabled =>
        {
            _draft = _draft with { Ftw = _draft.Ftw! with { SeparateLyricsGuidance = enabled } };
            Render(); Changed();
        });
        separate.ToolTip = _l("Music.Ftw.SeparateLyricsHint");
        AutomationProperties.SetAutomationId(separate, "Music.Expert.Ftw.SeparateLyrics");
        _parameters.Children.Add(separate);
        var lyrics = Entry("LyricsGuidance", "cfg_lyrics", Number(ftw.LyricsGuidance));
        lyrics.IsEnabled = ftw.SeparateLyricsGuidance;
        lyrics.TextChanged += (_, _) =>
        {
            if (!double.TryParse(lyrics.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
                && !double.TryParse(lyrics.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) value = double.NaN;
            _draft = _draft with { Ftw = _draft.Ftw! with { LyricsGuidance = value } }; Changed();
        };
        var seed = Entry("ScoreSeed", "abc_seed", ftw.ScoreSeed?.ToString(CultureInfo.CurrentCulture) ?? "");
        seed.ToolTip = _l("Music.Ftw.ScoreSeedHint");
        seed.TextChanged += (_, _) =>
        {
            int? value = string.IsNullOrWhiteSpace(seed.Text) ? null
                : int.TryParse(seed.Text, NumberStyles.None, CultureInfo.CurrentCulture, out var parsed) ? parsed : -1;
            _draft = _draft with { Ftw = _draft.Ftw! with { ScoreSeed = value } }; Changed();
        };

        TextBox Entry(string key, string parameter, string value)
        {
            var title = _l("Music.Ftw." + key);
            _parameters.Children.Add(MusicWishUi.Text(title + " (" + parameter + ")"));
            var input = new TextBox { Text = value, MinWidth = 120, Padding = new(4), Margin = new(0, 0, 0, 6),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            AutomationProperties.SetAutomationId(input, "Music.Expert." + parameter);
            AutomationProperties.SetName(input, title);
            _parameters.Children.Add(input);
            return input;
        }
    }
    private void AddParameter(ExpertParameter p)
    {
        var row = new Grid { Margin = new(0, 3, 8, 8) };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new(1.2, GridUnitType.Star) });
        var editor = new StackPanel { Margin = new(0, 0, 18, 0) };
        editor.IsEnabled = p.Group != "PlanSampling" || _draft.Cot != "off";
        var label = MusicWishUi.Text(L("Parameter." + ParameterKey(p.Key)));
        label.ToolTip = p.Key; editor.Children.Add(label);
        var pin = MusicWishUi.Button("", "Music.Expert.Auto." + p.Key, () => Guard(() => {
            _draft = MusicTuningProfile.Release(_draft, p.Key); Render(); Changed();
        }));
        pin.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        _pinButtons[p.Key] = pin; editor.Children.Add(pin); UpdatePin(p.Key);
        var description = MusicWishUi.Text(L("Description." + ParameterKey(p.Key)));
        description.ToolTip = p.Key; Grid.SetColumn(description, 1); row.Children.Add(description);
        row.Children.Add(editor); _parameters.Children.Add(row);
        if (p.Choices is not null)
        {
            var box = new ComboBox { MinHeight = 30, MaxWidth = 300, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
            foreach (var choice in p.Choices) box.Items.Add(L("Choice." + choice));
            box.SelectedIndex = _draft.Integer(p.Key); box.ToolTip = p.Key;
            AutomationProperties.SetAutomationId(box, "Music.Expert." + p.Key);
            box.SelectionChanged += (_, _) => { _draft.Values[p.Key] = box.SelectedIndex; Edited(p.Key); if (p.Key == "cot") Render(); };
            editor.Children.Add(box); return;
        }
        var auto = p.Key is "seed" or "lm_seed" or "cfg_scale";
        CheckBox? automatic = null;
        if (auto) {
            automatic = MusicWishUi.Check(L("Automatic"), _draft.Get(p.Key) == -1, _ => { });
            editor.Children.Add(automatic);
        }
        var input = new TextBox { Text = Number(_draft.Get(p.Key) < 0 ? p.Key == "cfg_scale" ? 1 : 0 : _draft.Get(p.Key)),
            MinWidth = 85, MaxWidth = 150, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Padding = new(4), ToolTip = p.Key };
        AutomationProperties.SetAutomationId(input, "Music.Expert." + p.Key);
        Slider? slider = null;
        if (p.Key is not ("seed" or "lm_seed")) {
            slider = new Slider { Minimum = auto ? 0 : p.Minimum, Maximum = p.Maximum, TickFrequency = p.Step,
                IsSnapToTickEnabled = true, Value = Math.Max(auto ? 0 : p.Minimum, _draft.Get(p.Key)), MinWidth = 120,
                Margin = new(0, 2, 8, 2), ToolTip = p.Key };
            AutomationProperties.SetAutomationId(slider, "Music.Expert.Slider." + p.Key);
            editor.Children.Add(slider);
        }
        // Exact entry supplements sliders for large ranges; it never rounds silently on Apply.
        editor.Children.Add(input);
        var updating = false;
        input.TextChanged += (_, _) => {
            if (updating) return;
            if (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) ||
                double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) {
                _draft.Values[p.Key] = v;
                if (slider is not null) { updating = true; slider.Value = v; updating = false; }
            } else _draft.Values[p.Key] = double.NaN;
            Edited(p.Key);
        };
        if (slider is not null) slider.ValueChanged += (_, _) => {
            if (updating) return; updating = true;
            var v = Math.Round(slider.Value, 3); _draft.Values[p.Key] = v; input.Text = Number(v);
            updating = false; Edited(p.Key);
        };
        if (automatic is not null) {
            input.IsEnabled = automatic.IsChecked != true; if (slider is not null) slider.IsEnabled = input.IsEnabled;
            void Switch() {
                input.IsEnabled = automatic.IsChecked != true; if (slider is not null) slider.IsEnabled = input.IsEnabled;
                _draft.Values[p.Key] = automatic.IsChecked == true ? -1 :
                    double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) ? v : double.NaN;
                Edited(p.Key);
            }
            automatic.Checked += (_, _) => Switch(); automatic.Unchecked += (_, _) => Switch();
        }
    }
    private static string Number(double number) => number.ToString("0.###", CultureInfo.CurrentCulture);
    private void Edited(string key)
    {
        if (MusicHeartMuLaCatalog.NoCircle(_draft.Variation)) { Changed(); return; }
        _draft = MusicTuningProfile.Pin(_draft, key);
        if (_draft.Get(key) == -1 && key is "cfg_scale" or "seed" or "lm_seed")
            _draft = _draft with { Tuning = MusicTuningProfile.State(_draft) with { Pins = MusicTuningProfile.State(_draft).Pins.Except([key]).ToArray() } };
        UpdatePin(key); Changed();
    }
    private void UpdatePin(string key)
    {
        if (!_pinButtons.TryGetValue(key, out var button)) return;
        var pinned = MusicTuningProfile.State(_draft).Pins.Contains(key);
        button.Content = L(pinned ? "Pinned" : "Following");
        button.ToolTip = L("FollowHint"); button.IsEnabled = pinned;
    }
    private void Changed()
    {
        var reference = _selected is null ? MusicModelVariants.Defaults(_draft.Variation) : _selected.Settings;
        _modified.Text = (_draft.SameAs(reference) ? "" : L("Modified")) +
            (MusicHeartMuLaCatalog.NoCircle(_draft.Variation) ? "" : " · " + string.Format(L("PinCount"), MusicTuningProfile.State(_draft).Pins.Length));
        try { ValidateDraft(); PreviewChanged?.Invoke(_draft.Snapshot()); }
        catch (System.IO.InvalidDataException) { /* Incomplete text edits do not replace the effective preview. */ }
    }
    private void Apply()
    {
        try { ValidateDraft(); if (_store.Collection == "Expert") _store.SetCurrent(_draft); Result = _draft.Snapshot(); DialogResult = true; }
        catch (Exception error) when (error is System.IO.IOException or ArgumentException or System.Text.Json.JsonException or UnauthorizedAccessException)
        { ShowError(error); }
    }
    private void ValidateDraft()
    {
        _draft.Validate();
        if (_draft.Variation == MusicStudioRuntime.Variation && _draft.StudioSolver == "ab2"
            && !MusicStudioRuntime.SelectedProfile.SupportsAb2)
            throw new System.IO.InvalidDataException(L("UnsupportedSolver"));
        if (MusicAceCatalog.IsAce(_draft.Variation) && _draft.Get("inference_steps") > MusicAceCatalog.MaximumInferenceSteps)
            throw new System.IO.InvalidDataException(_l("Music.Ace.StepsLimit"));
    }
    private void ShowError(Exception error) => MessageBox.Show(this, L("Invalid") + "\n" + error.Message,
        L("Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
}
