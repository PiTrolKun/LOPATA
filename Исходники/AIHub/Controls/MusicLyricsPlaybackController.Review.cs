using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Models;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AIHub.Controls;

public sealed partial class MusicLyricsPlaybackController
{
    private void FillReviewMenu(ContextMenu menu, int offset)
    {
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = _l("Music.Karaoke.Copy"), Command = ApplicationCommands.Copy, CommandTarget = menu.PlacementTarget });
        if (_karaokeText is not { } text) return;
        var cue = text.Cues.FirstOrDefault(item => item.Result is { } range &&
            offset >= range.Start && offset < range.Start + range.Length);
        if (cue?.Line is { StartSeconds: not null } line)
            Add(menu.Items, "Music.LyricsPerformance.Play", () => PlayPerformedLine(line));
        if (_view.Player.CanHighlightPlayback && !_reviewing)
            Add(menu.Items, "Music.LyricsPerformance.Mark", () => Mark(null));

        var near = _view.Player.PlaybackPosition.TotalSeconds;
        var candidates = text.Cues.Where(item => item.Line.Kind == MusicPerformedLine.Candidate)
            .OrderBy(item => item.Line.StartSeconds is { } start ? Math.Abs(start - near) : double.PositiveInfinity)
            .Take(20).ToArray();
        if (candidates.Length == 0 || _reviewing) return;
        var review = new MenuItem { Header = _l("Music.Karaoke.Review") };
        foreach (var item in candidates)
        {
            var candidate = item.Line;
            var phrase = new MenuItem { Header = new TextBlock { Text = candidate.Text, MaxWidth = 420, TextWrapping = System.Windows.TextWrapping.Wrap } };
            if (candidate.StartSeconds is not null)
            {
                Add(phrase.Items, "Music.LyricsPerformance.Play", () => PlayPerformedLine(candidate));
                Add(phrase.Items, "Music.LyricsPerformance.Mark", () => Mark(candidate));
            }
            Add(phrase.Items, "Music.LyricsPerformance.Confirm", () => ConfirmPerformedLine(candidate));
            review.Items.Add(phrase);
        }
        menu.Items.Add(review);

        void Mark(MusicPerformedLine? candidate)
        {
            if (candidate is null && !_view.Player.CanHighlightPlayback) return;
            var revision = _selectionRevision;
            var position = _view.Player.PlaybackPosition.TotalSeconds;
            if (MusicKaraokeDialog.VocalEvent(_view, _l) is { } name && revision == _selectionRevision)
                MarkVocalEvent(candidate, name, position);
        }
        void Add(ItemCollection items, string key, Action action)
        {
            var item = new MenuItem { Header = _l(key) };
            item.Click += (_, _) => action();
            items.Add(item);
        }
    }
}
