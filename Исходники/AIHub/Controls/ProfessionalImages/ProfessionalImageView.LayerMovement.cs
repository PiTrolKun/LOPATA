using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using Cursors = System.Windows.Input.Cursors;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using ShapePath = System.Windows.Shapes.Path;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private sealed record CanvasLayerDrag(ProfessionalImageLayerPixels[] Layers, ProfessionalImageRegion[] Boxes, Point Start,
        (int X, int Y) Minimum, (int X, int Y) Maximum, (int X, int Y) Offset);

    private readonly Image _layerMovePreview = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Stretch = Stretch.Fill };
    private readonly ShapePath _layerMoveOutline = new()
    {
        IsHitTestVisible = false, Visibility = Visibility.Collapsed, StrokeThickness = 1, Opacity = 0.82,
        StrokeDashArray = [5, 3]
    };
    private readonly ShapePath _layerHoverOutline = new()
        { IsHitTestVisible = false, Visibility = Visibility.Collapsed, StrokeThickness = 1, Opacity = 0.5 };
    private Rect[] _layerMoveBoxes = [];
    private Rect _layerHoverBox = Rect.Empty;
    private ProfessionalImageLayerMovement? _layerMovement;
    private ProfessionalImageLayerPixels? _hoverLayer;
    private CanvasLayerDrag? _canvasLayerDrag;
    private long _lastLayerPreview;

    private bool LayerMoveActive => ObjectToolActive && CanEditGeometry && !ObjectPlacementIsDraft;

    private void ConfigureLayerMovement()
    {
        _layerMoveOutline.SetResourceReference(ShapePath.StrokeProperty, "AccentBrush");
        _layerHoverOutline.SetResourceReference(ShapePath.StrokeProperty, "AccentBrush");
        AutomationProperties.SetAutomationId(_layerMoveOutline, "ProfessionalImage.LayerMoveOutline");
        var overlay = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        overlay.Children.Add(_layerMoveOutline);
        overlay.Children.Add(_layerHoverOutline);
        AddLayerBoxOutline(overlay);
        _workSurface.Children.Add(overlay);
        _imageFrame.Children.Insert(1, _layerMovePreview);
        _workSurface.LayoutUpdated += (_, _) => DrawLayerMoveOutline();
    }

    private void RefreshLayerMovement()
    {
        var needsLayerLookup = _sceneRefinement ? SelectedTask.Kind == EditTask.Manual && SceneObjectIds.Count > 0
            : ObjectToolActive || TransformActive || WarpActive || LayerSelectionToolActive;
        if ((!CanEditGeometry || ObjectPlacementIsDraft || !needsLayerLookup) ||
            _project is not { CurrentVersion: { } version } project)
        {
            ReleaseLayerDrag();
            CancelLayerBox();
            _layerMovement = null;
            _hoverLayer = null;
            DrawLayerMoveOutline();
            DrawTransformHandles();
            return;
        }
        if (!ReferenceEquals(_layerMovement?.Version, version))
        {
            ReleaseLayerDrag();
            CancelLayerBox();
            _hoverLayer = null;
            if (WarpActive)
            {
                _layerMovement = null;
                PrepareWarpLookup(project, version);
                return;
            }
            _layerMovement = _store.ReadMoveLayers(project, version);
        }
        if (ObjectToolActive) UpdateLayerHover(Mouse.GetPosition(_workSurface));
        else DrawLayerMoveOutline();
        DrawTransformHandles();
    }

    private ProfessionalImageLayerPixels? LayerUnder(Point pointer, bool includeWhole = false, bool preferSelected = true)
    {
        var image = ImageScreenBounds();
        if (_layerMovement is not { } movement || !image.Contains(pointer) || !SelectionViewport().Contains(pointer))
            return null;
        var point = ToImagePixels(pointer, image);
        var radius = Math.Clamp((int)Math.Ceiling(5 * movement.Version.Width / image.Width), 1, 36);
        var x = (int)point.X;
        var y = (int)point.Y;
        if (preferSelected && ObjectToolActive &&
            movement.SelectedLayers(SelectedLayerIds()).FirstOrDefault(layer => layer.Covers(x, y)) is { } selected)
            return selected;
        return movement.Pick(x, y, radius, preferSelected ? SelectedCanvasLayer : null, includeWhole);
    }

    private void UpdateLayerHover(Point pointer)
    {
        if (_canvasLayerDrag is not null || _layerBoxDrag is not null) return;
        _hoverLayer = LayerMoveActive ? LayerUnder(pointer) : null;
        var point = ImageScreenBounds();
        var canGrabSelection = CanPlaceObject && point.Contains(pointer) && SelectionViewport().Contains(pointer) &&
            (_objectPlacement?.Target ?? _region) is { } region &&
            FrameScreenBounds(region, point).Contains(pointer);
        _workSurface.Cursor = _hoverLayer is not null || canGrabSelection ? Cursors.SizeAll : null;
        DrawLayerMoveOutline();
    }

    private void DrawLayerMoveOutline()
    {
        var image = ImageScreenBounds();
        if (!(LayerMoveActive || LayerSelectionToolActive && CanSelectLayerBox) || image.IsEmpty)
        {
            _layerMoveOutline.Visibility = Visibility.Collapsed;
            _layerHoverOutline.Visibility = Visibility.Collapsed;
            return;
        }
        var movement = _layerMovement;
        var selected = movement?.SelectedLayers(SelectedLayerIds()) ?? [];
        Rect[] boxes;
        if (_canvasLayerDrag is { } drag)
            boxes = drag.Boxes.Select(box => FrameScreenBounds(box.Translate(drag.Offset.X, drag.Offset.Y), image)).ToArray();
        else if (selected.Length > 0)
            boxes = movement!.TargetBounds(selected).Select(box => FrameScreenBounds(box, image)).ToArray();
        else if (LayerMoveActive && _layerBoxDrag is null &&
            ((CanPlaceObject ? _region : null) ?? _layerMovement?.DefaultTarget?.Content) is { } fallback)
            boxes = [FrameScreenBounds(fallback, image)];
        else boxes = [];
        if (!_layerMoveBoxes.SequenceEqual(boxes))
        {
            _layerMoveBoxes = boxes;
            var geometry = new GeometryGroup();
            foreach (var box in boxes) geometry.Children.Add(new RectangleGeometry(box));
            geometry.Freeze();
            _layerMoveOutline.Data = geometry;
        }
        _layerMoveOutline.Visibility = boxes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var hoverBox = LayerMoveActive && _canvasLayerDrag is null && _layerBoxDrag is null &&
            _hoverLayer is { } hover && !selected.Contains(hover) && movement is not null &&
            ProfessionalImageLayerMovement.Enclose(movement.SelectedLayers(movement.CanvasTargets([hover.Layer.Id]))) is { } bounds
            ? FrameScreenBounds(bounds, image) : Rect.Empty;
        if (_layerHoverBox != hoverBox)
        {
            _layerHoverBox = hoverBox;
            _layerHoverOutline.Data = hoverBox.IsEmpty ? null : new RectangleGeometry(hoverBox);
        }
        _layerHoverOutline.Visibility = hoverBox.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool BeginLayerDrag(Point pointer, bool selectMultiple)
    {
        if (!LayerMoveActive || _layerMovement is not { } movement || _project is not { } project) return false;
        var layer = LayerUnder(pointer, preferSelected: !selectMultiple);
        if (selectMultiple)
        {
            if (layer is not null)
            {
                var target = movement.CanvasTarget(layer.Layer.Id);
                var selected = movement.CanvasTargets(SelectedLayerIds());
                if (!selected.Remove(target)) selected.Add(target);
                SelectCanvasLayers(selected);
                _workSurface.Focus();
                DrawLayerMoveOutline();
            }
            return true;
        }
        if (layer is null)
        {
            if (ImageScreenBounds().Contains(pointer) && SelectionViewport().Contains(pointer))
                SelectLayerRows([]);
            return false;
        }
        var layerTarget = movement.CanvasTarget(layer.Layer.Id);
        var ids = movement.CanvasTargets(SelectedLayerIds());
        if (!ids.Contains(layerTarget)) ids = movement.CanvasTargets([layerTarget]);
        SelectCanvasLayers(ids);
        var visible = movement.SelectedLayers(ids);
        if (visible.Length == 0) return false;
        var layers = _store.ReadGeometryLayers(project, movement, visible);
        var minimum = (-layers.Min(item => item.Position.X), -layers.Min(item => item.Position.Y));
        var maximum = (movement.Version.Width - layers.Max(item => item.Position.X + item.Position.Width),
            movement.Version.Height - layers.Max(item => item.Position.Y + item.Position.Height));
        if (minimum.Item1 > maximum.Item1 || minimum.Item2 > maximum.Item2) return true;
        if (!_workSurface.CaptureMouse()) return false;
        _canvasLayerDrag = new(layers, movement.TargetBounds(visible), ToImagePixels(pointer, ImageScreenBounds()), minimum, maximum, default);
        _lastLayerPreview = 0;
        _workSurface.Focus();
        _workSurface.Cursor = Cursors.SizeAll;
        DrawLayerMoveOutline();
        return true;
    }

    private void SelectCanvasLayer(string id) => SelectCanvasLayers([id]);

    private void SelectCanvasLayers(IReadOnlyCollection<string> ids)
    {
        if (_layerMovement is not { } movement) return;
        var parents = ProfessionalImageLayerTree.Entries(ProfessionalImageStore.LayersFor(movement.Version))
            .ToDictionary(entry => entry.Layer.Id, entry => entry.Parent, StringComparer.Ordinal);
        foreach (var id in ids)
            for (var current = id; parents.TryGetValue(current, out var parent) && parent is not null; current = parent)
                _collapsedLayers.Remove(parent);
        SelectLayerRows(ids);
    }

    private void DragLayer(Point pointer)
    {
        if (_canvasLayerDrag is not { } drag || _layerMovement is not { } movement || ImageScreenBounds() is not { IsEmpty: false } image)
            return;
        var delta = ConstrainDrag(ToImagePixels(pointer, image) - drag.Start, _moveAxis);
        var offset = ((int)Math.Round(Math.Clamp(delta.X, drag.Minimum.X, drag.Maximum.X)),
            (int)Math.Round(Math.Clamp(delta.Y, drag.Minimum.Y, drag.Maximum.Y)));
        if (offset == drag.Offset) return;
        _canvasLayerDrag = drag with { Offset = offset };
        DrawLayerMoveOutline();
        if (_lastLayerPreview != 0 && Stopwatch.GetElapsedTime(_lastLayerPreview).TotalMilliseconds < 32) return;
        var preview = drag.Layers.Select(layer => ProfessionalImageLayerMovement.Translate(layer, offset.Item1, offset.Item2)).ToArray();
        _layerMovePreview.Source = ProfessionalImageStore.PreviewLayers(movement, preview);
        _canvasImage.Visibility = Visibility.Hidden;
        _layerMovePreview.Visibility = Visibility.Visible;
        _lastLayerPreview = Stopwatch.GetTimestamp();
    }

    private async Task EndLayerDrag(Point pointer)
    {
        try
        {
            DragLayer(pointer);
            if (_canvasLayerDrag is not { } drag || _layerMovement is not { } movement ||
                _project is not { } project || drag.Offset == (0, 0)) return;
            if (drag.Layers.Any(layer => layer.Layer.Vector is not null))
            {
                var initial = drag.Layers[0].Position;
                ReleaseLayerDrag();
                await CommitVectorGeometryAsync(project, movement.Version, drag.Layers, initial,
                    initial.Translate(drag.Offset.X, drag.Offset.Y), 0);
            }
            else _store.MoveLayers(project, movement.Version, drag.Layers, drag.Offset.X, drag.Offset.Y);
            ShowAccepted();
            _status.Text = T(drag.Layers.Length == 1 ? "MoveLayerApplied" : "MoveLayersApplied");
        }
        finally
        {
            ReleaseLayerDrag();
            UpdateLayerHover(pointer);
        }
    }

    private async Task CommitVectorGeometryAsync(ProfessionalImageProject project, ProfessionalImageVersion version,
        IReadOnlyList<ProfessionalImageLayerPixels> layers, ProfessionalImageRegion initial, ProfessionalImageRegion target,
        double angle)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        UpdateCommands();
        try
        {
            var edited = await _store.TransformGeometryAsync(project, version, layers, initial, target, angle, attempt.Token);
            attempt.Token.ThrowIfCancellationRequested();
            _store.CommitLayerTransforms(project, version, layers, edited);
        }
        finally
        {
            _attempt = null;
            UpdateCommands();
        }
    }

    private void ReleaseLayerDrag()
    {
        if (_canvasLayerDrag is null) return;
        _canvasLayerDrag = null;
        _layerMovePreview.Source = null;
        _layerMovePreview.Visibility = Visibility.Collapsed;
        _canvasImage.Visibility = Visibility.Visible;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
        DrawLayerMoveOutline();
    }
}
