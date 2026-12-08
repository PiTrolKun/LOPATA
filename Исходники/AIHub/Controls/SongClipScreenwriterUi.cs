using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using RadioButton = System.Windows.Controls.RadioButton;
using TreeView = System.Windows.Controls.TreeView;

namespace AIHub.Controls;

internal static class SongClipScreenwriterUi
{
    internal static ResourceDictionary ChoiceResources() =>
        new() { Source = new Uri("/AIHub;component/Controls/VideoPreparationResources.xaml", UriKind.Relative) };

    internal static void ThemeChoice(RadioButton radio)
    {
        radio.SetResourceReference(FrameworkElement.StyleProperty, "VideoPreparationChoice");
        radio.Padding = new(8, 5, 8, 5);
    }

    internal static void ThemeTree(TreeView tree)
    {
        tree.Resources.MergedDictionaries.Add(
            new() { Source = new Uri("/AIHub;component/Controls/ImageLayers/ImageLayersResources.xaml", UriKind.Relative) });
        tree.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "PanelBrush");
    }

    internal static Window Dialog(Window owner, string title, double width)
    {
        var window = new Window();
        PromptDialogUi.Configure(window, owner, title);
        window.Width = width;
        window.MinWidth = Math.Min(width, 360);
        window.MinHeight = 0;
        window.SizeToContent = SizeToContent.Height;
        window.ResizeMode = ResizeMode.NoResize;
        window.ShowInTaskbar = false;
        window.MaxHeight = SystemParameters.WorkArea.Height * .9;
        window.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        window.SourceInitialized += (_, _) =>
        {
            if (window.Background is SolidColorBrush brush)
            {
                var c = brush.Color;
                Services.WindowTitleBarThemeService.Apply(window, .2126 * c.R + .7152 * c.G + .0722 * c.B < 128);
            }
        };
        return window;
    }

    internal static Window Notice(Window owner, string title, string message, string confirm)
    {
        var window = Dialog(owner, title, 590);
        AutomationProperties.SetAutomationId(window, "SongClip.Screenwriter.NoticeWindow");
        var panel = new DockPanel { Margin = new(20) };
        var ok = PromptDialogUi.Button(confirm, () => window.DialogResult = true, primary: true);
        ok.IsDefault = true;
        ok.IsCancel = true;
        ok.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        ok.Margin = new(0, 14, 0, 0);
        DockPanel.SetDock(ok, Dock.Bottom);
        panel.Children.Add(ok);
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.WrapWithOverflow };
        AutomationProperties.SetAutomationId(text, "SongClip.Screenwriter.NoticeText");
        panel.Children.Add(new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        window.Content = panel;
        return window;
    }
}
