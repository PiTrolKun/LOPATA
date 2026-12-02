using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Control = System.Windows.Controls.Control;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly RadioButton _selectTool = new();
    private readonly RadioButton _panTool = new();
    private readonly RadioButton _objectTool = new();
    private readonly TranslateTransform _fitPan = new();
    private CanvasPan? _canvasPan;

    private sealed record CanvasPan(Point Pointer, double X, double Y, DragAxis Axis);

    private bool PanToolActive => _panTool.IsChecked == true;
    private bool ObjectToolActive => _objectTool.IsChecked == true;

    private WrapPanel BuildMouseTools()
    {
        var tools = new WrapPanel { Margin = new(0, 3, 0, 5) };
        Configure(_selectTool, "MouseSelect", "MouseSelectHelp", Color.FromRgb(45, 116, 219),
            "M 4,9 V 4 H 9 M 11,4 H 13 M 15,4 H 20 V 9 M 20,11 V 13 M 20,15 V 20 H 15 M 13,20 H 11 M 9,20 H 4 V 15 M 4,13 V 11");
        Configure(_panTool, "MousePan", "PanCanvasHint", Color.FromRgb(183, 111, 25),
            "M 8,13 L 6.4,11.5 C 5.2,10.4 3.8,11.9 4.6,13.2 L 7.7,18 C 8.9,20 10.8,21 13.1,21 C 16.6,21 19,18.3 19,14.9 V 9.1 C 19,7.3 16.2,7.3 16.2,9.1 V 11.5 V 6.2 C 16.2,4.4 13.4,4.4 13.4,6.2 V 11 V 4.5 C 13.4,2.7 10.6,2.7 10.6,4.5 V 11.5 V 6 C 10.6,4.2 8,4.2 8,6 Z");
        Configure(_objectTool, "MouseMoveObject", "MoveObjectHint", Color.FromRgb(43, 145, 99),
            "M 12,3 V 21 M 3,12 H 21 M 9,6 L 12,3 15,6 M 9,18 L 12,21 15,18 M 6,9 L 3,12 6,15 M 18,9 L 21,12 18,15");
        var selectionColor = Color.FromRgb(66, 145, 217);
        Configure(_ellipseTool, "ToolEllipse", "ToolEllipseHelp", selectionColor,
            "M 12,4 A 8,8 0 1 1 12,20 A 8,8 0 1 1 12,4 Z");
        Configure(_lassoTool, "ToolLasso", "ToolLassoHelp", selectionColor,
            "M 8,16 C 2,15 1,9 6,5 C 11,1 20,4 21,9 C 23,14 15,18 9,16 C 4,14 5,11 8,11 C 12,11 12,15 9,18 L 6,21");
        Configure(_maskBrushTool, "ToolMaskBrush", "ToolMaskBrushHelp", selectionColor,
            "M 8,14 L 16,4 Q 19,1 21,4 Q 23,6 20,9 L 11,17 M 8,14 Q 4,13 5,17 Q 5,20 2,21 Q 8,23 11,17");
        Configure(_pencilTool, "ToolPencil", "ToolPencilHelp", Color.FromRgb(144, 108, 206),
            "M 4,20 L 5,15 L 16,4 Q 18,2 20,4 Q 22,6 20,8 L 9,19 Z M 14,6 L 18,10 M 5,15 L 9,19");
        Configure(_pipetteTool, "ToolPipette", "ToolPipetteHelp", Color.FromRgb(144, 108, 206),
            "M 3,21 L 4,17 L 13,8 M 3,21 L 7,20 L 16,11 M 11,6 L 18,13 M 13,7 L 16,4 Q 19,1 21,4 Q 23,6 20,9 L 18,11");
        Configure(_transformTool, "TransformTool", "TransformHint", Color.FromRgb(65, 178, 172),
            "M4,10 V20 H20 V10 M4,10 H20 M8,7 A4,4 0 0 1 16,7 M16,7 L13,6 M16,7 L17,4 M4,17 H7 V20 M17,20 V17 H20");
        Configure(_warpTool, "WarpTool", "WarpInflateHint", Color.FromRgb(214, 107, 147),
            "M4,8 C7,2 10,2 12,7 C14,12 17,12 20,6 M4,14 C7,8 10,8 12,13 C14,18 17,18 20,12 M4,20 C7,14 10,14 12,19 C14,24 17,24 20,18");
        ConfigureToolVariants();
        AddTextControls(tools);
        AddStrokeControls(tools);
        AddWarpControls(tools);
        _selectTool.IsChecked = true;
        ConfigureCanvasWheelZoom();
        AutomationProperties.SetAutomationId(_hint, "ProfessionalImage.CanvasMouseHint");
        return tools;

        void Configure(RadioButton button, string key, string help, Color color, string geometry)
        {
            button.Content = new Path
            {
                Data = Geometry.Parse(geometry),
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 1.8,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Stretch = Stretch.Uniform,
                Width = 19,
                Height = 19,
                IsHitTestVisible = false
            };
            var name = T(key);
            var hint = T(help);
            button.ToolTip = name + "\n" + hint;
            ToolTipService.SetShowOnDisabled(button, true);
            button.GroupName = "ProfessionalImageMouseTools";
            button.Margin = new(0, 0, 5, 0);
            button.Padding = new(9, 4, 9, 4);
            button.Cursor = Cursors.Hand;
            button.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
            button.Template = MouseToolTemplate();
            AutomationProperties.SetAutomationId(button, "ProfessionalImage." + key);
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetHelpText(button, hint);
            button.Checked += (_, _) =>
            {
                CancelMouseToolGesture();
                _workSurface.Cursor = null;
                RefreshObjectPlacement();
                UpdateCanvasMouseHint();
                if (Content is not null) UpdateCommands();
            };
            tools.Children.Add(button);
        }

        static ControlTemplate MouseToolTemplate()
        {
            const string frameName = "Frame";
            var frame = new FrameworkElementFactory(typeof(Border), frameName);
            frame.SetResourceReference(Border.BackgroundProperty, "SecondaryButtonBackgroundBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            frame.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.ContentSourceProperty, "Content");
            frame.AppendChild(content);
            var template = new ControlTemplate(typeof(RadioButton)) { VisualTree = frame };
            var selected = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("StepBadgeBrush"), frameName));
            selected.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("AccentBrush"), frameName));
            template.Triggers.Add(selected);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5, frameName));
            template.Triggers.Add(disabled);
            return template;
        }
    }

    private void UpdateCanvasMouseHint()
    {
        var hasImage = _canvasImage.Source is not null;
        if (!_sceneRefinement)
        {
            UpdateTextControls();
            UpdateStrokeControls(hasImage);
        }
        _panTool.IsEnabled = hasImage;
        _selectTool.IsEnabled = hasImage && _viewVersion is null && !ObjectPlacementIsDraft;
        _objectTool.IsEnabled = AllowsCanvasExpansion && hasImage;
        _transformTool.IsEnabled = CanEditGeometry;
        _warpTool.IsEnabled = CanEditGeometry && !ObjectPlacementIsDraft;
        _warpControls.Visibility = WarpActive ? Visibility.Visible : Visibility.Collapsed;
        if (!WarpActive) _warpRing.Visibility = Visibility.Collapsed;
        if (!_sceneRefinement && hasImage && _viewVersion is not null && !PanToolActive)
            _panTool.IsChecked = true;
        else if (hasImage && ObjectToolActive && !_objectTool.IsEnabled)
            _selectTool.IsChecked = true;
        else if (hasImage && (StrokeToolActive || TransformActive || WarpActive) && !AllowsCanvasExpansion)
            _selectTool.IsChecked = true;
        var active = _modeHints.Keys.FirstOrDefault(button => button.IsChecked == true);
        _hint.Text = TextMouseHint() ?? (!hasImage ? "" : TransformActive ? T(ObjectPlacementIsDraft ? "TransformDraftHint" : "TransformHint") :
            ObjectToolActive ? ObjectPlacementHint() :
            PanToolActive && _panAxis == DragAxis.Free ? T("PanCanvasHint") :
            active == _selectTool && _frameMode == FrameMode.FrameAndObject
                ? T(AllowsCanvasExpansion ? "SelectFrameHint" : "SelectHint")
                : active is not null ? _modeHints[active] : "");
        AutomationProperties.SetName(_workSurface, _hint.Text);
        DrawFrameSelection();
    }

    private void CancelMouseToolGesture()
    {
        CancelFrameDrag();
        ReleaseCanvasPan();
        ReleaseLayerDrag();
        CancelLayerBox();
        CancelObjectPlacementDrag();
        CancelCanvasStroke();
        CancelTransform();
        CancelWarp();
        CancelTextPlacement();
    }

    private void CanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var pointer = e.GetPosition(_workSurface);
        if (_canvasImage.Source is null || !SelectionViewport().Contains(pointer)) return;
        e.Handled = true;
        if (_layerBoxDrag is not null || _canvasStroke is not null || _transformDrag is not null || _warpStroke is not null) return;
        Safe(() =>
        {
            if (ObjectToolActive) ScaleObjectPlacement(e.Delta);
            else if (TransformActive && ObjectPlacementIsDraft) ScaleObjectPlacement(e.Delta);
            else if (_sceneRefinement || PanToolActive || LayerSelectionToolActive || StrokeToolActive || TransformActive || WarpActive) ZoomCanvasAt(pointer, e.Delta);
            else ScaleSelectedFrame(e.Delta);
        });
    }

    private void CanvasMiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _canvasImage.Source is null ||
            !SelectionViewport().Contains(e.GetPosition(_workSurface))) return;
        e.Handled = true;
        if (_layerBoxDrag is not null || _transformDrag is not null || _warpStroke is not null) return;
        Safe(() =>
        {
            if (ObjectToolActive) ResetObjectPlacementScale();
            else if (TransformActive && ObjectPlacementIsDraft) ResetObjectPlacementScale();
            else if (_sceneRefinement || PanToolActive || LayerSelectionToolActive || StrokeToolActive || TransformActive || WarpActive) ResetCanvasWheelZoom();
            else RestoreSelectedFrame();
        });
    }

    private bool BeginCanvasPan(Point pointer, bool temporary = false)
    {
        if (ImageScreenBounds().IsEmpty || !SelectionViewport().Contains(pointer) || !_workSurface.CaptureMouse())
            return false;
        var axis = temporary ? DragAxis.Free : _panAxis;
        _canvasPan = _actual.Visibility == Visibility.Visible
            ? new CanvasPan(pointer, _actual.HorizontalOffset, _actual.VerticalOffset, axis)
            : new CanvasPan(pointer, _fitPan.X, _fitPan.Y, axis);
        _workSurface.Focus();
        _workSurface.Cursor = Cursors.ScrollAll;
        return true;
    }

    private void DragCanvasPan(Point pointer)
    {
        if (_canvasPan is not { } drag) return;
        var delta = ConstrainDrag(pointer - drag.Pointer, drag.Axis);
        if (_actual.Visibility == Visibility.Visible)
        {
            _actual.ScrollToHorizontalOffset(Math.Clamp(drag.X - delta.X, 0, _actual.ScrollableWidth));
            _actual.ScrollToVerticalOffset(Math.Clamp(drag.Y - delta.Y, 0, _actual.ScrollableHeight));
            return;
        }

        var image = ImageScreenBounds();
        var viewport = SelectionViewport();
        if (image.IsEmpty || viewport.IsEmpty) return;
        image.Offset(-_fitPan.X, -_fitPan.Y);
        SetFitCanvasPan(new Point(drag.X + delta.X, drag.Y + delta.Y), image, viewport);
        DrawFrameSelection();
    }

    private void ReleaseCanvasPan()
    {
        if (_canvasPan is null) return;
        _canvasPan = null;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
        _workSurface.Cursor = PanToolActive ? Cursors.Hand : null;
    }

    private void ResetCanvasPan()
    {
        ReleaseCanvasPan();
        _fitPan.X = _fitPan.Y = 0;
        _actual.ScrollToHorizontalOffset(0);
        _actual.ScrollToVerticalOffset(0);
    }
}
