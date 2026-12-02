using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ProfessionalImages;
using Brushes = System.Windows.Media.Brushes;
using Cursor = System.Windows.Input.Cursor;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Size = System.Windows.Size;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private const double FrameHandleSize = 8;
    private const double FitCanvasMargin = 21;
    private const int ActualCanvasMargin = 36;

    [Flags]
    internal enum FrameGrip { New = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

    private sealed record FrameDrag(FrameGrip Grip, Point Start, Point ScreenStart, ProfessionalImageRegion? Previous)
    {
        public bool DidDrag { get; set; }
    }

    private readonly Canvas _workspace = new();
    private readonly Grid _workSurface = new() { Background = Brushes.Transparent, Focusable = true };
    private readonly Canvas _frameOverlay = new() { IsHitTestVisible = false, ClipToBounds = true, Visibility = Visibility.Collapsed };
    private readonly Rectangle _frameOutline = new() { Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1.5 };
    private readonly List<Rectangle> _frameHandles = [];
    private FrameDrag? _frameDrag;
    private Rect _drawnFrame = Rect.Empty;
    private bool _showCanvasMargins;

    private bool AllowsCanvasExpansion => _candidate is null && _viewVersion is null && _project?.CurrentVersion is not null;
    private bool CanSelectOutsideCanvas => !_sceneRefinement && AllowsCanvasExpansion;
    private bool CanMarkPixels => _region is { } region && _canvasImage.Source is BitmapSource bitmap &&
        region.Fits(bitmap.PixelWidth, bitmap.PixelHeight);
    private bool IsExpansionSelection => AllowsCanvasExpansion && _region is not null && !CanMarkPixels;

    private void ConfigureFrame()
    {
        _frameOverlay.Children.Add(_frameOutline);
        for (var i = 0; i < 8; i++)
        {
            var handle = new Rectangle
            {
                Width = FrameHandleSize, Height = FrameHandleSize,
                Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1.5
            };
            handle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "PanelBrush");
            _frameOverlay.Children.Add(handle);
            _frameHandles.Add(handle);
        }
        _workSurface.Children.Add(_frameOverlay);
        _workSurface.PreviewMouseLeftButtonDown += BeginRegion;
        _workSurface.PreviewMouseLeftButtonUp += EndRegion;
        _workSurface.PreviewMouseDown += CanvasMiddleClick;
        _workSurface.PreviewMouseWheel += CanvasMouseWheel;
        _workSurface.MouseMove += DragRegion;
        _workSurface.MouseLeave += (_, _) =>
        {
            _hoverLayer = null;
            DrawLayerMoveOutline();
            if (_frameDrag is null && _canvasPan is null && _layerBoxDrag is null && !HasObjectPlacementDrag) _workSurface.Cursor = null;
        };
        _workSurface.LostMouseCapture += (_, args) =>
        {
            if (!ReferenceEquals(args.OriginalSource, _workSurface)) return;
            CancelFrameDrag();
            ReleaseCanvasPan();
            ReleaseLayerDrag();
            CancelLayerBox();
            CancelObjectPlacementDrag();
            CancelCanvasStroke();
            CancelTransform();
            CancelWarp();
            if (_textDrawing) CancelTextPlacement();
        };
        _workSurface.PreviewKeyDown += CancelFrameOnEscape;
        _workSurface.LayoutUpdated += (_, _) => DrawFrameSelection();
        _actual.ScrollChanged += (_, _) => DrawFrameSelection();
    }

    private void UpdateWorkspace()
    {
        _fit.Margin = CanSelectOutsideCanvas ? new Thickness(FitCanvasMargin) : default;
        if (_canvasImage.Source is not BitmapSource bitmap)
        {
            _workspace.Width = _workspace.Height = 0;
            return;
        }
        var bounds = new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight);
        if (IsExpansionSelection && _region is { } expansion)
            bounds.Union(new Rect(expansion.X, expansion.Y, expansion.Width, expansion.Height));
        if (_actual.Visibility == Visibility.Visible)
        {
            if (CanSelectOutsideCanvas)
                bounds.Inflate(ActualCanvasMargin, ActualCanvasMargin);
            bounds = new Rect(bounds.Left - _actualZoomPadding.Left, bounds.Top - _actualZoomPadding.Top,
                bounds.Width + _actualZoomPadding.Left + _actualZoomPadding.Right,
                bounds.Height + _actualZoomPadding.Top + _actualZoomPadding.Bottom);
        }
        else if (CanSelectOutsideCanvas && _showCanvasMargins)
            bounds.Inflate(bitmap.PixelWidth, bitmap.PixelHeight);
        Canvas.SetLeft(_imageFrame, -bounds.Left);
        Canvas.SetTop(_imageFrame, -bounds.Top);
        _workspace.Width = bounds.Width;
        _workspace.Height = bounds.Height;
    }

    private Rect SelectionViewport()
    {
        if (_actual.Visibility == Visibility.Visible &&
            _actual.Template?.FindName("PART_ScrollContentPresenter", _actual) is ScrollContentPresenter viewport)
            return new Rect(viewport.TranslatePoint(new Point(), _workSurface), viewport.RenderSize);
        return new Rect(_workSurface.RenderSize);
    }

    private Rect ImageScreenBounds()
    {
        if (_canvasImage.Source is not BitmapSource || _imageFrame.RenderSize.Width <= 0 || _imageFrame.RenderSize.Height <= 0)
            return Rect.Empty;
        return new Rect(_imageFrame.TranslatePoint(new Point(), _workSurface),
            _imageFrame.TranslatePoint(new Point(_imageFrame.Width, _imageFrame.Height), _workSurface));
    }

    private Rect FrameScreenBounds(ProfessionalImageRegion region, Rect image)
    {
        var scaleX = image.Width / _imageFrame.Width;
        var scaleY = image.Height / _imageFrame.Height;
        return new Rect(image.Left + region.X * scaleX, image.Top + region.Y * scaleY, region.Width * scaleX, region.Height * scaleY);
    }

    private void DrawFrameSelection()
    {
        var image = ImageScreenBounds();
        if (LayerSelectionToolActive || ObjectPlacementIsDraft ||
            _region is not { MaskSha256: null } region ||
            image.IsEmpty || image.Width <= 0 || image.Height <= 0)
        {
            _frameOverlay.Visibility = Visibility.Collapsed;
            _drawnFrame = Rect.Empty;
            return;
        }
        var bounds = FrameScreenBounds(region, image);
        var viewport = SelectionViewport();
        if (_frameOverlay.Clip is not RectangleGeometry clip || clip.Rect != viewport)
            _frameOverlay.Clip = new RectangleGeometry(viewport);
        if (bounds == _drawnFrame) return;
        _drawnFrame = bounds;
        _frameOverlay.Visibility = Visibility.Visible;
        Canvas.SetLeft(_frameOutline, bounds.Left);
        Canvas.SetTop(_frameOutline, bounds.Top);
        _frameOutline.Width = bounds.Width;
        _frameOutline.Height = bounds.Height;
        var middleX = bounds.Left + bounds.Width / 2;
        var middleY = bounds.Top + bounds.Height / 2;
        Point[] handles =
        [
            new(bounds.Left, bounds.Top), new(middleX, bounds.Top), new(bounds.Right, bounds.Top),
            new(bounds.Right, middleY), new(bounds.Right, bounds.Bottom), new(middleX, bounds.Bottom),
            new(bounds.Left, bounds.Bottom), new(bounds.Left, middleY)
        ];
        for (var i = 0; i < handles.Length; i++)
        {
            var handle = _frameHandles[i];
            Canvas.SetLeft(handle, handles[i].X - FrameHandleSize / 2);
            Canvas.SetTop(handle, handles[i].Y - FrameHandleSize / 2);
        }
    }

    private FrameGrip FrameGripAt(Point screen, Rect image)
    {
        if (_region is not { MaskSha256: null } region) return FrameGrip.New;
        var frame = FrameScreenBounds(region, image);
        var target = frame;
        target.Inflate(FrameHandleSize, FrameHandleSize);
        if (!target.Contains(screen)) return FrameGrip.New;
        var left = Math.Abs(screen.X - frame.Left);
        var right = Math.Abs(screen.X - frame.Right);
        var top = Math.Abs(screen.Y - frame.Top);
        var bottom = Math.Abs(screen.Y - frame.Bottom);
        var grip = Math.Min(left, right) > FrameHandleSize ? FrameGrip.New : left <= right ? FrameGrip.Left : FrameGrip.Right;
        if (Math.Min(top, bottom) <= FrameHandleSize) grip |= top <= bottom ? FrameGrip.Top : FrameGrip.Bottom;
        return grip == FrameGrip.New ? FrameGrip.Move : grip;
    }

    private static Cursor GripCursor(FrameGrip grip) => grip switch
    {
        FrameGrip.Move => Cursors.SizeAll,
        FrameGrip.Left or FrameGrip.Right => Cursors.SizeWE,
        FrameGrip.Top or FrameGrip.Bottom => Cursors.SizeNS,
        (FrameGrip.Left | FrameGrip.Top) or (FrameGrip.Right | FrameGrip.Bottom) => Cursors.SizeNWSE,
        (FrameGrip.Right | FrameGrip.Top) or (FrameGrip.Left | FrameGrip.Bottom) => Cursors.SizeNESW,
        _ => Cursors.Cross
    };

    private void BeginRegion(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.IsKeyDown(Key.Space))
        {
            CancelCanvasStroke();
            CancelTransform();
            CancelWarp();
            e.Handled = BeginCanvasPan(e.GetPosition(_workSurface), temporary: true);
            return;
        }
        if (_placingText is not null)
        {
            Safe(() => e.Handled = BeginTextCanvasGesture(e.GetPosition(_workSurface), e.ClickCount));
            return;
        }
        if (TransformActive || WarpActive)
        {
            var pointer = e.GetPosition(_workSurface);
            Safe(() => e.Handled = TransformActive ? BeginTransform(pointer) : BeginWarp(pointer));
            if (!_sceneRefinement || e.Handled) return;
            SetSceneSelectionMode();
            UpdateCommands();
        }
        if (StrokeToolActive)
        {
            Safe(() => e.Handled = BeginCanvasStroke(e.GetPosition(_workSurface), e.ClickCount));
            return;
        }
        var modifiers = Keyboard.Modifiers;
        if (LayerSelectionToolActive || LayerMoveActive && modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = BeginLayerBox(e.GetPosition(_workSurface), modifiers.HasFlag(ModifierKeys.Control));
            return;
        }
        if (ObjectToolActive)
        {
            var pointer = e.GetPosition(_workSurface);
            Safe(() => e.Handled = BeginLayerDrag(pointer, modifiers.HasFlag(ModifierKeys.Control)) ||
                BeginObjectPlacementDrag(pointer));
            return;
        }
        if (PanToolActive)
        {
            e.Handled = BeginCanvasPan(e.GetPosition(_workSurface));
            return;
        }
        if (_attempt is not null || Pending is not null || _viewVersion is not null || ObjectPlacementIsDraft) return;
        var image = ImageScreenBounds();
        if (image.IsEmpty || image.Width <= 0 || image.Height <= 0) return;
        var screen = e.GetPosition(_workSurface);
        if (_frameMode == FrameMode.ObjectOnly && !image.Contains(screen)) return;
        var grip = _frameMode == FrameMode.ObjectOnly ? FrameGrip.New : FrameGripAt(screen, image);
        if (!SelectionViewport().Contains(screen) || !CanSelectOutsideCanvas && !image.Contains(screen) && grip == FrameGrip.New) return;
        if (!_workSurface.CaptureMouse()) return;
        _workSurface.Focus();
        _frameDrag = new FrameDrag(grip, ToImagePixels(screen, image), screen, _region);
        e.Handled = true;
    }

    private void DragRegion(object sender, MouseEventArgs e)
    {
        if (_canvasPan is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            DragCanvasPan(e.GetPosition(_workSurface));
            return;
        }
        if (_placingText is not null)
        {
            MoveTextCanvasGesture(e.GetPosition(_workSurface));
            return;
        }
        if (TransformActive && (_transformDrag is not null || !_sceneRefinement) && _frameDrag is null || WarpActive)
        {
            var pointer = e.GetPosition(_workSurface);
            if (TransformActive) Safe(() => DragTransform(pointer));
            else
            {
                ShowWarpPointer(pointer);
                if (_warpStroke?.FollowsPointer == true) QueueWarpStamp();
            }
            return;
        }
        if (StrokeToolActive)
        {
            var point = e.GetPosition(_workSurface);
            _workSurface.Cursor = AllowsCanvasExpansion && ImageScreenBounds().Contains(point) ? Cursors.Cross : null;
            if (e.LeftButton == MouseButtonState.Pressed ||
                _canvasStroke?.Shape == ProfessionalImageStrokeShape.PolygonLasso) ContinueCanvasStroke(point);
            return;
        }
        if (_layerBoxDrag is not null)
        {
            DragLayerBox(e.GetPosition(_workSurface));
            return;
        }
        if (LayerSelectionToolActive)
        {
            _workSurface.Cursor = CanSelectLayerBox && SelectionViewport().Contains(e.GetPosition(_workSurface)) ? Cursors.Cross : null;
            return;
        }
        if (ObjectToolActive)
        {
            var pointer = e.GetPosition(_workSurface);
            if (_canvasLayerDrag is not null && e.LeftButton == MouseButtonState.Pressed)
                Safe(() => DragLayer(pointer));
            else if (HasObjectPlacementDrag && e.LeftButton == MouseButtonState.Pressed)
                MoveObjectPlacementDrag(pointer);
            else if (LayerMoveActive && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                _workSurface.Cursor = SelectionViewport().Contains(pointer) ? Cursors.Cross : null;
            else UpdateLayerHover(pointer);
            return;
        }
        if (PanToolActive)
        {
            var pointer = e.GetPosition(_workSurface);
            _workSurface.Cursor = _canvasImage.Source is not null && SelectionViewport().Contains(pointer) ? Cursors.Hand : null;
            return;
        }
        var image = ImageScreenBounds();
        if (image.IsEmpty || image.Width <= 0 || image.Height <= 0) return;
        var screen = e.GetPosition(_workSurface);
        if (_frameDrag is { } drag && e.LeftButton == MouseButtonState.Pressed)
        {
            UpdateFrameDrag(drag, screen, image);
            return;
        }
        if (_frameMode == FrameMode.ObjectOnly)
        {
            _workSurface.Cursor = image.Contains(screen) && SelectionViewport().Contains(screen) ? Cursors.Cross : null;
            return;
        }
        var grip = FrameGripAt(screen, image);
        _workSurface.Cursor = _attempt is null && Pending is null && _viewVersion is null && SelectionViewport().Contains(screen) &&
            (CanSelectOutsideCanvas || image.Contains(screen) || grip != FrameGrip.New) ? GripCursor(grip) : null;
    }

    private Point ToImagePixels(Point point, Rect image) => new(
        (point.X - image.Left) * _imageFrame.Width / image.Width,
        (point.Y - image.Top) * _imageFrame.Height / image.Height);

    private void UpdateFrameDrag(FrameDrag drag, Point screen, Rect image)
    {
        drag.DidDrag |= Math.Abs(screen.X - drag.ScreenStart.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(screen.Y - drag.ScreenStart.Y) >= SystemParameters.MinimumVerticalDragDistance;
        if (!drag.DidDrag || _frameMode == FrameMode.ObjectOnly) return;
        if (drag.Previous is { MaskSha256: not null } && _region == drag.Previous)
            DrawRegions();
        var viewport = SelectionViewport();
        if (viewport.IsEmpty) return;
        var current = ToImagePixels(new Point(Math.Clamp(screen.X, viewport.Left, viewport.Right),
            Math.Clamp(screen.Y, viewport.Top, viewport.Bottom)), image);
        var region = ChangeFrame(drag.Previous, drag.Grip, drag.Start, current,
            CanSelectOutsideCanvas ? null : new Size(_imageFrame.Width, _imageFrame.Height));
        if (_region == region) return;
        _region = region;
        DrawFrameSelection();
        UpdateCanvasAction();
    }

    internal static ProfessionalImageRegion? ChangeFrame(ProfessionalImageRegion? original, FrameGrip grip,
        Point start, Point end, Size? limit)
    {
        if (grip == FrameGrip.New || original is null)
        {
            if (limit is { } canvas)
            {
                start = ClipPoint(start, canvas);
                end = ClipPoint(end, canvas);
            }
            return QuantizeFrame(new Rect(start, end));
        }
        var left = (double)original.X;
        var top = (double)original.Y;
        var right = left + original.Width;
        var bottom = top + original.Height;
        var dx = Math.Round(end.X - start.X);
        var dy = Math.Round(end.Y - start.Y);
        if (grip == FrameGrip.Move)
        {
            if (limit is { } canvas)
            {
                dx = Math.Clamp(dx, -left, canvas.Width - right);
                dy = Math.Clamp(dy, -top, canvas.Height - bottom);
            }
            return QuantizeFrame(new Rect(left + dx, top + dy, original.Width, original.Height));
        }
        if (grip.HasFlag(FrameGrip.Left)) left = Math.Min(left + dx, right - 1);
        if (grip.HasFlag(FrameGrip.Right)) right = Math.Max(right + dx, left + 1);
        if (grip.HasFlag(FrameGrip.Top)) top = Math.Min(top + dy, bottom - 1);
        if (grip.HasFlag(FrameGrip.Bottom)) bottom = Math.Max(bottom + dy, top + 1);
        if (limit is { } extent)
        {
            left = Math.Max(0, left);
            top = Math.Max(0, top);
            right = Math.Min(extent.Width, right);
            bottom = Math.Min(extent.Height, bottom);
        }
        return QuantizeFrame(new Rect(new Point(left, top), new Point(right, bottom)));
    }

    private static Point ClipPoint(Point point, Size size) =>
        new(Math.Clamp(point.X, 0, size.Width), Math.Clamp(point.Y, 0, size.Height));

    private static ProfessionalImageRegion? QuantizeFrame(Rect bounds)
    {
        const int maximumCoordinate = int.MaxValue / 2;
        static int Coordinate(double value) => (int)Math.Clamp(value, -maximumCoordinate, maximumCoordinate);
        var left = Coordinate(Math.Floor(bounds.Left));
        var top = Coordinate(Math.Floor(bounds.Top));
        var right = Coordinate(Math.Ceiling(bounds.Right));
        var bottom = Coordinate(Math.Ceiling(bounds.Bottom));
        return right > left && bottom > top ? new(left, top, right - left, bottom - top) : null;
    }

    private void EndRegion(object sender, MouseButtonEventArgs e)
    {
        if (_textDrawing)
        {
            Safe(() => EndTextPath(e.GetPosition(_workSurface)));
            e.Handled = true;
            return;
        }
        if (_transformDrag is not null || _warpStroke is not null)
        {
            if (_transformDrag is not null)
            {
                var pointer = e.GetPosition(_workSurface);
                RunUiAsync(() => FinishTransform(pointer));
            }
            else
            {
                var pointer = e.GetPosition(_workSurface);
                RunUiAsync(() => FinishWarpAsync(pointer));
            }
            e.Handled = true;
            return;
        }
        if (_layerBoxDrag is not null)
        {
            Safe(() => EndLayerBox(e.GetPosition(_workSurface)));
            e.Handled = true;
            return;
        }
        if (_canvasLayerDrag is not null)
        {
            var pointer = e.GetPosition(_workSurface);
            RunUiAsync(() => EndLayerDrag(pointer));
            e.Handled = true;
            return;
        }
        if (_canvasStroke is not null)
        {
            if (_canvasStroke.Shape != ProfessionalImageStrokeShape.PolygonLasso)
                Safe(() => EndCanvasStroke(e.GetPosition(_workSurface)));
            e.Handled = true;
            return;
        }
        if (HasObjectPlacementDrag)
        {
            EndObjectPlacementDrag(e.GetPosition(_workSurface));
            e.Handled = true;
            return;
        }
        if (_canvasPan is not null)
        {
            DragCanvasPan(e.GetPosition(_workSurface));
            ReleaseCanvasPan();
            e.Handled = true;
            return;
        }
        if (_frameDrag is not { } drag) return;
        var image = ImageScreenBounds();
        var screen = e.GetPosition(_workSurface);
        if (!image.IsEmpty && image.Width > 0 && image.Height > 0)
            UpdateFrameDrag(drag, screen, image);
        ReleaseFrameDrag();
        e.Handled = true;
        if (_frameMode == FrameMode.ObjectOnly && drag.DidDrag) return;
        if (_sceneRefinement && !drag.DidDrag && image.Contains(screen))
        {
            var selected = false;
            Safe(() => selected = SelectSceneObjectAt(screen));
            if (selected) return;
        }
        var objectClick = _frameMode != FrameMode.FrameOnly && !drag.DidDrag && drag.Grip == FrameGrip.New && image.Contains(screen);
        if (drag.DidDrag)
        {
            ResetSelectionWheelState();
            ClearObjectPlacement();
            ClearObjectSelection();
            if (CreatingTool && AllowsCanvasExpansion) SelectCanvasTool(EditTask.Manual);
        }
        else if (drag.Grip == FrameGrip.New) ClearSelection();
        DrawRegions();
        UpdateCommands();
        if (objectClick)
        {
            var point = ToImagePixels(screen, image);
            if (point.X >= 0 && point.Y >= 0 && point.X < _imageFrame.Width && point.Y < _imageFrame.Height)
                RunUiAsync(() => SelectObjectAsync((int)point.X, (int)point.Y));
        }
    }

    private void ReleaseFrameDrag()
    {
        _frameDrag = null;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
    }

    private void CancelFrameDrag()
    {
        if (_frameDrag is not { } drag) return;
        _region = drag.Previous;
        ReleaseFrameDrag();
        DrawRegions();
        UpdateCommands();
    }

    private void CancelFrameOnEscape(object sender, KeyEventArgs e)
    {
        if (_placingText is not null && e.Key == Key.Escape)
        {
            CancelTextPlacement();
            UpdateCommands();
            e.Handled = true;
            return;
        }
        if (_placingText == TextMode.Contour && e.Key == Key.Enter && !_textDrawing)
        {
            Safe(OpenTextPathDialog);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && _canvasStroke is { Shape: ProfessionalImageStrokeShape.PolygonLasso } polygon)
        {
            if (polygon.Points.Count >= 3) Safe(CommitCanvasStroke);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control &&
            _attempt is null && Pending is null && _region is not null)
        {
            ClearSelection();
            DrawRegions();
            UpdateCommands();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape || _frameDrag is null && _canvasPan is null && _layerBoxDrag is null &&
            !HasObjectPlacementDrag && _canvasLayerDrag is null && _canvasStroke is null &&
            _transformDrag is null && _warpStroke is null) return;
        CancelMouseToolGesture();
        e.Handled = true;
    }
}
