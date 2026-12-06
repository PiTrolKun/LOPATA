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
    private sealed record EnvelopeGesture(VideoTimelineBlock Block, Point Anchor, VideoEnvelopeEdit Edit,
        double Value, VideoClipEnvelope[]? Preview);
    private readonly record struct EnvelopeGrip(VideoEnvelopeHandle Handle, Point Point);
    private EnvelopeGesture? _envelopeGesture;
    private VideoItemId? _hoveredEnvelope;
    internal event Action<VideoClipEnvelope[]>? EnvelopePreviewChanged;

    private static double FadeWidth(double value, double duration, double width) => Math.Clamp(value / duration * width, 0, width);

    private static EnvelopeGrip[] Grips(Rect bounds, VideoClipEnvelope values, double duration, bool audio)
    {
        var left = bounds.Left + FadeWidth(values.FadeIn, duration, bounds.Width);
        var right = bounds.Right - FadeWidth(values.FadeOut, duration, bounds.Width);
        var y = bounds.Top + 8;
        var inX = Math.Clamp(left, bounds.Left + 6, bounds.Right - 6);
        var outX = Math.Clamp(right, bounds.Left + 6, bounds.Right - 6);
        var level = audio ? values.Volume : values.Opacity;
        var levelY = bounds.Top + 17 + (1 - Math.Clamp(level, 0, 1)) * (bounds.Height - 24);
        return [
            new(VideoEnvelopeHandle.FadeIn, new(inX, y)),
            new(VideoEnvelopeHandle.FadeOut, new(outX, Math.Abs(outX - inX) < 14 ? y + 9 : y)),
            new(VideoEnvelopeHandle.Level, new(bounds.Left + bounds.Width / 2, levelY))
        ];
    }

    private VideoEnvelopeHandle? EnvelopeHandleAt(VideoTimelineBlock block, Point at)
    {
        if (block.Item.Subtitle || block.Bounds.Width < 52) return null;
        var owner = Project.Tracks.Single(track => track.Id == block.RowId);
        var clip = owner.Clips.Single(clip => clip.Id == block.Item.Id);
        foreach (var grip in Grips(block.Bounds, VideoClipEnvelope.Read(clip), clip.Duration, owner.Kind == "audio")
            .OrderBy(grip => (grip.Point - at).LengthSquared))
        {
            if (Math.Abs(grip.Point.X - at.X) <= 7 && Math.Abs(grip.Point.Y - at.Y) <= 6) return grip.Handle;
        }
        return null;
    }

    private bool BeginEnvelope(VideoTimelineBlock block, Point at)
    {
        if (EnvelopeHandleAt(block, at) is not { } handle || VideoClipEnvelopes.Begin(Project, block.Item.Id, handle) is not { } edit)
            return false;
        _envelopeGesture = new(block, at, edit, edit.Initial, null);
        Selection.Activate(block.Item);
        SelectedTrack = block.RowId;
        CaptureMouse();
        NotifySelection();
        return true;
    }

    private bool UpdateEnvelope(Point at)
    {
        if (_envelopeGesture is not { } gesture) return false;
        var displacement = at - gesture.Anchor;
        double value;
        if (gesture.Edit.Handle == VideoEnvelopeHandle.Level)
        {
            if (gesture.Preview is null && Math.Abs(displacement.Y) < SystemParameters.MinimumVerticalDragDistance) return true;
            value = Math.Round((gesture.Edit.Initial - displacement.Y / (gesture.Block.Bounds.Height - 24)) * 100) / 100;
        }
        else
        {
            if (gesture.Preview is null && Math.Abs(displacement.X) < SystemParameters.MinimumHorizontalDragDistance) return true;
            var outward = gesture.Edit.Handle == VideoEnvelopeHandle.FadeIn ? displacement.X : -displacement.X;
            value = Math.Round((gesture.Edit.Initial + outward / Zoom) * Project.Fps) / Project.Fps;
        }
        value = Math.Clamp(value, 0, gesture.Edit.Maximum);
        if (gesture.Preview is not null && value == gesture.Value) return true;
        var preview = gesture.Edit.At(value);
        _envelopeGesture = gesture with { Value = value, Preview = preview };
        EnvelopePreviewChanged?.Invoke(preview);
        InvalidateVisual();
        return true;
    }

    private bool FinishEnvelope(bool commit)
    {
        if (_envelopeGesture is not { } gesture) return false;
        _envelopeGesture = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (gesture.Preview is { } preview)
        {
            EnvelopePreviewChanged?.Invoke([]);
            if (commit && !preview.SequenceEqual(gesture.Edit.Original))
                EditRequested?.Invoke(project => VideoClipEnvelopes.Apply(project, preview));
        }
        InvalidateVisual();
        return true;
    }

    private void DrawEnvelope(DrawingContext dc, VideoTrack owner, VideoClip clip, Rect bounds, bool selected)
    {
        var preview = _envelopeGesture?.Preview?.FirstOrDefault(value => value.Id == clip.Id);
        var value = preview is { Id: not null } live ? live : VideoClipEnvelope.Read(clip);
        var inWidth = FadeWidth(value.FadeIn, clip.Duration, bounds.Width);
        var outWidth = FadeWidth(value.FadeOut, clip.Duration, bounds.Width);
        if (inWidth > 0) DrawRamp(dc, bounds, inWidth, incoming: true);
        if (outWidth > 0) DrawRamp(dc, bounds, outWidth, incoming: false);

        if (bounds.Width < 52 || !selected && _hoveredEnvelope != new VideoItemId(clip.Id)) return;
        foreach (var grip in Grips(bounds, value, clip.Duration, owner.Kind == "audio"))
        {
            var point = grip.Point;
            if (grip.Handle == VideoEnvelopeHandle.Level)
            {
                var line = new Pen(owner.Locked ? Brushes.SlateGray : Brushes.LightSkyBlue, .8);
                dc.DrawLine(line, new(bounds.Left + 12, point.Y), new(bounds.Right - 12, point.Y));
                dc.DrawRoundedRectangle(line.Brush, null, new Rect(point.X - 7, point.Y - 3, 14, 6), 1.5, 1.5);
            }
            else dc.DrawEllipse(owner.Locked ? Brushes.SlateGray : Brushes.Wheat, new Pen(Brushes.DarkSlateGray, .8), point, 4, 4);
        }
    }

    private static void DrawRamp(DrawingContext dc, Rect bounds, double width, bool incoming)
    {
        var bottom = bounds.Bottom - 3; var top = bounds.Top + 4;
        var edge = incoming ? bounds.Left : bounds.Right;
        var raised = incoming ? edge + width : edge - width;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(new(edge, bottom), true, true);
            path.LineTo(new(raised, top), false, false);
            path.LineTo(new(edge, top), false, false);
        }
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(110, 13, 21, 38)), null, geometry);
        dc.DrawLine(new Pen(Brushes.Wheat, 1.25), new(edge, bottom), new(raised, top));
    }

    private void DrawEnvelopeBadge(DrawingContext dc)
    {
        if (_envelopeGesture is not { Preview: not null } gesture) return;
        var level = gesture.Edit.Handle == VideoEnvelopeHandle.Level;
        var value = level
            ? gesture.Value.ToString("P0", CultureInfo.CurrentCulture)
            : string.Format(CultureInfo.CurrentCulture, MoveText("FadeLength"), gesture.Value, Math.Round(gesture.Value * Project.Fps));
        DrawTimelineBadge(dc, value, gesture.Block.Bounds.Right + 7, gesture.Block.Bounds.Top + 7,
            level ? Brushes.LightSkyBlue : Brushes.Wheat);
    }
}
