using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;
using ShapePath = System.Windows.Shapes.Path;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private sealed record LayerBoxDrag(Point Start, bool AddToSelection);

    private readonly ShapePath _layerBoxOutline = new()
    {
        IsHitTestVisible = false, Visibility = Visibility.Collapsed, StrokeThickness = 1.5,
        StrokeDashArray = [3, 2]
    };
    private LayerBoxDrag? _layerBoxDrag;

    private bool LayerSelectionToolActive => _selectTool.IsChecked == true && _frameMode == FrameMode.Layers;
    private bool CanSelectLayerBox => CanEditGeometry && !ObjectPlacementIsDraft && _layerMovement is not null;

    private void AddLayerBoxOutline(Canvas overlay)
    {
        _layerBoxOutline.SetResourceReference(ShapePath.StrokeProperty, "AccentBrush");
        AutomationProperties.SetAutomationId(_layerBoxOutline, "ProfessionalImage.LayerBoxOutline");
        overlay.Children.Add(_layerBoxOutline);
    }

    private bool BeginLayerBox(Point pointer, bool addToSelection)
    {
        if (!CanSelectLayerBox || ImageScreenBounds().IsEmpty ||
            !SelectionViewport().Contains(pointer) || !_workSurface.CaptureMouse()) return false;
        _layerBoxDrag = new(pointer, addToSelection);
        _hoverLayer = null;
        _workSurface.Focus();
        _workSurface.Cursor = Cursors.Cross;
        DrawLayerMoveOutline();
        return true;
    }

    private static bool LayerBoxWasDragged(Point start, Point end) =>
        Math.Abs(end.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(end.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private Rect LayerBoxBounds(Point start, Point pointer, Rect image) =>
        Rect.Intersect(new Rect(start, pointer), Rect.Intersect(image, SelectionViewport()));

    private void DragLayerBox(Point pointer)
    {
        if (_layerBoxDrag is not { } drag) return;
        var box = LayerBoxBounds(drag.Start, pointer, ImageScreenBounds());
        if (!LayerBoxWasDragged(drag.Start, pointer) || box.IsEmpty)
        {
            _layerBoxOutline.Visibility = Visibility.Collapsed;
            return;
        }
        _layerBoxOutline.Data = new RectangleGeometry(box);
        _layerBoxOutline.Visibility = Visibility.Visible;
    }

    private void EndLayerBox(Point pointer)
    {
        try
        {
            var image = ImageScreenBounds();
            if (_layerBoxDrag is not { } drag || _layerMovement is not { } movement || image.IsEmpty) return;
            var ids = drag.AddToSelection ? SelectedLayerIds() : new HashSet<string>(StringComparer.Ordinal);
            if (LayerBoxWasDragged(drag.Start, pointer))
            {
                var box = LayerBoxBounds(drag.Start, pointer, image);
                if (!box.IsEmpty)
                    ids.UnionWith(movement.MovableLayers.Where(layer =>
                    {
                        var bounds = Rect.Intersect(image, FrameScreenBounds(layer.Content!, image));
                        return !bounds.IsEmpty && box.Contains(bounds);
                    }).Select(layer => layer.Layer.Id));
            }
            else if (image.Contains(pointer) && SelectionViewport().Contains(pointer))
            {
                var point = ToImagePixels(pointer, image);
                ids.UnionWith(movement.MovableLayers.Where(layer => layer.Covers((int)point.X, (int)point.Y))
                    .Select(layer => layer.Layer.Id));
            }
            SelectCanvasLayers(movement.CanvasTargets(ids));
        }
        finally
        {
            CancelLayerBox();
            if (ObjectToolActive) UpdateLayerHover(pointer);
            else DrawLayerMoveOutline();
        }
    }

    private void CancelLayerBox()
    {
        if (_layerBoxDrag is null) return;
        _layerBoxDrag = null;
        _layerBoxOutline.Data = null;
        _layerBoxOutline.Visibility = Visibility.Collapsed;
        _workSurface.Cursor = null;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
    }
}
