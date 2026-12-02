using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services.ProfessionalImages;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private sealed record TransformDrag(Point Start, FrameGrip Grip, bool Rotate, ProfessionalImageLayerPixels[] Layers,
        ObjectPlacementDraft? Flat, ProfessionalImageRegion Initial, ProfessionalImageRegion Target, double Angle);

    private static readonly FrameGrip[] TransformGrips = [
        FrameGrip.Left | FrameGrip.Top, FrameGrip.Top, FrameGrip.Top | FrameGrip.Right, FrameGrip.Right,
        FrameGrip.Right | FrameGrip.Bottom, FrameGrip.Bottom, FrameGrip.Bottom | FrameGrip.Left, FrameGrip.Left
    ];
    private readonly RadioButton _transformTool = new(), _warpTool = new();
    private readonly Canvas _transformOverlay = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed, ClipToBounds = true };
    private readonly List<Rectangle> _transformHandles = [];
    private readonly System.Windows.Shapes.Polygon _transformBorder = new() { StrokeThickness = 1 };
    private readonly System.Windows.Shapes.Ellipse _rotationHandle = new() { Width = 12, Height = 12, StrokeThickness = 1.5 };
    private TransformDrag? _transformDrag;
    private (Rect Frame, double Angle, Rect Viewport)? _lastTransformOutline;
    private long _lastGeometryPreview;

    private bool TransformActive => _transformTool.IsChecked == true;
    private bool WarpActive => _warpTool.IsChecked == true;
    private bool CanEditGeometry => AllowsCanvasExpansion && _attempt is null && Pending is null && _canvasImage.Source is not null;
    private string? SelectedCanvasLayer => (_layerList.SelectedItem as LayerRow)?.Layer.Id;

    private void ConfigureGeometryOverlays()
    {
        _transformBorder.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        _rotationHandle.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        _rotationHandle.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "PanelBrush");
        AutomationProperties.SetAutomationId(_rotationHandle, "ProfessionalImage.RotateHandle");
        _transformOverlay.Children.Add(_transformBorder);
        for (var i = 0; i < TransformGrips.Length; i++)
        {
            var handle = new Rectangle { Width = 8, Height = 8, StrokeThickness = 1 };
            handle.SetResourceReference(Rectangle.StrokeProperty, "AccentBrush");
            handle.SetResourceReference(Rectangle.FillProperty, "PanelBrush");
            _transformHandles.Add(handle);
            _transformOverlay.Children.Add(handle);
        }
        _transformOverlay.Children.Add(_rotationHandle);
        AutomationProperties.SetAutomationId(_transformOverlay, "ProfessionalImage.TransformHandles");
        _workSurface.Children.Add(_transformOverlay);
        _workSurface.LayoutUpdated += (_, _) => DrawTransformHandles();
        _layerList.SelectionChanged += (_, _) => DrawTransformHandles();
        ConfigureWarpOverlay();
    }

    private ProfessionalImageLayerPixels[] TransformSelection()
    {
        if (ObjectPlacementIsDraft || _layerMovement is not { } movement) return [];
        var selected = movement.SelectedLayers(SelectedLayerIds(), includeWhole: _sceneRefinement || !CanPlaceObject);
        if (_sceneRefinement) return selected.Where(IsSceneObjectLayer).ToArray();
        if (selected.Length > 0 || CanPlaceObject) return selected;
        return (movement.DefaultTarget ?? movement.FirstVisible) is { } fallback
            ? movement.SelectedLayers(movement.CanvasTargets([fallback.Layer.Id]), includeWhole: true) : [];
    }

    private (ProfessionalImageRegion Bounds, double Angle)? TransformPose()
    {
        if (_transformDrag is { } drag) return (drag.Target, drag.Angle);
        if (ObjectPlacementIsDraft && _objectPlacement is { } pending) return (pending.Target, pending.Angle);
        if (ProfessionalImageLayerMovement.Enclose(TransformSelection()) is { } bounds) return (bounds, 0);
        return !_sceneRefinement && CanPlaceObject && (_objectPlacement?.Target ?? _region) is { } area ? (area, 0) : null;
    }

    private void DrawTransformHandles()
    {
        var image = ImageScreenBounds();
        if (!TransformActive || !CanEditGeometry || image.IsEmpty || TransformPose() is not { } pose)
        {
            _transformOverlay.Visibility = Visibility.Collapsed;
            _lastTransformOutline = null;
            return;
        }
        var frame = FrameScreenBounds(pose.Bounds, image);
        var viewport = SelectionViewport();
        if (_lastTransformOutline == (frame, pose.Angle, viewport)) return;
        _lastTransformOutline = (frame, pose.Angle, viewport);
        var (points, rotation) = TransformHandlePoints(frame, pose.Angle, viewport);
        _transformOverlay.Clip = new RectangleGeometry(viewport);
        _transformOverlay.Visibility = Visibility.Visible;
        _transformBorder.Points = new PointCollection([points[0], points[2], points[4], points[6]]);
        for (var index = 0; index < points.Length; index++) PlaceHandle(_transformHandles[index], points[index]);
        PlaceHandle(_rotationHandle, rotation);
    }

    private static (Point[] Handles, Point Rotation) TransformHandlePoints(Rect rect, double angle, Rect viewport)
    {
        var centerX = rect.Left + rect.Width / 2;
        var centerY = rect.Top + rect.Height / 2;
        var rotation = new RotateTransform(angle, centerX, centerY);
        Point[] points = [rect.TopLeft, new(centerX, rect.Top), rect.TopRight, new(rect.Right, centerY),
            rect.BottomRight, new(centerX, rect.Bottom), rect.BottomLeft, new(rect.Left, centerY)];
        var grip = rotation.Transform(new Point(centerX, rect.Top - 23));
        if (!viewport.Contains(grip)) grip = rotation.Transform(new Point(centerX, rect.Bottom + 23));
        if (!viewport.Contains(grip)) grip = rotation.Transform(new Point(centerX, rect.Top + Math.Min(18, rect.Height / 2)));
        if (viewport.Width > 2 && viewport.Height > 2) grip = new(Math.Clamp(grip.X, viewport.Left + 1, viewport.Right),
            Math.Clamp(grip.Y, viewport.Top + 1, viewport.Bottom));
        return (points.Select(rotation.Transform).ToArray(), grip);
    }

    private static void PlaceHandle(FrameworkElement item, Point center)
    {
        Canvas.SetLeft(item, center.X - item.Width / 2);
        Canvas.SetTop(item, center.Y - item.Height / 2);
    }

    private bool BeginTransform(Point pointer)
    {
        var image = ImageScreenBounds();
        var viewport = SelectionViewport();
        if (!CanEditGeometry || image.IsEmpty || !viewport.Contains(pointer)) return false;
        var grip = FrameGrip.Move;
        var rotate = false;
        if (TransformPose() is { } pose)
        {
            var (points, rotation) = TransformHandlePoints(FrameScreenBounds(pose.Bounds, image), pose.Angle, viewport);
            rotate = (pointer - rotation).Length <= 8;
            var index = Array.FindIndex(points, point => (point - pointer).Length <= 7);
            if (!rotate && index >= 0) grip = TransformGrips[index];
        }
        var point = ToImagePixels(pointer, image);
        var onHandle = rotate || grip != FrameGrip.Move;
        var movement = _layerMovement;
        var visible = TransformSelection();
        var layers = Array.Empty<ProfessionalImageLayerPixels>();
        ProfessionalImageRegion? initial = null;
        var flat = default(ObjectPlacementDraft);
        var hit = onHandle || ObjectPlacementIsDraft ? null : LayerUnder(pointer, includeWhole: _sceneRefinement,
            preferSelected: !_sceneRefinement);
        if (_sceneRefinement && hit is not null && !IsSceneObjectLayer(hit)) hit = null;
        if (movement is not null && hit is not null)
        {
            if (_sceneRefinement && _region is not null)
            {
                ClearSelection();
                DrawRegions();
            }
            var target = movement.CanvasTarget(hit.Layer.Id);
            if (_sceneRefinement) visible = [hit];
            else if (!visible.Any(layer => movement.CanvasTarget(layer.Layer.Id) == target))
                visible = movement.SelectedLayers(movement.CanvasTargets([target]), includeWhole: true);
        }
        if (movement is not null && _project is { } project &&
            ProfessionalImageLayerMovement.Enclose(visible) is { } bounds &&
            (onHandle || hit is not null || !_sceneRefinement && !CanPlaceObject && FrameScreenBounds(bounds, image).Contains(pointer)))
        {
            initial = bounds;
            layers = _sceneRefinement ? visible.Select(ProfessionalImageLayerMovement.Trim).ToArray()
                : _store.ReadGeometryLayers(project, movement, visible);
            if (_sceneRefinement) SelectLayerRows(visible.Select(layer => layer.Layer.Id));
            else SelectCanvasLayers(movement.CanvasTargets(visible.Select(layer => layer.Layer.Id)));
        }
        else if (!_sceneRefinement && (onHandle || TransformPose() is { } area && ContainsTransformedFrame(area.Bounds, area.Angle, image, pointer)) &&
                 TryPrepareObjectPlacement())
        {
            flat = _objectPlacement;
            initial = flat?.Target;
        }
        if (initial is null || !_workSurface.CaptureMouse()) return false;
        _transformDrag = new(point, grip, rotate, layers, flat, initial, initial, flat?.Angle ?? 0);
        _lastGeometryPreview = 0;
        _workSurface.Focus();
        DrawTransformHandles();
        return true;
    }

    private bool ContainsTransformedFrame(ProfessionalImageRegion bounds, double angle, Rect image, Point pointer)
    {
        var box = FrameScreenBounds(bounds, image);
        var centerX = box.Left + box.Width / 2;
        var centerY = box.Top + box.Height / 2;
        return box.Contains(new RotateTransform(-angle, centerX, centerY).Transform(pointer));
    }

    private void DragTransform(Point pointer, bool showPreview = true)
    {
        if (_transformDrag is not { } drag || _project?.CurrentVersion is not { } version ||
            ImageScreenBounds() is not { IsEmpty: false } image) return;
        var end = ToImagePixels(pointer, image);
        var target = drag.Initial;
        var angle = drag.Flat?.Angle ?? 0;
        var center = CenterOf(drag.Initial);
        if (drag.Rotate)
        {
            angle += (Math.Atan2(end.Y - center.Y, end.X - center.X) -
                Math.Atan2(drag.Start.Y - center.Y, drag.Start.X - center.X)) * 180 / Math.PI;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) angle = Math.Round(angle / 15) * 15;
            angle = Math.Round(Math.IEEERemainder(angle, 360), 1);
        }
        else
        {
            var delta = drag.Grip == FrameGrip.Move ? end - drag.Start : new RotateTransform(-angle).Value.Transform(end - drag.Start);
            var changed = ChangeFrame(drag.Initial, drag.Grip, new Point(), new Point(delta.X, delta.Y),
                new System.Windows.Size(version.Width, version.Height));
            if (changed is not null)
            {
                target = changed;
                if (angle != 0 && drag.Grip != FrameGrip.Move)
                {
                    var centerDelta = CenterOf(target) - center;
                    var correction = new RotateTransform(angle).Value.Transform(centerDelta) - centerDelta;
                    target = target with
                    {
                        X = Position(target.X + correction.X, version.Width - target.Width),
                        Y = Position(target.Y + correction.Y, version.Height - target.Height)
                    };
                }
            }
        }
        if (target == drag.Target && angle == drag.Angle) return;
        _transformDrag = drag with { Target = target, Angle = angle };
        if (drag.Flat is { } flat)
            SetObjectPlacementTarget(flat with { Angle = angle, Center = CenterOf(target) }, target);
        else if (showPreview && drag.Layers.Length > 0 && _layerMovement is { } movement && CanRefreshGeometryPreview())
            ShowGeometryPreview(movement, ProfessionalImageTransform.TransformLayers(drag.Layers, drag.Initial, target,
                angle, version.Width, version.Height));
        DrawTransformHandles();
    }

    private async Task FinishTransform(Point pointer)
    {
        try
        {
            DragTransform(pointer, showPreview: false);
            if (_transformDrag is not { Layers.Length: > 0 } drag ||
                _layerMovement is not { } movement || _project is not { } project ||
                drag.Initial == drag.Target && drag.Angle == 0) return;
            var version = movement.Version;
            ReleaseTransform();
            if (drag.Layers.Any(layer => layer.Layer.Vector is not null))
                await CommitVectorGeometryAsync(project, version, drag.Layers, drag.Initial, drag.Target, drag.Angle);
            else
            {
                var edited = ProfessionalImageTransform.TransformLayers(drag.Layers, drag.Initial, drag.Target,
                    drag.Angle, version.Width, version.Height);
                _store.CommitLayerTransforms(project, version, drag.Layers, edited);
            }
            ShowAccepted();
            _status.Text = T("TransformApplied");
        }
        finally { ReleaseTransform(); }
    }

    private void CancelTransform()
    {
        var previous = _transformDrag?.Flat;
        ReleaseTransform();
        if (previous is not null) SetObjectPlacementTarget(previous, previous.Target);
    }

    private void ReleaseTransform()
    {
        if (_transformDrag is null) return;
        var flat = _transformDrag.Flat is not null;
        _transformDrag = null;
        if (!flat) ClearGeometryPreview();
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
        DrawTransformHandles();
    }

    private bool CanRefreshGeometryPreview() =>
        _lastGeometryPreview == 0 || Stopwatch.GetElapsedTime(_lastGeometryPreview).TotalMilliseconds > 45;

    private void ShowGeometryPreview(ProfessionalImageLayerMovement movement, IReadOnlyList<ProfessionalImageLayerPixels> edited)
    {
        _layerMovePreview.Source = ProfessionalImageStore.PreviewLayers(movement, edited);
        _canvasImage.Visibility = Visibility.Hidden;
        _layerMovePreview.Visibility = Visibility.Visible;
        _lastGeometryPreview = Stopwatch.GetTimestamp();
    }

    private void ClearGeometryPreview()
    {
        _layerMovePreview.Source = null;
        _layerMovePreview.Visibility = Visibility.Collapsed;
        _canvasImage.Visibility = Visibility.Visible;
    }
}
