using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AIHub.Controls;

public sealed partial class ImageGenerationControl
{
    // History selection and output settings can change while a different request is running.
    private TextBlock SizeSummary(ImageGenerationRequest request, bool active)
    {
        var (width, height) = ImageOutputDimensions.Fit(request.Width, request.Height, request.OutputLongestSide);
        var original = $"{request.Width}×{request.Height}";
        var details = width == request.Width && height == request.Height
            ? string.Format(L("Size.Unscaled"), original)
            : string.Format(L("Size.Resized"), original, $"{width}×{height}");
        var label = Text(L(active ? "Size.Active" : "Size.Selected") + " · " + details);
        label.FontSize = 12;
        label.Margin = new System.Windows.Thickness(0, 2, 0, 2);
        AutomationProperties.SetAutomationId(label, active ? "Generation.ActiveSize" : "Generation.SelectedSize");
        return label;
    }

    private Button OutputSizeButton(bool enabled)
    {
        var selected = ImageOutputDimensions.Normalize(_settings.OutputLongestSide);
        var button = Icon("OutputSize", "▦⤢", () => Task.CompletedTask, "OutputSize", enabled);
        string Label(int value) => value == 0 ? L("OutputOriginal") : ImageOutputDimensions.Label(value);
        var size = ImageOutputDimensions.Fit(_width, _height, selected);
        button.ToolTip = L("OutputSize") + " · " + Label(selected) + " · " + size.Width + "×" + size.Height + "\n" + L("OutputSizeHint");
        var menu = new ContextMenu();
        foreach (var value in ImageOutputDimensions.Presets)
        {
            var dims = ImageOutputDimensions.Fit(_width, _height, value);
            var option = new MenuItem { Header = Label(value) + " · " + dims.Width + "×" + dims.Height,
                IsCheckable = true, IsChecked = value == selected };
            AutomationProperties.SetAutomationId(option, "Generation.OutputPreset." + value);
            option.Click += (_, _) => { _settings.OutputLongestSide = value; _saveSettings?.Invoke(); Render(); };
            menu.Items.Add(option);
        }
        button.ContextMenu = menu;
        button.Click += (_, _) => ShowMenu(button, menu);
        return button;
    }
}
