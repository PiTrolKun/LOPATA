using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AIHub.Services.VideoEditor;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoTimeline
{
    private sealed record MovePreview(string? TargetId, bool Create, VideoTrackMovePlan Plan, double RowY);
    private sealed record NewMoveRow(string SourceId, string Kind, int InsertAt, double Y);
    private MovePreview? _movePreview;
    private NewMoveRow[] _newMoveRows = [];
    internal Func<string, string> MoveText { get; set; } = key => key;
    internal event Action<NarrationSegment>? SubtitleTrackMoved;

    private double TrackY(int index) => Ruler + (index + _newMoveRows.Count(row => row.InsertAt <= index)) * Row;
    private double SubtitleY(int index) => TrackY(Project.Tracks.Count + index);
    private void FitRows() => Height = SubtitleY(Math.Max(1, _subtitleRows.Length)) + 30;

    private void ResetTrackMove()
    {
        _movePreview = null;
        if (_newMoveRows.Length == 0) return;
        _newMoveRows = [];
        FitRows();
    }

    private void PreviewTrackMove(Point at, Point down, VideoTimelineBlock hit)
    {
        var movement = at - down;
        _delta = 0;
        if (_dragging.Count != 0 && Math.Abs(movement.X) >= SystemParameters.MinimumHorizontalDragDistance)
        {
            var targetTime = hit.Start + Math.Round(movement.X / Zoom * Project.Fps) / Project.Fps;
            var blocks = Blocks();
            if (Snap)
            {
                var nearest = blocks.Where(block => !_dragging.Contains(block.Item))
                    .SelectMany(block => new[] { block.Start, block.End }).Append(Position)
                    .MinBy(time => Math.Abs(time - targetTime));
                if (Math.Abs(nearest - targetTime) * Zoom < 9) targetTime = nearest;
            }
            _delta = Math.Max(targetTime - hit.Start, -blocks.Where(block => _dragging.Contains(block.Item)).Min(block => block.Start));
        }

        var rowY = hit.Bounds.Top - 4;
        string? targetId = null;
        var create = false;
        string? error = null;
        if (at.X < Header || at.Y < 0 || at.Y >= Math.Max(Height, ActualHeight))
        {
            error = "MoveIncompatible";
        }
        else if (Math.Abs(movement.Y) >= SystemParameters.MinimumVerticalDragDistance)
        {
            var virtualRow = _newMoveRows.FirstOrDefault(row => at.Y >= row.Y && at.Y < row.Y + Row);
            if (virtualRow is not null)
            {
                rowY = virtualRow.Y;
                create = true;
            }
            else if (hit.Item.Subtitle)
            {
                var source = Project.Narration.Single(cue => cue.Id == hit.Item.Id);
                var target = SubtitleIndexAt(at.Y);
                if (target >= 0 && _subtitleRows[target].Cues[0].Language == source.Language)
                {
                    rowY = SubtitleY(target);
                    targetId = _subtitleRows[target].Key;
                }
                else create = true;
            }
            else
            {
                var source = Project.Tracks.Single(track => track.Id == hit.RowId);
                var boundary = TrackY(VideoTrackMoves.InsertionIndex(Project.Tracks, source.Kind));
                var target = TrackIndexAt(at.Y);
                create = target < 0 || Project.Tracks[target].Kind != source.Kind ||
                    _newMoveRows.Length == 0 && Math.Abs(at.Y - boundary) <= 8 && Project.Tracks[target].Id == source.Id;
                rowY = create ? boundary : TrackY(target);
                if (!create) targetId = Project.Tracks[target].Id;
            }
        }
        var plan = error is not null ? new VideoTrackMovePlan([], error) : VideoTrackMoves.Plan(Project, Selection.Items, hit.Item, targetId, create);
        if (!plan.CreatesTracks && _newMoveRows.Length != 0)
        {
            ResetTrackMove();
            if (targetId is not null)
                rowY = hit.Item.Subtitle ? SubtitleY(Array.FindIndex(_subtitleRows, row => row.Key == targetId)) :
                    TrackY(Project.Tracks.FindIndex(track => track.Id == targetId));
        }
        _movePreview = new(targetId, create, plan, rowY);
        if (!plan.CreatesTracks || _newMoveRows.Length != 0) return;

        var rows = plan.Transfers.Select(transfer =>
            {
                var kind = transfer.Subtitle ? "subtitle" : Project.Tracks.Single(track => track.Id == transfer.SourceId).Kind;
                var index = transfer.Subtitle ? Project.Tracks.Count + Math.Max(1, _subtitleRows.Length) : VideoTrackMoves.InsertionIndex(Project.Tracks, kind);
                return (transfer.SourceId, Kind: kind, At: index);
            })
            .OrderBy(row => row.At).ToArray();
        _newMoveRows = rows.Select((row, shift) => new NewMoveRow(row.SourceId, row.Kind, row.At, Ruler + (row.At + shift) * Row)).ToArray();
        FitRows();
    }

    private int TrackIndexAt(double y) => Enumerable.Range(0, Project.Tracks.Count)
        .FirstOrDefault(index => y >= TrackY(index) && y < TrackY(index) + Row, -1);

    private int SubtitleIndexAt(double y) => Enumerable.Range(0, _subtitleRows.Length)
        .FirstOrDefault(index => y >= SubtitleY(index) && y < SubtitleY(index) + Row, -1);

    private void ApplyTrackMove(VideoItemId anchor, IReadOnlyCollection<VideoItemId> items, double delta, MovePreview? preview)
    {
        if (preview is null || preview.Plan.Error is not null ||
            Math.Abs(delta) <= .0001 && preview.Plan.Transfers.Length == 0) return;
        EditRequested?.Invoke(project =>
        {
            SelectedTrack = VideoTrackMoves.Apply(project, items, anchor, delta, preview.TargetId, preview.Create,
                kind => MoveText(kind == "subtitle" ? "SubtitleTrack" : kind == "video" ? "VideoTrack" : "AudioTrack"));
            if (anchor.Subtitle && preview.Plan.Transfers.Length > 0)
                SubtitleTrackMoved?.Invoke(project.Narration.Single(cue => cue.Id == anchor.Id));
        });
    }

    internal void MoveToNewTrack()
    {
        if (Selection.Primary is not { } anchor) return;
        var items = Selection.Items.ToArray();
        ApplyTrackMove(anchor, items, 0, new(null, true, VideoTrackMoves.Plan(Project, items, anchor, null, true), Ruler));
    }

    internal void MoveToAdjacentTrack(int direction)
    {
        if (Selection.Primary is not { Subtitle: false } anchor) return;
        var owner = Project.Tracks.FirstOrDefault(track => track.Clips.Any(clip => clip.Id == anchor.Id));
        if (owner is null) return;
        var tracks = Project.Tracks.Where(track => track.Kind == owner.Kind).ToList();
        var index = tracks.IndexOf(owner) + direction;
        if (index < 0 || index >= tracks.Count) return;
        var target = tracks[index].Id;
        var items = Selection.Items.ToArray();
        ApplyTrackMove(anchor, items, 0, new(target, false, VideoTrackMoves.Plan(Project, items, anchor, target, false), TrackY(Project.Tracks.IndexOf(owner))));
    }

    private bool DimMovingClip(VideoItemId item, string rowId) => _movePreview is { Plan.Error: null } &&
        _dragging.Contains(item) && (Math.Abs(_delta) > .0001 ||
            _movePreview.Plan.Transfers.Any(transfer => transfer.Subtitle == item.Subtitle && transfer.SourceId == rowId));

    private void DrawTrackMove(DrawingContext dc)
    {
        if (_movePreview is not { } preview || _pressedBlock is not { } pressed) return;
        var gold = Brushes.Wheat;
        var ghost = new SolidColorBrush(Color.FromArgb(78, 196, 146, 70));
        var outline = new Pen(gold, 1) { DashStyle = DashStyles.Dash };
        foreach (var row in _newMoveRows)
        {
            dc.DrawRectangle(ghost, outline, new Rect(0, row.Y, Math.Max(0, ActualWidth), Row - 1));
            Text(dc, MoveText(row.Kind == "subtitle" ? "MoveNewSubtitle" : row.Kind == "video" ? "MoveNewVideo" : "MoveNewAudio"), 8, row.Y + 9, 11, gold);
        }

        if (preview.Plan.Error is { } error)
        {
            var top = Math.Max(Ruler, preview.RowY);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(62, 175, 51, 61)), new Pen(Brushes.LightCoral, 1),
                new Rect(0, top, Math.Max(0, ActualWidth), Row - 2));
            DrawTimelineBadge(dc, MoveText(error), pressed.Bounds.Left + 7, top + 32, Brushes.LightCoral);
            return;
        }

        var transfers = preview.Plan.Transfers.ToDictionary(transfer => transfer.SourceId);
        foreach (var block in Blocks().Where(block => _dragging.Contains(block.Item)))
        {
            var y = block.Item.Subtitle ? SubtitleY(Array.FindIndex(_subtitleRows, row => row.Key == block.RowId)) :
                TrackY(Project.Tracks.FindIndex(track => track.Id == block.RowId));
            var relocated = transfers.TryGetValue(block.RowId, out var transfer) && transfer.Subtitle == block.Item.Subtitle;
            if (relocated)
                y = transfer!.TargetId is { } target
                    ? transfer.Subtitle ? SubtitleY(Array.FindIndex(_subtitleRows, row => row.Key == target)) :
                        TrackY(Project.Tracks.FindIndex(track => track.Id == target))
                    : _newMoveRows.Single(row => row.SourceId == block.RowId).Y;
            if (!relocated && Math.Abs(_delta) <= .0001) continue;

            var x = block.Bounds.Left + _delta * Zoom;
            var rect = new Rect(x, y + 4, block.Bounds.Width, Row - 8);
            dc.DrawRoundedRectangle(ghost, outline, rect, 3, 3);
            if (block.Item.Subtitle)
            {
                var cue = Project.Narration.Single(n => n.Id == block.Item.Id);
                SeriesLabel(dc, VideoSeries.Label(Project, cue, SeriesText), cue.SeriesNumbers, x + 5, y + 7, rect.Width - 9);
            }
            else
            {
                var track = Project.Tracks.First(track => track.Id == block.RowId);
                var clip = track.Clips.Single(clip => clip.Id == block.Item.Id);
                SeriesLabel(dc, VideoSeries.Label(Project, track, clip, SeriesText), clip.SeriesNumbers, x + 5, y + 7, rect.Width - 9);
            }
            if (block.Item == pressed.Item)
            {
                dc.DrawLine(outline, new(x, Ruler), new(x, ActualHeight));
                var time = TimeSpan.FromSeconds(Math.Max(0, block.Start + _delta)).ToString(@"hh\:mm\:ss\.fff", CultureInfo.CurrentCulture);
                DrawTimelineBadge(dc, time, x + 5, y + 33, gold);
            }
        }
        if (_newMoveRows.Length == 0 && !pressed.Item.Subtitle &&
            Project.Tracks.FirstOrDefault(track => track.Id == pressed.RowId) is { } source)
        {
            var boundary = TrackY(VideoTrackMoves.InsertionIndex(Project.Tracks, source.Kind));
            dc.DrawLine(outline, new(0, boundary), new(ActualWidth, boundary));
        }
    }

    private void DrawTimelineBadge(DrawingContext dc, string label, double x, double y, System.Windows.Media.Brush accent)
    {
        var text = new FormattedText(label, CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 11, accent, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        x = Math.Max(1, Math.Min(x, ActualWidth - text.Width - 14));
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(37, 31, 30)), new Pen(accent, .6),
            new Rect(x, y, text.Width + 12, 21), 3, 3);
        dc.DrawText(text, new(x + 6, y + 3));
    }
}
