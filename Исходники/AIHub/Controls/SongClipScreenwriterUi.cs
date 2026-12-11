using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services.SongClip;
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

    internal static SongClipScreenwriterChoice? PickModel(Window owner, Func<string, string> text, bool russian,
        string message, string confirm, string cancel, string? exclude = null)
    {
        var choices = SongClipScreenwriterChoice.All.Where(choice => choice.Id != exclude).ToArray();
        if (choices.Length == 0) return null;
        var window = Dialog(owner, text("Title"), 690);
        AutomationProperties.SetAutomationId(window, "SongClip.Screenwriter.ModelChoice");
        window.Resources.MergedDictionaries.Add(ChoiceResources());
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) });
        var caption = new TextBlock { Text = text("Benchmark"), FontSize = 12, Margin = new(0, 0, 0, 5) };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        panel.Children.Add(caption);
        var group = Guid.NewGuid().ToString("N");
        var selected = choices[0];
        foreach (var choice in choices)
        {
            var item = new StackPanel();
            var title = choice.Name + (exclude is null && choice == choices[0] ? " · " + text("Default") : "");
            item.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            item.Children.Add(new TextBlock
            {
                Text = (russian ? choice.TimeRu : choice.TimeEn) + " · " + (russian ? choice.FindingRu : choice.FindingEn),
                TextWrapping = TextWrapping.Wrap
            });
            var option = new RadioButton { Content = item, GroupName = group, IsChecked = choice == selected, Margin = new(0, 6, 0, 6) };
            ThemeChoice(option);
            AutomationProperties.SetName(option, title);
            option.Checked += (_, _) => selected = choice;
            panel.Children.Add(option);
        }
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new(0, 10, 0, 0) };
        var ok = PromptDialogUi.Button(confirm, () => window.DialogResult = true, primary: true);
        ok.IsDefault = true;
        AutomationProperties.SetAutomationId(ok, "SongClip.Screenwriter.ConfirmModel");
        actions.Children.Add(ok);
        var dismiss = PromptDialogUi.Button(cancel, () => window.DialogResult = false);
        dismiss.IsCancel = true;
        actions.Children.Add(dismiss);
        panel.Children.Add(actions);
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return window.ShowDialog() == true ? selected : null;
    }
}
