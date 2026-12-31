using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using AIHub.Models;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls;

internal sealed record MusicResingInput(MusicResingSpan Span, string Lyrics, MusicFtwPrompt Prompt,
    double? Guidance, int Count, int? Seed);

internal sealed class MusicResingEditor : UserControl, IDisposable
{
    private sealed record AudioChoice(string Label, string Path, int Index)
    {
        public override string ToString() => Label;
    }

    private readonly Func<string, string> _l;
    private readonly MusicGenerationJob _source;
    private readonly bool _flash;
    private readonly string _originalLyrics, _sourcePath;
    private readonly double _duration;
    private readonly MusicResingLyricsSelection _words;
    private readonly MusicResingRangeControl _range = new();
    private readonly MusicResingPlayback _preview = new();
    private readonly TextBox _karaoke = new() { IsReadOnly = true, IsInactiveSelectionHighlightEnabled = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBox _replace = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ComboBox _versions = new() { MinWidth = 144, Margin = new(0, 0, 8, 0) };
    private readonly ComboBox _count = new() { MinWidth = 55, ItemsSource = new[] { 1, 2, 3 }, SelectedIndex = 1 };
    private readonly CheckBox _fast = new() { VerticalContentAlignment = VerticalAlignment.Center, Margin = new(8, 0, 0, 0) };
    internal bool PreferVulkan => _flash && !_range.IsTail && _fast.IsChecked == true;
    private readonly CheckBox _guided = new() { VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Slider _guidance = new() { Minimum = 1, Maximum = 5, TickFrequency = 0.1, IsSnapToTickEnabled = true, Width = 96, Margin = new(8, 0, 12, 0) };
    private readonly TextBox _seed = new() { Width = 115, Margin = new(8, 0, 0, 0), MaxLength = 10 };
    private readonly CheckBox _loop = new() { VerticalContentAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
    private readonly TextBlock _time = MusicAudioUi.Text(), _message = MusicAudioUi.Text(), _textHint = MusicAudioUi.Text();
    private readonly Button _play, _run, _pause, _finish, _accent;
    private readonly WrapPanel _settings;
    private readonly Dictionary<MusicResingTextRange, string> _edits = new();
    private MusicLyricsPlaybackAdorner? _wholeTextHighlight;
    private MusicResingTextRange? _textRange;
    private MusicResingDraft? _draft;
    private bool _changing, _busy, _resumable, _disposed;
    internal event Action? StartRequested, PauseRequested, FinishRequested, CloseRequested, AlignRequested;
    internal int Candidate => (_versions.SelectedItem as AudioChoice)?.Index ?? -1;

    internal MusicResingEditor(MusicTrack track, MusicGenerationJob source, string sourcePath, MusicTimedLyrics? timing,
        TimeSpan position, Func<string, string> localize)
    {
        _l = localize;
        _source = source;
        _flash = MusicFlashCatalog.IsFlash(source.Variation);
        _sourcePath = sourcePath;
        _duration = track.Duration.TotalSeconds;
        _originalLyrics = MusicTimedLyrics.Normalize(source.Lyrics);
        _words = new MusicResingLyricsSelection(timing);
        _karaoke.Text = _originalLyrics;
        _guidance.Value = source.Expert.Ftw?.LyricsGuidance ?? 1.6;
        _guidance.IsEnabled = false;
        AutomationProperties.SetAutomationId(this, "Music.Resing.Editor");
        AutomationProperties.SetAutomationId(_karaoke, "Music.Resing.Karaoke");
        AutomationProperties.SetAutomationId(_replace, "Music.Resing.Text");
        AutomationProperties.SetName(_karaoke, _l("Music.Resing.Karaoke"));
        AutomationProperties.SetName(_replace, _l("Music.Resing.Text"));
        AutomationProperties.SetName(_seed, _l("Music.Resing.Seed"));
        AutomationProperties.SetName(_versions, _l("Music.Resing.Listen"));
        AutomationProperties.SetName(_count, _l("Music.Resing.Count"));

        var layout = new Grid { Margin = new(18, 12, 18, 12) };
        var heading = MusicAudioUi.Text(19);
        heading.Text = _l("Music.Resing.Open") + " · " + track.Title;
        heading.FontWeight = FontWeights.SemiBold;
        var close = Button("Common.Close", "Close", () => CloseRequested?.Invoke());
        var header = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(heading);
        Add(header);
        var sourceLabel = MusicAudioUi.Text();
        sourceLabel.Text = _l("Music.Resing.Karaoke");
        if (timing?.Lines.Length > 0) Add(sourceLabel);
        else
        {
            var align = Button("Music.Resing.Align", "Align", () => AlignRequested?.Invoke());
            var sourceHeader = new DockPanel();
            DockPanel.SetDock(align, Dock.Right);
            sourceHeader.Children.Add(align);
            sourceHeader.Children.Add(sourceLabel);
            Add(sourceHeader);
        }
        Add(_karaoke, flexible: true);
        Add(_range);
        _play = Button("Music.Resing.Play", "Play", _preview.Toggle);
        _loop.Content = _l("Music.Resing.Loop");
        AutomationProperties.SetAutomationId(_loop, "Music.Resing.Loop");
        Add(Band(_versions, _play, _loop, _time));
        var editLabel = MusicAudioUi.Text();
        editLabel.Text = _l("Music.Resing.Text");
        Add(editLabel);
        Add(_replace, flexible: true);
        _guided.Content = _l("Music.Resing.Guidance");
        _seed.ToolTip = _l("Music.Resing.SeedAuto");
        var countLabel = MusicAudioUi.Text();
        countLabel.Text = _l("Music.Resing.Count");
        var seedLabel = MusicAudioUi.Text();
        seedLabel.Margin = new(12, 0, 0, 0);
        seedLabel.Text = _l("Music.Resing.Seed");
        _accent = Button("Music.Text.Accent", "Accent", AddAccent);
        _accent.Content = MusicTextActionsControl.Icon("Accent");
        _accent.ToolTip = _l("Music.Text.Accent.Hint");
        _accent.Margin = new(12, 0, 0, 0);
        AutomationProperties.SetName(_accent, _l("Music.Text.Accent"));
        ToolTipService.SetShowOnDisabled(_accent, true);
        _settings = new WrapPanel();
        if (!_flash) _settings.Children.Add(Band(_guided, _guidance));
        _settings.Children.Add(Band(countLabel, _count));
        _settings.Children.Add(Band(seedLabel, _seed, _accent));
        if (_flash && MusicSeparationRuntime.Available)
        {
            _fast.Content = _l("Music.Resing.FastSeparation");
            _fast.ToolTip = _l("Music.Resing.SeparationHint");
            _fast.IsChecked = MusicSeparationRuntime.Installed;
            AutomationProperties.SetAutomationId(_fast, "Music.Resing.FastSeparation");
            _settings.Children.Add(_fast);
        }
        Add(_settings);
        _textHint.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(_textHint, "Music.Resing.TextHint");
        Add(_textHint);
        _message.TextWrapping = TextWrapping.Wrap;
        Add(_message);
        _run = Button("Music.Resing.Generate", "Generate", () => StartRequested?.Invoke());
        _pause = Button("Music.Resing.Pause", "Pause", () => PauseRequested?.Invoke());
        _finish = Button("Music.Resing.Finish", "Finish", () => FinishRequested?.Invoke());
        var actions = Band(_run, _pause, _finish);
        actions.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        Add(actions);
        Content = layout;

        _range.Changed += RangeChanged;
        _range.SeekRequested += _preview.SeekFromTrack;
        _karaoke.SelectionChanged += (_, _) => TextSelected();
        Loaded += (_, _) => AttachHighlight();
        _loop.Checked += (_, _) => _preview.Loop = true;
        _loop.Unchecked += (_, _) => _preview.Loop = false;
        _guided.Checked += (_, _) => { _guidance.IsEnabled = true; InputsChanged(); };
        _guided.Unchecked += (_, _) => { _guidance.IsEnabled = false; InputsChanged(); };
        _guidance.ValueChanged += (_, _) => InputsChanged();
        _replace.TextChanged += (_, _) => TextEdited();
        _replace.SelectionChanged += (_, _) => UpdateAccent();
        _seed.TextChanged += (_, _) => InputsChanged();
        _preview.Changed += UpdatePlayback;
        _preview.Failed += key => Message(_l(key));
        _versions.SelectionChanged += (_, _) => SelectPreview();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            CloseRequested?.Invoke();
        };

        var start = Math.Max(0, Math.Min(position.TotalSeconds, _duration - Math.Min(6, _duration)));
        _range.Configure(_duration, new(start, Math.Min(_duration, start + 6)), _l, _flash);
        RangeChanged();
        SetDraft(null);

        void Add(UIElement content, bool flexible = false)
        {
            var row = layout.RowDefinitions.Count;
            layout.RowDefinitions.Add(new RowDefinition
            {
                Height = flexible ? new GridLength(1, GridUnitType.Star) : GridLength.Auto,
                MinHeight = flexible ? 44 : 0
            });
            if (content is FrameworkElement element) element.Margin = new(0, 0, 0, 7);
            Grid.SetRow(content, row);
            layout.Children.Add(content);
        }
    }

    internal MusicResingInput Input()
    {
        var lyrics = _originalLyrics;
        if (_textRange is { } text)
        {
            var input = MusicTimedLyrics.Normalize(_replace.Text);
            if (input.Length == 0) throw new InvalidDataException("Music.Resing.TextRequired");
            lyrics = lyrics[..text.Start] + input + lyrics[text.End..];
        }

        int? seed = null;
        if (!string.IsNullOrWhiteSpace(_seed.Text))
        {
            if (!int.TryParse(_seed.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value is < 1 or > int.MaxValue - 3)
                throw new InvalidDataException("Music.Resing.SeedInvalid");
            seed = value;
        }

        var prompt = _flash ? new MusicFtwPrompt(_source.Style, lyrics)
            : lyrics == _originalLyrics && _source.FtwPrompt is { } original
            ? original : MusicFtwPrompt.Prepare(_source.Style, lyrics, _source.Wishes);
        return new(_range.Span, lyrics, prompt, !_flash && _guided.IsChecked == true ? _guidance.Value : null,
            _count.SelectedItem is int count ? count : 2, seed);
    }

    internal void SetDraft(MusicResingDraft? draft, Func<int, string>? candidatePath = null, bool restore = false)
    {
        _draft = draft;
        if (_flash && draft is not null) _fast.IsChecked = draft.PreferVulkan;
        if (restore && draft is not null)
        {
            _range.Set(draft.Span, feedback: false);
            _changing = true;
            try
            {
                if (_textRange is { } text && draft.Lyrics.Length >= text.Start + _originalLyrics.Length - text.End &&
                    draft.Lyrics.StartsWith(_originalLyrics[..text.Start], StringComparison.Ordinal) &&
                    draft.Lyrics.EndsWith(_originalLyrics[text.End..], StringComparison.Ordinal))
                {
                    var replacement = draft.Lyrics[text.Start..(draft.Lyrics.Length - (_originalLyrics.Length - text.End))];
                    _replace.Text = replacement;
                    if (replacement != OriginalText(text)) _edits[text] = replacement;
                }
                _guided.IsChecked = draft.Guidance is not null;
                if (draft.Guidance is { } guidance) _guidance.Value = guidance;
                _count.SelectedItem = draft.Candidates.Length;
            }
            finally { _changing = false; }
            _draft = draft;
        }

        var choices = new List<AudioChoice> { new(_l("Music.Resing.Original"), _sourcePath, -1) };
        if (draft is not null && candidatePath is not null)
        {
            for (var index = 0; index < draft.Candidates.Length; index++)
                if (draft.Candidates[index].AudioHash is not null)
                    choices.Add(new(string.Format(_l("Music.Resing.Variant"), index + 1), candidatePath(index), index));
        }
        _versions.ItemsSource = choices;
        _versions.SelectedItem = choices.Find(choice => choice.Index == draft?.ChosenCandidate) ?? choices[^1];
        UpdateTextHint();
        RefreshActions();
    }

    internal void SetBusy(bool busy, bool resumable)
    {
        _busy = busy;
        _resumable = resumable;
        _range.IsEnabled = _karaoke.IsEnabled = _settings.IsEnabled = !busy && !resumable;
        _replace.IsEnabled = !busy && !resumable && _textRange is not null;
        UpdateAccent();
        RefreshActions();
    }

    internal void Message(string value) => _message.Text = value;

    private void TextSelected()
    {
        if (_changing || _busy || _karaoke.SelectionLength == 0) return;
        if (_words.FromText(_karaoke.SelectionStart, _karaoke.SelectionLength) is not { } word) return;
        var start = Math.Min(word.From, Math.Max(0, _duration - MusicResingSpan.MinimumSeconds));
        _range.Set(new(start, word.To));
    }

    private void RangeChanged()
    {
        var span = _range.Span;
        _preview.Range = span;
        _preview.ThroughEnd = _range.IsTail;
        _fast.Visibility = _range.IsTail ? Visibility.Collapsed : Visibility.Visible;
        _changing = true;
        try
        {
            if (_words.FromTime(span, wholeOnly: false) is { } highlight)
                _karaoke.Select(highlight.Start, highlight.Length);
            else _karaoke.Select(0, 0);
            var complete = _words.FromTime(span, wholeOnly: true);
            if (complete != _textRange)
            {
                var replacement = complete is { } text ? TextForSelection(text) : "";
                _textRange = complete;
                _replace.Text = replacement;
            }
            _replace.IsEnabled = !_busy && !_resumable && complete is not null;
            _replace.ToolTip = complete is null ? _l("Music.Resing.NoTimedText") : null;
        }
        finally { _changing = false; }
        UpdateTextHint();
        UpdateHighlight();
        InputsChanged();
        UpdatePlayback();
        RefreshActions();
    }

    private string OriginalText(MusicResingTextRange range) => _originalLyrics.Substring(range.Start, range.Length);

    private string TextForSelection(MusicResingTextRange range)
    {
        // A manually edited ending owns its text, even after switching back to a short selection.
        if (_edits.TryGetValue(range, out var saved)) return saved;
        if (_flash && _textRange is { } previous && range.Start <= previous.Start && range.End >= previous.End)
            return _originalLyrics[range.Start..previous.Start] + MusicTimedLyrics.Normalize(_replace.Text)
                + _originalLyrics[previous.End..range.End];
        return OriginalText(range);
    }

    private void AddAccent()
    {
        if (!_replace.IsEnabled) return;
        var source = MusicLyricsEditor.CaptureSelection(_replace);
        MusicLyricsEditor.ApplyEdit(_replace, source, MusicTextEdits.Accent(source));
    }

    private void UpdateAccent() => _accent.IsEnabled =
        _replace.IsEnabled && MusicTextEdits.Accent(MusicLyricsEditor.CaptureSelection(_replace)) is not null;

    private void TextEdited()
    {
        if (!_changing && _textRange is { } range)
        {
            if (_replace.Text == OriginalText(range)) _edits.Remove(range);
            else _edits[range] = _replace.Text;
        }
        UpdateTextHint();
        InputsChanged();
    }

    private void UpdateTextHint()
    {
        UpdateAccent();
        var hints = new List<string>(2);
        if (_range.IsTail) hints.Add(_l("Music.Resing.FlashTailHint"));
        if (_words.HasPartialLine(_range.Span)) hints.Add(_l("Music.Resing.PartialLine"));
        if (_textRange is { } range)
        {
            var original = MusicRhymePhonetics.RussianSyllables(OriginalText(range));
            var updated = MusicRhymePhonetics.RussianSyllables(_replace.Text);
            if (original > 0 && updated - original >= Math.Max(3, original / 4.0))
                hints.Add(_l("Music.Resing.MoreSyllables"));
        }
        _textHint.Text = string.Join(" ", hints);
        _textHint.Visibility = hints.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AttachHighlight()
    {
        if (_wholeTextHighlight is not null || AdornerLayer.GetAdornerLayer(_karaoke) is not { } layer) return;
        _wholeTextHighlight = new MusicLyricsPlaybackAdorner(_karaoke);
        layer.Add(_wholeTextHighlight);
        UpdateHighlight();
    }

    private void UpdateHighlight()
    {
        if (_words.HasPartialLine(_range.Span) && _textRange is { } whole)
            _wholeTextHighlight?.SetRange(whole.Start, whole.Length, modelChange: true);
        else _wholeTextHighlight?.SetRange(0, 0);
    }

    private void InputsChanged()
    {
        if (_changing || _busy || _resumable || _draft is null) return;
        SetDraft(null);
    }

    private void SelectPreview()
    {
        if (_versions.SelectedItem is AudioChoice choice) _preview.Open(choice.Path);
        RefreshActions();
    }

    private void UpdatePlayback()
    {
        var span = _range.Span;
        _range.PlaybackPosition(_preview.TrackPosition);
        _time.Text = $"{Stamp(_preview.Position)}  ·  {Stamp(span.Start)} – {Stamp(_preview.End)}";
        _play.Content = _l(_preview.Playing ? "Music.Resing.StopListening" : "Music.Resing.Play");
    }

    private void RefreshActions()
    {
        _finish.IsEnabled = !_busy && !_resumable && Candidate >= 0;
        _run.IsEnabled = !_busy;
        _run.Content = _l(_resumable ? "Music.Resing.Resume" :
            _range.IsTail ? "Music.Resing.FlashTail" : "Music.Resing.Generate");
        _pause.IsEnabled = _busy;
    }

    private static string Stamp(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"m\:ss\.ff");

    private Button Button(string key, string id, Action action)
    {
        var button = new Button { Content = _l(key), Padding = new(10, 4, 10, 4), Margin = new(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(button, "Music.Resing." + id);
        button.Click += (_, _) => action();
        return button;
    }

    private static StackPanel Band(params UIElement[] elements)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var element in elements) panel.Children.Add(element);
        return panel;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_wholeTextHighlight is { } highlight)
        {
            AdornerLayer.GetAdornerLayer(_karaoke)?.Remove(highlight);
            highlight.Dispose();
        }
        _preview.Dispose();
    }
}
