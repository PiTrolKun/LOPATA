using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.VideoPreparation;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal static class VideoReferenceDescriptionsWindow
{
    internal static VideoReferenceDescription[]? Resolve(FrameworkElement owner, Func<string, string> localize,
        VideoReferenceDescription[] original, bool required = false, int maximumLength = int.MaxValue)
    {
        var groups = VideoReferenceDescriptions.Find(original);
        if (groups.Length == 0) return original;
        string T(string key) => localize("VideoRefCheck." + key);
        string Format(string key, params object[] values) =>
            string.Format(CultureInfo.CurrentCulture, T(key), values);

        var automatic = VideoReferenceDescriptions.Split(original, n => Format("Variant", n));
        var window = new Window
        {
            Owner = Window.GetWindow(owner), Title = T("Title"), Width = 680, SizeToContent = SizeToContent.Height,
            MaxHeight = SystemParameters.WorkArea.Height, MinWidth = 470, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        window.SetResourceReference(Window.ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(window, "VideoRefCheck.Dialog");
        var layout = new DockPanel { Margin = new Thickness(18) };
        var summary = new TextBlock { Text = T("Explanation"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(summary, Dock.Top); layout.Children.Add(summary);
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer);
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) };
        footer.Children.Add(feedback);
        var actions = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        footer.Children.Add(actions);
        Button Action(string key, Action action)
        {
            var button = new Button { Content = T(key), Margin = new Thickness(8, 8, 0, 0) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "SettingsActionButtonStyle");
            AutomationProperties.SetAutomationId(button, "VideoRefCheck." + key);
            button.Click += (_, _) => action();
            actions.Children.Add(button);
            return button;
        }

        var rows = new StackPanel();
        var editors = new List<(int Index, TextBox Input)>();
        for (var group = 0; group < groups.Length; group++)
        {
            rows.Children.Add(new TextBlock { Text = Format("Group", group + 1), FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 4) });
            foreach (var index in groups[group])
            {
                var name = Format("Reference", index + 1, original[index].Name);
                rows.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
                var field = new TextBox { Text = original[index].Text, IsReadOnly = true, AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap, MaxLength = maximumLength, MaxHeight = 120,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 2, 0, 8) };
                AutomationProperties.SetName(field, name);
                editors.Add((index, field));
                rows.Children.Add(field);
            }
        }
        layout.Children.Add(new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        VideoReferenceDescription[]? result = null;
        Button? apply = null;
        void Select(bool split)
        {
            foreach (var (index, input) in editors)
            {
                input.IsReadOnly = split;
                input.Text = (split ? automatic : original)[index].Text;
            }
            feedback.Text = T(split ? "Preview" : "ManualHint");
            apply!.IsEnabled = true;
            if (!split) { editors[0].Input.Focus(); editors[0].Input.SelectAll(); }
        }
        Action("Manual", () => Select(split: false));
        var split = Action("Automatic", () => Select(split: true));
        split.IsEnabled = automatic.All(entry => entry.Text.Length <= maximumLength);
        if (!split.IsEnabled) feedback.Text = T("ManualOnly");
        apply = Action("Apply", () =>
        {
            var updated = original.ToArray();
            foreach (var (index, input) in editors)
                updated[index] = original[index] with { Text = input.Text };
            if (updated.Any(entry => entry.Text.Length > maximumLength || required && string.IsNullOrWhiteSpace(entry.Text))
                || VideoReferenceDescriptions.Find(updated).Length > 0)
            {
                feedback.Text = T("Unresolved");
                return;
            }
            result = updated;
            window.DialogResult = true;
        });
        apply.IsEnabled = false;
        var cancel = new Button { Content = localize("Common.Cancel"), IsCancel = true, Margin = new Thickness(8, 8, 0, 0) };
        cancel.SetResourceReference(FrameworkElement.StyleProperty, "SettingsActionButtonStyle");
        actions.Children.Add(cancel);
        window.Content = layout;
        return window.ShowDialog() == true ? result : null;
    }
}
