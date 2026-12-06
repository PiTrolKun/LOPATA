using System.Globalization;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoTimeline
{
    internal double? FrameCut { get; set; }

    internal void RevealPlayhead()
    {
        if (_viewport is not { ViewportWidth: > 0 } scroll) return;
        var x = Header + Position * Zoom;
        if (x < scroll.HorizontalOffset || x > scroll.HorizontalOffset + scroll.ViewportWidth)
            scroll.ScrollToHorizontalOffset(Math.Max(0, x - scroll.ViewportWidth / 2));
    }

    private void DrawFrameCut(DrawingContext dc)
    {
        if (FrameCut is not { } edge || _pressPoint is not null || _envelopeGesture is not null) return;
        var x = Header + edge * Zoom;
        // Keep the playhead visible when it lands on the cut.
        var line = new Pen(Brushes.Wheat, 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(line, new(x + 2, Ruler), new(x + 2, ActualHeight));
        var time = TimeSpan.FromMilliseconds(Math.Round(edge * 1000)).ToString(@"hh\:mm\:ss\.fff");
        DrawTimelineBadge(dc, string.Format(CultureInfo.CurrentCulture, MoveText("FrameCutTime"), time), x + 24, Ruler + 15, Brushes.Wheat);
    }
}
