using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services.ProfessionalImages;
using Brush = System.Windows.Media.Brush;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private sealed record LayerDrag(ProfessionalImageView Owner, HashSet<string> Ids, Point Start);
    private sealed record LayerDropTarget(string? Id, ProfessionalImageLayerDrop Position, FrameworkElement Element);
    private LayerDrag? _layerDrag;
    private LayerDropTarget? _layerDropTarget;
    private LayerDropAdorner? _layerDropAdorner;

    private void ConfigureLayerDrag()
    {
        _layerList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _layerDrag = null;
            if (!_layersEditable || LayerItemAt(e.OriginalSource) is not { Content: LayerRow row }) return;
            var selected = SelectedLayerIds();
            if (!selected.Contains(row.Layer.Id) || Keyboard.Modifiers != ModifierKeys.None)
                selected = new(StringComparer.Ordinal) { row.Layer.Id };
            _layerDrag = new(this, selected, e.GetPosition(_layerList));
        };
        _layerList.PreviewMouseMove += (_, e) => Safe(() => StartLayerDrag(e));
        _layerList.DragOver += (sender, e) =>
        {
            var target = GetLayerDrop(e, out _);
            e.Effects = target is null ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
            ShowLayerDrop(target);
        };
        _layerList.DragLeave += (_, _) => ShowLayerDrop(null);
        _layerList.Drop += (_, e) =>
        {
            var target = GetLayerDrop(e, out var drag);
            ShowLayerDrop(null);
            if (target is null || drag is null) return;
            e.Handled = true;
            Safe(() => ChangeLayerLayout(
                layers => ProfessionalImageLayerTree.Move(layers, drag.Ids, target.Id, target.Position), drag.Ids));
        };
    }

    private ListBoxItem? LayerItemAt(object source) => source is DependencyObject element
        ? ItemsControl.ContainerFromElement(_layerList, element) as ListBoxItem : null;

    private void StartLayerDrag(MouseEventArgs e)
    {
        if (_layerDrag is not { } drag || !_layersEditable) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _layerDrag = null;
            return;
        }
        var point = e.GetPosition(_layerList);
        if (Math.Abs(point.X - drag.Start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - drag.Start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _layerDrag = null;
        _layerFlashClicked = null;
        ClearLayerFlash();
        try { System.Windows.DragDrop.DoDragDrop(_layerList, new System.Windows.DataObject(typeof(LayerDrag), drag), DragDropEffects.Move); }
        finally { ShowLayerDrop(null); }
    }

    private LayerDropTarget? GetLayerDrop(DragEventArgs e, out LayerDrag? drag)
    {
        drag = _layersEditable && e.Data.GetDataPresent(typeof(LayerDrag))
            ? e.Data.GetData(typeof(LayerDrag)) as LayerDrag : null;
        if (drag?.Owner != this || _layerVersion is null) return null;
        LayerDropTarget target;
        if (LayerItemAt(e.OriginalSource) is { Content: LayerRow row } item)
        {
            var fraction = e.GetPosition(item).Y / Math.Max(1, item.ActualHeight);
            var position = row.Layer.IsGroup && fraction is > .25 and < .75 ? ProfessionalImageLayerDrop.Inside
                : fraction < .5 ? ProfessionalImageLayerDrop.Before : ProfessionalImageLayerDrop.After;
            target = new(row.Layer.Id, position, item);
        }
        else
            target = new(null, ProfessionalImageLayerDrop.After, _layerList);

        var layers = ProfessionalImageStore.LayersFor(_layerVersion);
        return ReferenceEquals(layers, ProfessionalImageLayerTree.Move(layers, drag.Ids, target.Id, target.Position)) ? null : target;
    }

    private void ShowLayerDrop(LayerDropTarget? target)
    {
        if (_layerDropTarget == target) return;
        if (_layerDropAdorner is { } previous)
            AdornerLayer.GetAdornerLayer(previous.AdornedElement)?.Remove(previous);
        _layerDropTarget = target;
        _layerDropAdorner = null;
        if (target is null || AdornerLayer.GetAdornerLayer(target.Element) is not { } layer) return;
        var brush = TryFindResource("AccentBrush") as Brush ?? System.Windows.Media.Brushes.DeepSkyBlue;
        _layerDropAdorner = new(target.Element, target.Position, brush) { IsHitTestVisible = false };
        layer.Add(_layerDropAdorner);
    }

    private sealed class LayerDropAdorner(UIElement element, ProfessionalImageLayerDrop position, Brush brush) : Adorner(element)
    {
        protected override void OnRender(DrawingContext context)
        {
            var size = AdornedElement.RenderSize;
            var pen = new System.Windows.Media.Pen(brush, 2);
            if (position == ProfessionalImageLayerDrop.Inside)
                context.DrawRoundedRectangle(null, pen, new Rect(1, 1, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2)), 4, 4);
            else
            {
                var y = position == ProfessionalImageLayerDrop.Before ? 1 : Math.Max(1, size.Height - 1);
                context.DrawLine(pen, new Point(1, y), new Point(size.Width - 1, y));
            }
        }

    }
}
