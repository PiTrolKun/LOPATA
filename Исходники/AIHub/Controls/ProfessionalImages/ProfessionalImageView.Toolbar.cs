using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using FontFamily = System.Windows.Media.FontFamily;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private const int MinimumCanvasSide = 256;
    private static readonly FontFamily ToolbarIcons = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private readonly WrapPanel _dimensions = new() { VerticalAlignment = VerticalAlignment.Center };
    private Slider _widthSlider = null!, _heightSlider = null!;

    private DockPanel BuildToolbar()
    {
        var header = new DockPanel { Margin = new(0, 0, 0, 6) };
        var create = ButtonFor("NewProject", CreateProject);
        var projects = ButtonFor("Projects", OpenProjects);
        SetButtonMode(create, '\uE7C3', icons: true);
        SetButtonMode(projects, '\uE838', icons: true);
        SetButtonMode(_import, '\uE91B', icons: true);
        SetButtonMode(_export, '\uE896', icons: true);
        _projectControls = Row(create, projects, _import, _export);
        _projectControls.Margin = new(0);
        header.Children.Add(_projectControls);

        var tools = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var sizeLabel = new TextBlock { Text = T("NewGenerationSize"), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        AutomationProperties.SetAutomationId(_dimensions, "ProfessionalImage.NewGenerationSize");
        _dimensions.Children.Add(sizeLabel);
        _dimensions.Children.Add(Dimension("Width", _width, out _widthSlider));
        _dimensions.Children.Add(Dimension("Height", _height, out _heightSlider));
        tools.Children.Add(_dimensions);
        var zoom = new ComboBox { MinWidth = 92, MinHeight = 34, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(zoom, T("CanvasZoom"));
        AutomationProperties.SetAutomationId(zoom, "ProfessionalImage.Zoom");
        zoom.Items.Add(T("ZoomFit"));
        zoom.Items.Add(T("ZoomActual"));
        zoom.Items.Add(T("ZoomWithMargins"));
        zoom.SelectedIndex = 0;
        zoom.SelectionChanged += (_, _) => SetZoom(actualSize: zoom.SelectedIndex == 1, withMargins: zoom.SelectedIndex == 2);
        tools.Children.Add(zoom);
        DockPanel.SetDock(tools, Dock.Right);
        header.Children.Add(tools);

        _projectName.VerticalAlignment = VerticalAlignment.Center;
        _projectName.FontSize = 17;
        _projectName.TextTrimming = TextTrimming.CharacterEllipsis;
        _projectName.TextWrapping = TextWrapping.NoWrap;
        _projectName.Margin = new(8, 0, 8, 0);
        header.Children.Add(_projectName);
        return header;
    }

    private FrameworkElement Sidebar(StackPanel content, string toggleKey, params (Button Button, char Glyph)[] commands)
    {
        var panel = new DockPanel();
        var mode = new CheckBox
        {
            Content = T("IconMode"), IsChecked = true, MinHeight = 32
        };
        var name = T(toggleKey);
        AutomationProperties.SetName(mode, name);
        AutomationProperties.SetAutomationId(mode, "ProfessionalImage." + toggleKey);
        mode.ToolTip = name;
        var scroll = Scroll(content);
        mode.Checked += (_, _) => ApplyMode();
        mode.Unchecked += (_, _) => ApplyMode();
        DockPanel.SetDock(mode, Dock.Top);
        panel.Children.Add(mode);
        panel.Children.Add(scroll);
        ApplyMode();
        return panel;

        void ApplyMode()
        {
            foreach (var (button, glyph) in commands)
            {
                button.MaxWidth = 157;
                SetButtonMode(button, glyph, mode.IsChecked == true);
            }
            scroll.ScrollToTop();
        }
    }

    private static void SetButtonMode(Button button, char glyph, bool icons)
    {
        button.MinHeight = 34;
        button.Margin = new(0, 2, 4, 2);
        button.Width = icons ? 36 : double.NaN;
        button.Padding = icons ? new(0) : new(8, 4, 8, 4);
        button.Content = icons
            ? new TextBlock { Text = glyph.ToString(), FontFamily = ToolbarIcons, FontSize = 16 }
            : new TextBlock { Text = AutomationProperties.GetName(button), TextWrapping = TextWrapping.Wrap };
    }

    private FrameworkElement Dimension(string key, TextBox exact, out Slider control)
    {
        var id = "ProfessionalImage." + key;
        var label = new TextBlock { Text = T(key), VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider
        {
            Minimum = MinimumCanvasSide,
            Maximum = ImageGenerationCatalog.Get(ProfessionalImageExecutor.Profiles[0]).MaximumSide,
            Value = 1024,
            SmallChange = 64, LargeChange = 256, TickFrequency = 64, IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true, Width = 65, Margin = new(6, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center
        };
        exact.Width = 63;
        exact.MinWidth = 0;
        exact.Padding = new(5, 4, 5, 4);
        exact.VerticalAlignment = VerticalAlignment.Center;
        exact.TextAlignment = TextAlignment.Right;
        AutomationProperties.SetAutomationId(exact, id);
        AutomationProperties.SetLabeledBy(exact, label);
        AutomationProperties.SetName(slider, T(key));
        AutomationProperties.SetAutomationId(slider, id + ".Slider");

        var updating = false;
        slider.ValueChanged += (_, _) =>
        {
            if (!updating) exact.Text = ((int)slider.Value).ToString(CultureInfo.CurrentCulture);
        };
        exact.TextChanged += (_, _) =>
        {
            if (!int.TryParse(exact.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value) ||
                value < slider.Minimum || value > slider.Maximum || slider.Value == value) return;
            updating = true;
            slider.Value = value;
            updating = false;
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 0, 10, 0) };
        row.Children.Add(label);
        row.Children.Add(slider);
        row.Children.Add(exact);
        control = slider;
        return row;
    }
}
