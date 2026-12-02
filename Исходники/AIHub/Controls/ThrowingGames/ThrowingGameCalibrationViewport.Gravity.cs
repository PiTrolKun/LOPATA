using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationViewport
{
    private static readonly Brush GravityPanel = FrozenBrush(Color.FromArgb(232, 19, 27, 42));
    private static readonly Pen GravityBorder = FrozenPen(Color.FromRgb(70, 85, 107), 1);
    private static readonly Brush GravityColor = FrozenBrush(Color.FromRgb(255, 211, 123));
    private static readonly Pen GravityLine = FrozenPen(Color.FromRgb(255, 211, 123), 2);
    private static readonly Brush GravityTextColor = FrozenBrush(Color.FromRgb(245, 247, 251));
    private static readonly Brush GravityDetailColor = FrozenBrush(Color.FromRgb(183, 194, 212));
    private static readonly Typeface GravityTypeface = new("Segoe UI");

    private (string Label, string IntoFrame, string TowardViewer, string FreeFall) _gravityLabels = ("", "", "", "");
    private GravityText? _gravityText;

    internal void SetGravityLabels(string label, string intoFrame, string towardViewer, string freeFall)
    {
        var labels = (label, intoFrame, towardViewer, freeFall);
        if (_gravityLabels == labels) return;
        _gravityLabels = labels;
        _gravityText = null;
        _trialOverlay.InvalidateVisual();
    }

    private void DrawGravity(DrawingContext drawing, Rect bounds, ThrowingGameCalibrationTrialSurface surface)
    {
        if (_gravityLabels.Label.Length == 0) return;
        var gravity = -TrialUp(surface);
        var xScale = bounds.Width / surface.SpanX;
        var vScale = bounds.Height / surface.SpanV;
        var worldScale = Math.Min(xScale, vScale);
        if (!(worldScale > 0) || !double.IsFinite(worldScale)) return;

        var elevation = _sceneCamera.Transform(new Vector3D(0, gravity.Y, 0));
        var projected = surface.IsSide
            ? new Vector(gravity.X * xScale, -gravity.Y * vScale)
            : new Vector(gravity.X * xScale + elevation.X * worldScale,
                gravity.Z * vScale - elevation.Y * worldScale);
        var depthOnly = !surface.IsSide && projected.Length / worldScale < .025;
        var towardViewer = elevation.Z > 0;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_gravityText is not { } text || text.Dpi != dpi)
        {
            text = new GravityText(dpi, GravityCaption(_gravityLabels.Label, 13, GravityTextColor, dpi),
                GravityCaption(_gravityLabels.IntoFrame, 11, GravityDetailColor, dpi),
                GravityCaption(_gravityLabels.TowardViewer, 11, GravityDetailColor, dpi),
                GravityCaption(_gravityLabels.FreeFall, 11, GravityDetailColor, dpi));
            _gravityText = text;
        }
        var detail = depthOnly ? towardViewer ? text.TowardViewer : text.IntoFrame : text.FreeFall;

        const double outerMargin = 10;
        const double textX = 42;
        var width = textX + Math.Max(text.Label.Width, detail.Width) + 10;
        var height = Math.Max(38, text.Label.Height + detail.Height + 12);
        if (RenderSize.Width < width + 2 * outerMargin || RenderSize.Height < height + 2 * outerMargin) return;
        var rightOutside = bounds.Right + outerMargin;
        var x = rightOutside + width + outerMargin <= RenderSize.Width
            ? rightOutside : Math.Clamp(bounds.Right - width - outerMargin, outerMargin, RenderSize.Width - width - outerMargin);
        var y = Math.Clamp(bounds.Top + outerMargin, outerMargin, RenderSize.Height - height - outerMargin);
        var panel = new Rect(x, y, width, height);
        drawing.DrawRoundedRectangle(GravityPanel, GravityBorder, panel, 6, 6);

        var center = new Point(x + 21, y + height / 2);
        if (depthOnly) DrawGravityDepth(drawing, center, towardViewer);
        else DrawGravityArrow(drawing, center, projected);
        var textY = y + (height - text.Label.Height - detail.Height) / 2;
        drawing.DrawText(text.Label, new Point(x + textX, textY));
        drawing.DrawText(detail, new Point(x + textX, textY + text.Label.Height));
    }

    private static void DrawGravityArrow(DrawingContext drawing, Point center, Vector direction)
    {
        direction.Normalize();
        var tip = center + 11 * direction;
        var head = tip - 6 * direction;
        var side = 4 * new Vector(-direction.Y, direction.X);
        drawing.DrawLine(GravityLine, center - 11 * direction, tip);
        drawing.DrawLine(GravityLine, tip, head + side);
        drawing.DrawLine(GravityLine, tip, head - side);
    }

    private static void DrawGravityDepth(DrawingContext drawing, Point center, bool towardViewer)
    {
        drawing.DrawEllipse(null, GravityLine, center, 8, 8);
        if (towardViewer)
        {
            drawing.DrawEllipse(GravityColor, null, center, 2.2, 2.2);
            return;
        }
        var diagonal = new Vector(2.7, 2.7);
        var opposite = new Vector(-diagonal.X, diagonal.Y);
        drawing.DrawLine(GravityLine, center - diagonal, center + diagonal);
        drawing.DrawLine(GravityLine, center - opposite, center + opposite);
    }

    private static FormattedText GravityCaption(string label, double size, Brush color, double dpi) =>
        new(label, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight, GravityTypeface, size, color, dpi);

    private sealed record GravityText(double Dpi, FormattedText Label, FormattedText IntoFrame, FormattedText TowardViewer,
        FormattedText FreeFall);
}
