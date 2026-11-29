using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Point = System.Windows.Point;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly ScaleTransform _fitWheelZoom = new();
    private double _canvasWheelScale = 1;
    private Thickness _actualZoomPadding;

    private void ConfigureCanvasWheelZoom()
    {
        var transform = new TransformGroup();
        transform.Children.Add(_fitWheelZoom);
        transform.Children.Add(_fitPan);
        _fit.RenderTransform = transform;
    }

    internal bool ZoomCanvasAt(Point pointer, int delta)
    {
        var image = ImageScreenBounds();
        var viewport = SelectionViewport();
        if (delta == 0 || image.IsEmpty || image.Width <= 0 || image.Height <= 0 || !viewport.Contains(pointer))
            return false;

        var scale = Math.Clamp(_canvasWheelScale * Math.Pow(1.2, delta / (double)Mouse.MouseWheelDeltaForOneLine), 0.25, 8);
        if (scale == _canvasWheelScale) return true;
        ReleaseCanvasPan();
        var ratio = scale / _canvasWheelScale;
        _canvasWheelScale = scale;

        if (_actual.Visibility == Visibility.Visible)
        {
            var anchor = ToImagePixels(pointer, image);
            ApplyActualCanvasScale();
            _actual.UpdateLayout();
            var offset = ActualAnchorOffset(anchor, pointer);
            var dpi = VisualTreeHelper.GetDpi(this);
            // Reserve room for the anchor when the content crosses the scrollable edge.
            var left = Math.Max(0, -offset.X) * 2 * dpi.DpiScaleX / scale;
            var top = Math.Max(0, -offset.Y) * 2 * dpi.DpiScaleY / scale;
            var right = Math.Max(0, offset.X - _actual.ScrollableWidth) * 2 * dpi.DpiScaleX / scale;
            var bottom = Math.Max(0, offset.Y - _actual.ScrollableHeight) * 2 * dpi.DpiScaleY / scale;
            if (left + top + right + bottom > 0)
            {
                _actualZoomPadding = new Thickness(
                    _actualZoomPadding.Left + left, _actualZoomPadding.Top + top,
                    _actualZoomPadding.Right + right, _actualZoomPadding.Bottom + bottom);
                UpdateWorkspace();
                _actual.UpdateLayout();
                offset = ActualAnchorOffset(anchor, pointer);
            }
            _actual.ScrollToHorizontalOffset(Math.Clamp(offset.X, 0, _actual.ScrollableWidth));
            _actual.ScrollToVerticalOffset(Math.Clamp(offset.Y, 0, _actual.ScrollableHeight));
            _actual.UpdateLayout();
        }
        else
        {
            // Scale around the pointer and keep the same visibility limits as canvas panning.
            var origin = _fit.TranslatePoint(new Point(), _workSurface);
            var unpannedImage = new Rect(
                origin.X - _fitPan.X + (image.Left - origin.X) * ratio,
                origin.Y - _fitPan.Y + (image.Top - origin.Y) * ratio,
                image.Width * ratio,
                image.Height * ratio);
            var offset = new Point(
                _fitPan.X + (pointer.X - origin.X) * (1 - ratio),
                _fitPan.Y + (pointer.Y - origin.Y) * (1 - ratio));
            _fitWheelZoom.ScaleX = _fitWheelZoom.ScaleY = scale;
            SetFitCanvasPan(offset, unpannedImage, viewport);
        }

        DrawFrameSelection();
        return true;
    }

    internal void ResetCanvasWheelZoom()
    {
        _canvasWheelScale = 1;
        _fitWheelZoom.ScaleX = _fitWheelZoom.ScaleY = 1;
        _actualZoomPadding = default;
        if (_actual.Visibility == Visibility.Visible)
        {
            UpdateWorkspace();
            ApplyActualCanvasScale();
        }
        ResetCanvasPan();
        DrawFrameSelection();
    }

    private Point ActualAnchorOffset(Point anchor, Point pointer)
    {
        var shift = _imageFrame.TranslatePoint(anchor, _workSurface) - pointer;
        return new Point(_actual.HorizontalOffset + shift.X, _actual.VerticalOffset + shift.Y);
    }

    private void ApplyActualCanvasScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        _workspace.LayoutTransform = new ScaleTransform(_canvasWheelScale / dpi.DpiScaleX, _canvasWheelScale / dpi.DpiScaleY);
    }

    private void SetFitCanvasPan(Point offset, Rect unpannedImage, Rect viewport)
    {
        var keepWidth = Math.Min(48, Math.Min(unpannedImage.Width, viewport.Width) / 2);
        var keepHeight = Math.Min(48, Math.Min(unpannedImage.Height, viewport.Height) / 2);
        _fitPan.X = Math.Clamp(offset.X, viewport.Left + keepWidth - unpannedImage.Right,
            viewport.Right - keepWidth - unpannedImage.Left);
        _fitPan.Y = Math.Clamp(offset.Y, viewport.Top + keepHeight - unpannedImage.Bottom,
            viewport.Bottom - keepHeight - unpannedImage.Top);
    }
}
