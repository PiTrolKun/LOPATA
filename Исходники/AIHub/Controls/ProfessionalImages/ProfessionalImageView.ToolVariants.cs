using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using AIHub.Services.ProfessionalImages;
using Binding = System.Windows.Data.Binding;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using Path = System.Windows.Shapes.Path;
using RadioButton = System.Windows.Controls.RadioButton;
using static AIHub.Services.ProfessionalImages.ProfessionalImageStrokeShape;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private enum FrameMode { FrameAndObject, FrameOnly, ObjectOnly, Layers }
    private enum DragAxis { Free, Horizontal, Vertical }
    private FrameMode _frameMode;
    private DragAxis _panAxis, _moveAxis;
    private ProfessionalImageStrokeShape _geometryMode = Ellipse, _pencilMode = ProfessionalImageStrokeShape.Brush,
        _lassoMode = Lasso, _selectionBrushMode = ProfessionalImageStrokeShape.Brush;
    private int _pipetteSize = 1;
    private readonly Dictionary<RadioButton, string> _modeHints = new();
    private Action? _refreshFrameMode;

    private void ConfigureToolVariants()
    {
        _refreshFrameMode = SetModes(_selectTool, () => _frameMode, mode =>
            {
                _frameMode = mode;
                if (mode is (FrameMode.ObjectOnly or FrameMode.Layers) && SelectedTask.Kind == EditTask.Expand)
                    SelectCanvasTool(EditTask.Manual);
            },
            (FrameMode.FrameAndObject, "ModeFrameSmart", "MouseSelectHelp"),
            (FrameMode.FrameOnly, "ModeFrameOnly", "ModeFrameOnlyHelp"),
            (FrameMode.ObjectOnly, "ModeObjectOnly", "ModeObjectOnlyHelp"),
            (FrameMode.Layers, "ModeLayerBox", "ModeLayerBoxHelp"));
        SetModes(_panTool, () => _panAxis, mode => _panAxis = mode,
            (DragAxis.Free, "ModeAxisFree", "PanCanvasHint"),
            (DragAxis.Horizontal, "ModeAxisHorizontal", "ModePanHorizontalHelp"),
            (DragAxis.Vertical, "ModeAxisVertical", "ModePanVerticalHelp"));
        SetModes(_objectTool, () => _moveAxis, mode => _moveAxis = mode,
            (DragAxis.Free, "ModeAxisFree", "MoveObjectHint"),
            (DragAxis.Horizontal, "ModeAxisHorizontal", "ModeMoveHorizontalHelp"),
            (DragAxis.Vertical, "ModeAxisVertical", "ModeMoveVerticalHelp"));
        SetModes(_ellipseTool, () => _geometryMode, mode => _geometryMode = mode,
            (Ellipse, "ToolEllipse", "ModeShapeHelp"),
            (Circle, "ModeCircle", "ModeShapeHelp"),
            (ProfessionalImageStrokeShape.Rectangle, "ModeRectangle", "ModeShapeHelp"),
            (Square, "ModeSquare", "ModeShapeHelp"),
            (RoundedRectangle, "ModeRoundedRectangle", "ModeShapeHelp"),
            (Triangle, "ModeTriangle", "ModeShapeHelp"),
            (Diamond, "ModeDiamond", "ModeShapeHelp"),
            (Hexagon, "ModeHexagon", "ModeShapeHelp"));
        SetModes(_lassoTool, () => _lassoMode, mode => _lassoMode = mode,
            (Lasso, "ModeFreehandLasso", "ToolLassoHelp"),
            (PolygonLasso, "ModePolygonLasso", "ModePolygonLassoHelp"));
        SetModes(_maskBrushTool, () => _selectionBrushMode, mode => _selectionBrushMode = mode,
            (ProfessionalImageStrokeShape.Brush, "ModeRoundBrush", "ToolMaskBrushHelp"),
            (SquareBrush, "ModeSquareBrush", "ToolMaskBrushHelp"),
            (Line, "ModeStraightBrush", "ModeShapeHelp"));
        SetModes(_pencilTool, () => _pencilMode, mode => _pencilMode = mode,
            (ProfessionalImageStrokeShape.Brush, "ModeFreehandPencil", "ToolPencilHelp"),
            (Line, "ModeLine", "ModeLineHelp"),
            (HorizontalLine, "ModeHorizontalLine", "ModeLineHelp"),
            (VerticalLine, "ModeVerticalLine", "ModeLineHelp"),
            (DashedLine, "ModeDashedLine", "ModeLineHelp"),
            (RectangleOutline, "ModeRectangleOutline", "ModeLineHelp"),
            (EllipseOutline, "ModeEllipseOutline", "ModeLineHelp"));
        SetModes(_pipetteTool, () => _pipetteSize, side => _pipetteSize = side,
            (1, "ModeSamplePixel", "ToolPipetteHelp"),
            (3, "ModeSample3", "ModePipetteAreaHelp"),
            (5, "ModeSample5", "ModePipetteAreaHelp"),
            (11, "ModeSample11", "ModePipetteAreaHelp"));
        SetModes(_warpTool, () => _warpMode, mode => _warpMode = mode,
            (ProfessionalImageWarpMode.Shift, "WarpShift", "WarpShiftHint"),
            (ProfessionalImageWarpMode.SideShift, "WarpSideShift", "WarpSideShiftHint"),
            (ProfessionalImageWarpMode.Inflate, "WarpInflate", "WarpInflateHint"),
            (ProfessionalImageWarpMode.Deflate, "WarpDeflate", "WarpDeflateHint"),
            (ProfessionalImageWarpMode.Attract, "WarpAttract", "WarpAttractHint"),
            (ProfessionalImageWarpMode.Twirl, "WarpTwirl", "WarpTwirlHint"),
            (ProfessionalImageWarpMode.TwirlReverse, "WarpTwirlReverse", "WarpTwirlReverseHint"),
            (ProfessionalImageWarpMode.Smooth, "WarpSmooth", "WarpSmoothHint"),
            (ProfessionalImageWarpMode.Restore, "WarpRestore", "WarpRestoreHint"));
    }

    private Action SetModes<TMode>(RadioButton button, Func<TMode> selected, Action<TMode> choose,
        params (TMode Mode, string Title, string Help)[] modes)
    {
        var id = AutomationProperties.GetAutomationId(button) + ".Menu";
        var family = AutomationProperties.GetName(button);
        var symbol = (Path)button.Content;
        var original = symbol.Data;
        button.Content = null;
        var menu = new ContextMenu { Template = FlatListTemplates.Menu };
        menu.SetResourceReference(ContextMenu.BackgroundProperty, "PanelBrush");
        menu.SetResourceReference(ContextMenu.ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(menu, id);
        AutomationProperties.SetName(menu, family);
        button.ContextMenu = menu;
        var entries = modes.Select(choice => (Choice: choice, Item: CreateItem(choice.Title))).ToArray();
        foreach (var (choice, item) in entries)
        {
            item.Click += (_, _) => Safe(() =>
            {
                if (!button.IsEnabled) return;
                CancelMouseToolGesture();
                choose(choice.Mode);
                RefreshChecks();
                button.IsChecked = true;
                UpdateCommands();
            });
            menu.Items.Add(item);
        }
        menu.Opened += (_, _) => RefreshChecks();
        RefreshChecks();

        var icon = new Grid();
        icon.Children.Add(symbol);
        var marker = new Path
        {
            Data = Geometry.Parse("M 0,0 H 5 L 5,5 Z"), Fill = symbol.Stroke,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, -4, -1), Opacity = .8, IsHitTestVisible = false
        };
        icon.Children.Add(marker);
        button.Content = icon;
        return RefreshChecks;

        void RefreshChecks()
        {
            var current = selected();
            foreach (var (choice, item) in entries)
            {
                item.IsChecked = EqualityComparer<TMode>.Default.Equals(choice.Mode, current);
                if (!item.IsChecked) continue;
                var title = T(choice.Title);
                var help = T(choice.Help);
                _modeHints[button] = title + " · " + help;
                var heading = family == title ? family : family + " · " + title;
                button.ToolTip = heading + "\n" + help + "\n" + T("ToolVariantRightClick");
                AutomationProperties.SetHelpText(button, (string)button.ToolTip);
                symbol.Data = VariantIcon(choice.Title) ?? original;
            }
        }

        MenuItem CreateItem(string titleKey)
        {
            var title = T(titleKey);
            var item = new MenuItem { Template = FlatListTemplates.Item, IsCheckable = true };
            var header = new DockPanel();
            var check = new TextBlock { Text = "✓", MinWidth = 21 };
            check.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            check.SetBinding(OpacityProperty, new Binding(nameof(MenuItem.IsChecked))
            {
                Source = item, Converter = CheckedOpacity.Instance
            });
            DockPanel.SetDock(check, Dock.Left);
            header.Children.Add(check);
            header.Children.Add(new TextBlock { Text = title });
            item.Header = header;
            AutomationProperties.SetName(item, title);
            AutomationProperties.SetAutomationId(item, id + "." + titleKey);
            return item;
        }
    }

    private static Geometry? VariantIcon(string title) => (title switch
    {
        "ModeLayerBox" => "M3,5 H16 V15 H3 Z M8,15 V19 H21 V9 H16",
        "ModeCircle" => "M12,4 A8,8 0 1 1 12,20 A8,8 0 1 1 12,4 Z",
        "ModeRectangle" or "ModeRectangleOutline" => "M3,6 H21 V18 H3 Z",
        "ModeSquare" or "ModeSquareBrush" => "M4,4 H20 V20 H4 Z",
        "ModeRoundedRectangle" => "M7,5 H17 Q21,5 21,9 V15 Q21,19 17,19 H7 Q3,19 3,15 V9 Q3,5 7,5 Z",
        "ModeTriangle" => "M12,4 L21,20 H3 Z",
        "ModeDiamond" => "M12,3 L21,12 L12,21 L3,12 Z",
        "ModeHexagon" => "M7,4 H17 L22,12 L17,20 H7 L2,12 Z",
        "ModePolygonLasso" => "M4,8 L12,3 L21,7 L18,16 L8,19 Z M8,19 L6,22",
        "ModeLine" or "ModeStraightBrush" => "M4,20 L20,4",
        "ModeHorizontalLine" => "M3,12 H21",
        "ModeVerticalLine" => "M12,3 V21",
        "ModeDashedLine" => "M4,20 L8,16 M10,14 L14,10 M16,8 L20,4",
        "ModeEllipseOutline" => "M3,12 A9,6 0 1 1 21,12 A9,6 0 1 1 3,12 Z",
        _ => null
    }) is { } path ? Geometry.Parse(path) : null;

    private sealed class CheckedOpacity : IValueConverter
    {
        internal static readonly CheckedOpacity Instance = new();
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is true ? 1d : 0d;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private static Vector ConstrainDrag(Vector delta, DragAxis axis) => axis switch
    {
        DragAxis.Horizontal => new(delta.X, 0),
        DragAxis.Vertical => new(0, delta.Y),
        _ => delta
    };
}
