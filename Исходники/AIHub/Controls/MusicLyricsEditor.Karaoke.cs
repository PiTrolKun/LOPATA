using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using AIHub.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

public sealed partial class MusicLyricsEditor
{
    private TextBox _result = null!;
    private MusicLyricsPlaybackAdorner? _resultHighlight;
    private MusicLyricsPlaybackScroll? _resultScroll;
    private MusicLyricsColorAdorner? _resultColor;
    private MusicLyricsColorAdorner? _resultStrike;
    private MusicPlaybackTextRange[] _resultChanges = [];
    private readonly WrapPanel _karaokeLegend = new() { Margin = new(4, 0, 0, 3), Opacity = .82, Visibility = Visibility.Collapsed };
    private readonly TextBlock _legendAuthor = new(), _legendChanges = new(), _legendPlayback = new(), _legendUnconfirmed = new();
    internal event Action<ContextMenu, int>? ResultMenuOpening;
    internal bool CanSubmitResult => !_disposed && (_ace || _tokenizer is not null);

    private void AddKaraokeResult(Grid grid)
    {
        AddKaraokeLegend(grid);
        _result = new TextBox
        {
            IsReadOnly = true, IsUndoEnabled = false, TextWrapping = _editor.TextWrapping,
            VerticalScrollBarVisibility = _editor.VerticalScrollBarVisibility,
            HorizontalScrollBarVisibility = _editor.HorizontalScrollBarVisibility,
            FontSize = _editor.FontSize, BorderThickness = _editor.BorderThickness, Padding = _editor.Padding,
            Visibility = Visibility.Collapsed, ContextMenu = new ContextMenu()
        };
        _result.SetResourceReference(BackgroundProperty, "PanelBrush");
        _result.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(_result, "Music.Lyrics.Result");
        var layer = new AdornerDecorator { Child = _result };
        Grid.SetRow(layer, 2);
        grid.Children.Add(layer);
        _resultColor = new(_result, "KaraokeChangeBrush");
        layer.AdornerLayer.Add(_resultColor);
        _resultStrike = new(_result, "TextPrimaryBrush", strikethrough: true);
        layer.AdornerLayer.Add(_resultStrike);
        _resultHighlight = new(_result);
        layer.AdornerLayer.Add(_resultHighlight);
        _resultScroll = new(_result);
        _result.ContextMenuOpening += (_, e) => ResultMenuOpening?.Invoke(_result.ContextMenu,
            e.CursorLeft < 0 ? _result.CaretIndex : _result.GetCharacterIndexFromPoint(Mouse.GetPosition(_result), false));
    }

    internal void ShowKaraoke(MusicKaraokeText? result, int[] marks)
    {
        if (_disposed) return;
        _playbackHighlight?.SetMarks(marks);
        if (result is null && _result.Visibility == Visibility.Visible) _result.Clear();
        else if (result is not null && _result.Text != result.Text) _result.Text = result.Text;
        _resultChanges = result?.Changes ?? [];
        _resultColor?.SetRanges(_resultChanges);
        _resultStrike?.SetRanges(result?.Unconfirmed ?? []);
        _legendUnconfirmed.Visibility = result?.Unconfirmed.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var active = result is not null;
        _karaokeLegend.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        _result.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        _editor.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddKaraokeLegend(Grid grid)
    {
        AutomationProperties.SetAutomationId(_karaokeLegend, "Music.Karaoke.ColorLegend");
        Grid.SetRow(_karaokeLegend, 1);
        _legendAuthor.Margin = new(0, 0, 10, 0);
        _legendChanges.Margin = new(0, 0, 10, 0);
        _legendAuthor.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _legendChanges.SetResourceReference(TextBlock.ForegroundProperty, "KaraokeChangeBrush");
        _legendPlayback.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _legendUnconfirmed.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _legendUnconfirmed.TextDecorations = System.Windows.TextDecorations.Strikethrough;
        foreach (var label in new[] { _legendAuthor, _legendChanges, _legendPlayback, _legendUnconfirmed }) label.FontSize = 10.5;
        _karaokeLegend.Children.Add(_legendAuthor);
        _karaokeLegend.Children.Add(_legendChanges);
        var playback = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 10, 0) };
        var outline = new Border { Width = 9, Height = 7, BorderThickness = new(1), CornerRadius = new(1),
            VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 4, 0) };
        outline.SetResourceReference(Border.BorderBrushProperty, "KaraokePlaybackBrush");
        playback.Children.Add(outline);
        playback.Children.Add(_legendPlayback);
        _karaokeLegend.Children.Add(playback);
        _karaokeLegend.Children.Add(_legendUnconfirmed);
        grid.Children.Add(_karaokeLegend);
        LocalizeKaraokeLegend();
    }

    private void LocalizeKaraokeLegend()
    {
        _legendAuthor.Text = _l("Music.Karaoke.LegendAuthor");
        _legendChanges.Text = _l("Music.Karaoke.LegendChanges");
        _legendPlayback.Text = _l("Music.Karaoke.LegendPlayback");
        _legendUnconfirmed.Text = _l("Music.Karaoke.LegendUnconfirmed");
    }

    internal void SetIntentHighlight(MusicPlaybackTextRange? range, int? mark, bool playing)
    {
        _playbackHighlight?.SetRange(range?.Start ?? 0, range?.Length ?? 0);
        _playbackHighlight?.SetActiveMark(mark);
        if (range is { } value) _playbackScroll?.Follow(value.Start, value.Length, playing);
        else if (mark is { } index && _editor.Text.Length > 0)
            _playbackScroll?.Follow(Math.Clamp(index - 1, 0, _editor.Text.Length - 1), 1, playing);
        else _playbackScroll?.Clear();
    }

    internal void SetResultHighlight(MusicPlaybackTextRange? range, bool playing)
    {
        if (range is { } value)
        {
            _resultHighlight?.SetRange(value.Start, value.Length, _resultChanges.Contains(value));
            _resultScroll?.Follow(value.Start, value.Length, playing);
        }
        else { _resultHighlight?.SetRange(0, 0); _resultScroll?.Clear(); }
    }

    internal async Task<string?> CheckResultBudgetAsync(string lyrics, CancellationToken token)
    {
        if (!CanSubmitResult) return "Music.Editor.Unavailable";
        if (_ace) return string.IsNullOrWhiteSpace(lyrics) ? "Music.Karaoke.NoResult" : null;
        var tokenizer = _tokenizer!;
        var tags = _tags;
        var instruction = _instruction;
        var reserve = _outputReserve;
        var revision = _revision;
        var usage = await Task.Run(() => MusicTextBudget.Measure(tokenizer, lyrics, tags, instruction, reserve, token), token);
        if (_disposed || _revision != revision) return "Music.Karaoke.Changed";
        return usage.Exceeded ? "Music.Editor.Exceeded" : null;
    }
}
