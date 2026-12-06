using System.Windows;
using System.Windows.Input;
using AIHub.Services.VideoEditor;
using Point = System.Windows.Point;

namespace AIHub.Controls.VideoEditor;

internal sealed record VideoTimelineContext(Point Point, double Time, bool Ruler, bool TrackCorner, bool TrackHeader,
    string? TrackId, string? SubtitleRow, VideoTimelineBlock? Block);

internal sealed partial class VideoTimeline
{
    internal event Action<VideoTimelineContext>? MenuRequested;

    internal bool RequestMenuAt(Point point)
    {
        if (_pressPoint is not null || _envelopeGesture is not null || MenuRequested is not { } open) return false;
        var index = TrackIndexAt(point.Y);
        var subtitleIndex = SubtitleIndexAt(point.Y);
        var track = index < 0 ? null : Project.Tracks[index];
        var row = subtitleIndex < 0 ? null : _subtitleRows[subtitleIndex].Key;
        var block = Blocks().LastOrDefault(block => block.Bounds.Contains(point));
        if (block is not null)
        {
            if (!Selection.Contains(block.Item)) SelectItems([block.Item], block.Item);
            else
            {
                Selection.Activate(block.Item);
                SelectedTrack = block.Item.Subtitle ? null : block.RowId;
                NotifySelection();
            }
        }
        else if (point.X < Header && point.Y >= Ruler)
        {
            if (row is not null) SelectItems(_subtitleRows[subtitleIndex].Cues.Select(cue => new VideoItemId(cue.Id, true)));
            else if (track is not null) SelectTrack(track.Id);
        }
        open(new(point, Math.Clamp((point.X - Header) / Zoom, 0, Project.Duration),
            point.Y < Ruler && point.X >= Header, point.Y < Ruler && point.X < Header,
            point.Y >= Ruler && point.X < Header, track?.Id, row, block));
        return true;
    }

    internal void SelectTrack(string id)
    {
        Selection.Replace([]);
        SelectedTrack = id;
        NotifySelection();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        Focus();
        if (RequestMenuAt(e.GetPosition(this))) e.Handled = true;
        else base.OnMouseRightButtonUp(e);
    }
}
