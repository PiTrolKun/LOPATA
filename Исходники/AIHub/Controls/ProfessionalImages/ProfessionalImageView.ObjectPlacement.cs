using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using Cursors = System.Windows.Input.Cursors;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Size = System.Windows.Size;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private sealed record ObjectPlacementDraft(ProfessionalImageProject Project, ProfessionalImageVersion Version,
        ProfessionalImageRegion Selection, ProfessionalImageObjectPlacement Placement,
        ProfessionalImageRegion Target, Point Center, double Scale = 1, double Angle = 0);

    private sealed record ObjectPlacementDrag(Point Start, ProfessionalImageRegion Target, Point Center);

    private readonly Canvas _objectPlacementLayer = new()
    {
        Visibility = Visibility.Collapsed, IsHitTestVisible = false, ClipToBounds = true
    };
    private readonly Image _objectPlacementBackground = new() { Stretch = Stretch.Fill };
    private readonly Image _objectPlacementImage = new() { Stretch = Stretch.Fill };
    private readonly Rectangle _objectPlacementOutline = new() { StrokeThickness = 1.5, StrokeDashArray = [4, 2] };
    private readonly StackPanel _objectPlacementActions = new() { Visibility = Visibility.Collapsed };
    private Button _applyObjectPlacement = null!;
    private ObjectPlacementDraft? _objectPlacement;
    private ObjectPlacementDrag? _objectPlacementDrag;

    private bool HasObjectPlacementDrag => _objectPlacementDrag is not null;
    private bool ObjectPlacementIsDraft => _objectPlacement is { } draft &&
        (draft.Target != draft.Placement.SourceRegion || draft.Angle != 0);
    private bool CanPlaceObject => AllowsCanvasExpansion && CanMarkPixels && _attempt is null && Pending is null;

    private void ConfigureObjectPlacementOverlay()
    {
        AutomationProperties.SetAutomationId(_objectPlacementLayer, "ProfessionalImage.ObjectPlacementPreview");
        AutomationProperties.SetAutomationId(_objectPlacementImage, "ProfessionalImage.ObjectPlacementImage");
        _objectPlacementOutline.SetResourceReference(Rectangle.StrokeProperty, "AccentBrush");
        _objectPlacementLayer.Children.Add(_objectPlacementBackground);
        _objectPlacementLayer.Children.Add(_objectPlacementImage);
        _objectPlacementLayer.Children.Add(_objectPlacementOutline);
        _imageFrame.Children.Add(_objectPlacementLayer);
    }

    private FrameworkElement BuildObjectPlacementActions()
    {
        _applyObjectPlacement = ButtonFor("ApplyObjectPlacement", () => RunUiAsync(ApplyObjectPlacementAsync));
        _objectPlacementActions.Children.Add(Row(
            _applyObjectPlacement,
            ButtonFor("CancelObjectPlacement", () =>
            {
                ClearObjectPlacement();
                DrawRegions();
                UpdateCommands();
                UpdateCanvasMouseHint();
            })));
        return _objectPlacementActions;
    }

    private string ObjectPlacementHint() => _moveAxis != DragAxis.Free && !ObjectPlacementIsDraft &&
        (_layerMovement?.DefaultTarget is not null || CanPlaceObject) ? _modeHints[_objectTool]
        : T(ObjectPlacementIsDraft ? "MoveObjectDraftHint"
            : _layerMovement?.DefaultTarget is not null ? "MoveLayerHint"
            : CanPlaceObject ? "MoveObjectHint" : "MoveObjectPickHint");

    private void RefreshObjectPlacement()
    {
        if (_objectPlacement is { } draft &&
            (!ReferenceEquals(_project, draft.Project) || _project?.CurrentVersionId != draft.Version.Id ||
                _candidate is not null || _viewVersion is not null || _region != draft.Selection))
            ClearObjectPlacement();
        var applying = ReferenceEquals(ActiveLaunchButton(Pending), _applyObjectPlacement);
        if (_applyObjectPlacement?.Content is TextBlock caption)
        {
            var label = T(TransformActive ? "ApplyTransform" : "ApplyObjectPlacement");
            caption.Text = label;
            AutomationProperties.SetName(_applyObjectPlacement, label);
        }
        _objectPlacementActions.Visibility = applying || ObjectPlacementIsDraft
            ? Visibility.Visible : Visibility.Collapsed;
        _objectPlacementActions.IsEnabled = ObjectPlacementIsDraft && CanPlaceObject;
    }

    private bool TryPrepareObjectPlacement()
    {
        if (!CanPlaceObject || _project is not { CurrentVersion: { } version } project ||
            _region is not { } selection || _canvasImage.Source is not BitmapSource basis)
            return false;
        if (_objectPlacement is not null) return true;
        try
        {
            var mask = _store.ReadMask(project, selection, version.Width, version.Height);
            var protection = _store.ObjectPlacementProtection(project, version);
            var prepared = ProfessionalImageObjectPlacement.Prepare(basis, mask, protection);
            _objectPlacement = new(project, version, selection, prepared, prepared.SourceRegion, CenterOf(prepared.SourceRegion));
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            _status.Text = _localize(error.Message);
            return false;
        }
    }

    private bool BeginObjectPlacementDrag(Point pointer)
    {
        var image = ImageScreenBounds();
        if (image.IsEmpty || !SelectionViewport().Contains(pointer) || !image.Contains(pointer)) return false;
        var point = ToImagePixels(pointer, image);
        var target = _objectPlacement?.Target ?? _region;
        if (target is null || !new Rect(target.X, target.Y, target.Width, target.Height).Contains(point) ||
            !TryPrepareObjectPlacement() || !_workSurface.CaptureMouse()) return false;
        _objectPlacementDrag = new(point, _objectPlacement!.Target, _objectPlacement.Center);
        _workSurface.Focus();
        _workSurface.Cursor = Cursors.SizeAll;
        return true;
    }

    private void MoveObjectPlacementDrag(Point pointer)
    {
        if (_objectPlacementDrag is not { } drag || _objectPlacement is not { } draft || !CanPlaceObject)
            return;
        var image = ImageScreenBounds();
        if (image.IsEmpty) return;
        var delta = ConstrainDrag(ToImagePixels(pointer, image) - drag.Start, _moveAxis);
        var target = drag.Target with
        {
            X = Position(drag.Target.X + delta.X, draft.Version.Width - drag.Target.Width),
            Y = Position(drag.Target.Y + delta.Y, draft.Version.Height - drag.Target.Height)
        };
        if (target == draft.Target) return;
        SetObjectPlacementTarget(draft with { Center = CenterOf(target) }, target);
    }

    private void EndObjectPlacementDrag(Point pointer)
    {
        if (!HasObjectPlacementDrag) return;
        MoveObjectPlacementDrag(pointer);
        ReleaseObjectPlacementDrag();
        if (!ObjectPlacementIsDraft) ClearObjectPlacement();
    }

    private void CancelObjectPlacementDrag()
    {
        if (_objectPlacementDrag is { } drag && _objectPlacement is { } draft)
            SetObjectPlacementTarget(draft with { Center = drag.Center }, drag.Target);
        ReleaseObjectPlacementDrag();
    }

    private void ReleaseObjectPlacementDrag()
    {
        if (_objectPlacementDrag is null) return;
        _objectPlacementDrag = null;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
    }

    private bool ScaleObjectPlacement(int delta)
    {
        if (delta == 0 || HasObjectPlacementDrag || !TryPrepareObjectPlacement() || _objectPlacement is not { } draft)
            return false;
        ResizeObjectPlacement(draft, draft.Scale * Math.Pow(1.15, delta / 120d));
        return true;
    }

    private bool ResetObjectPlacementScale()
    {
        if (HasObjectPlacementDrag || !CanPlaceObject || _objectPlacement is not { } draft)
            return false;
        ResizeObjectPlacement(draft, 1);
        return true;
    }

    private void ResizeObjectPlacement(ObjectPlacementDraft draft, double scale)
    {
        var source = draft.Placement.SourceRegion;
        var maxScale = Math.Min((double)draft.Version.Width / source.Width, (double)draft.Version.Height / source.Height);
        scale = Math.Clamp(scale, 0.125, maxScale);
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var x = Position(draft.Center.X - width / 2d, draft.Version.Width - width);
        var y = Position(draft.Center.Y - height / 2d, draft.Version.Height - height);
        SetObjectPlacementTarget(draft with { Scale = scale }, new(x, y, width, height));
    }

    private static Point CenterOf(ProfessionalImageRegion region) =>
        new(region.X + region.Width / 2d, region.Y + region.Height / 2d);

    private static int Position(double value, int maximum) => (int)Math.Round(Math.Clamp(value, 0, maximum));

    private void SetObjectPlacementTarget(ObjectPlacementDraft draft, ProfessionalImageRegion target)
    {
        var wasDraft = ObjectPlacementIsDraft;
        _objectPlacement = draft with { Target = target };
        UpdateObjectPlacementPreview();
        if (wasDraft == ObjectPlacementIsDraft) return;
        DrawRegions();
        UpdateCommands();
        UpdateCanvasMouseHint();
    }

    private void UpdateObjectPlacementPreview()
    {
        if (ObjectPlacementIsDraft && _objectPlacement is { } draft)
        {
            _objectPlacementBackground.Source = draft.Placement.ClearedBasis;
            _objectPlacementBackground.Width = draft.Version.Width;
            _objectPlacementBackground.Height = draft.Version.Height;
            _objectPlacementImage.Source = draft.Placement.Cutout;
            PositionLayer(_objectPlacementImage, draft.Target);
            PositionLayer(_objectPlacementOutline, draft.Target);
            _objectPlacementImage.RenderTransformOrigin = _objectPlacementOutline.RenderTransformOrigin = new(.5, .5);
            _objectPlacementImage.RenderTransform = _objectPlacementOutline.RenderTransform = new RotateTransform(draft.Angle);
            _objectPlacementLayer.Visibility = Visibility.Visible;
            _canvasImage.Visibility = Visibility.Hidden;
        }
        else
        {
            _objectPlacementLayer.Visibility = Visibility.Collapsed;
            _objectPlacementImage.Source = _objectPlacementBackground.Source = null;
            _canvasImage.Visibility = Visibility.Visible;
        }

        static void PositionLayer(FrameworkElement element, ProfessionalImageRegion region)
        {
            Canvas.SetLeft(element, region.X);
            Canvas.SetTop(element, region.Y);
            element.Width = region.Width;
            element.Height = region.Height;
        }
    }

    private void ClearObjectPlacement()
    {
        ReleaseObjectPlacementDrag();
        _objectPlacement = null;
        UpdateObjectPlacementPreview();
    }
}
