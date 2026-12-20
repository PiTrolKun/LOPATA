using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using IconPath = System.Windows.Shapes.Path;

namespace AIHub.Controls;

public partial class VideoRepairView
{
    // Keep every tool on a 24-unit grid so the stroke weight stays consistent.
    void SetToolIcon(Button button, string key)
    {
        var path = new IconPath
        {
            Width = 24, Height = 24, Stretch = Stretch.None,
            StrokeThickness = 1.85, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse(ToolOutline(key))
        };
        path.SetBinding(IconPath.StrokeProperty, new Binding(nameof(Button.Foreground)) { Source = button });
        var size = key is "Undo" or "Redo" ? 17 : 22;
        button.Content = new Viewbox { Width = size, Height = size, Child = path, IsHitTestVisible = false };
        button.Padding = new Thickness(6, 7, 6, 7);
        button.ToolTip = T(key);
        ToolTipService.SetShowOnDisabled(button, true);
        AutomationProperties.SetName(button, T(key));
    }

    static string ToolOutline(string key) => key switch
    {
        "NewLayer" => "M12 3 L22 8 12 13 2 8 Z M2 12 L12 17 14 16 M2 16 L12 21 14 20 M19 14 V22 M15 18 H23",
        "Undo" => "M8 4 L3 9 8 14 M3 9 H15 A5.5 5.5 0 0 1 15 20 H10",
        "Redo" => "M16 4 L21 9 16 14 M21 9 H9 A5.5 5.5 0 0 0 9 20 H14",
        "Add" => Ring + " M7.5 12 H16.5 M12 7.5 V16.5",
        "Subtract" => Ring + " M7.5 12 H16.5",
        "point" => "M12 2 V7 M12 17 V22 M2 12 H7 M17 12 H22 M12 5 A7 7 0 1 0 12 19 A7 7 0 1 0 12 5 M11.5 12 H12.5",
        "rect" => "M3 8 V4 H7 M10 4 H14 M17 4 H21 V8 M21 11 V13 M21 16 V20 H17 M14 20 H10 M7 20 H3 V16 M3 13 V11",
        "brush" => "M9 13 C12 9 18 2 20 2 Q23 2 21 6 L12 16 M9 13 C3 12 6 19 2 21 Q12 22 12 16 Z",
        "lasso" => "M6 17 C-3 12 4 3 12 3 C24 3 26 17 12 18 M6 17 A3 3 0 1 0 12 17 A3 3 0 1 0 6 17 M11 20 Q12 23 19 21",
        "polygon" => "M2 5 H6 V9 H2 Z M17 2 H21 V6 H17 Z M18 16 H22 V20 H18 Z M5 18 H9 V22 H5 Z M6 6 L17 4 M20 6 V16 M18 18 L9 20 M6 18 L4 9",
        "pan" => "M2 12 H22 M12 2 V22 M5 9 L2 12 5 15 M19 9 L22 12 19 15 M9 5 L12 2 15 5 M9 19 L12 22 15 19",
        "Target" => "M4 16 L17 3 Q18 2 19 3 L21 5 Q22 6 21 7 L8 20 3 21 Z M14 6 L18 10 M13 21 H21",
        "Protect" => "M12 2 Q16 5 21 5 V10 Q21 18 12 22 Q3 18 3 10 V5 Q8 5 12 2 Z M8 12 L11 15 16 9",
        "Invisible" => "M2 2 L22 22 M9 5 Q17 3 22 12 Q21 14 19 16 M6 6 Q4 8 2 12 Q8 22 17 18 M9.5 9.5 A3.5 3.5 0 0 0 14.5 14.5",
        "ClearAnchor" => "M12 2 L22 12 12 22 2 12 Z M9.5 9.5 L14.5 14.5 M9.5 14.5 L14.5 9.5",
        "Contour" => "M2 12 Q12 -3 22 12 Q12 27 2 12 Z M12 8.5 A3.5 3.5 0 1 0 12 15.5 A3.5 3.5 0 1 0 12 8.5",
        "Track" => "M3 8 V5 Q3 3 5 3 H8 M16 3 H19 Q21 3 21 5 V8 M21 16 V19 Q21 21 19 21 H16 M8 21 H5 Q3 21 3 19 V16 M12 7 A5 5 0 1 0 12 17 A5 5 0 1 0 12 7",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    const string Ring = "M12 2.5 A9.5 9.5 0 1 0 12 21.5 A9.5 9.5 0 1 0 12 2.5";
}
