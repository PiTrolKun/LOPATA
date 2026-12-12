using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

internal sealed class DenoQualityWindow : Window
{
    private readonly Dictionary<DenoQuality, CheckBox> _options = [];

    internal DenoQuality Value { get; private set; }

    internal DenoQualityWindow(Func<string, string> localize, string id, DenoQuality value, bool supportsPerformer = true)
    {
        MusicWishUi.PrepareWindow(this, localize("DenoQuality.Title"), id + ".Dialog", 766);
        Value = value;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        MaxWidth = SystemParameters.WorkArea.Width * .96;
        MaxHeight = SystemParameters.WorkArea.Height * .92;
        MinHeight = 0;
        MinWidth = Math.Min(400, MaxWidth);

        var root = new DockPanel { Margin = new(20, 14, 20, 14) };
        var frame = new Border { Child = root, BorderThickness = new(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        Content = frame;

        var heading = new DockPanel { Margin = new(0, 0, 0, 6), Background = System.Windows.Media.Brushes.Transparent };
        var close = ActionButton("×", "Close", Close);
        close.MinHeight = 30;
        close.Padding = new(9, 2, 9, 2);
        AutomationProperties.SetName(close, localize("Common.Close"));
        DockPanel.SetDock(close, Dock.Right);
        heading.Children.Add(close);
        heading.Children.Add(Label(Title, 20, true));
        heading.MouseLeftButtonDown += (_, e) => { if (!close.IsMouseOver && e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragMove(); };
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);

        var actions = new DockPanel { Margin = new(0, 12, 0, 0) };
        var reset = ActionButton(localize("DenoQuality.Reset"), "Reset", () =>
        {
            foreach (var toggle in _options.Values) toggle.IsChecked = false;
        });
        DockPanel.SetDock(reset, Dock.Left);
        actions.Children.Add(reset);
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = ActionButton(localize("Common.Cancel"), "Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        var apply = ActionButton(localize("DenoQuality.Apply"), "Apply", () =>
        {
            Value = DenoQuality.None;
            foreach (var (option, toggle) in _options)
                if (toggle.IsChecked == true) Value |= option;
            DialogResult = true;
        });
        apply.IsDefault = true;
        apply.Content = new TextBlock { Text = localize("DenoQuality.Apply"), Foreground = System.Windows.Media.Brushes.White };
        apply.Margin = new(8, 0, 0, 0);
        apply.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
        actions.Children.Add(buttons);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);

        var list = new StackPanel { Margin = new(0, 0, 6, 0) };
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list
        });
        list.Children.Add(Label(localize("DenoQuality.Hint"), 14));
        Add(DenoQuality.Primary, "Primary");
        Add(DenoQuality.Kandinsky, "Kandinsky");
        var section = Label(localize("DenoQuality.Experimental"), 16, true);
        section.Margin = new(0, 14, 0, 0);
        list.Children.Add(section);
        list.Children.Add(Label(localize("DenoQuality.Measurements"), 13));
        Add(DenoQuality.Motion, "Motion");
        Add(DenoQuality.DenseFinish, "DenseFinish");
        if (supportsPerformer) Add(DenoQuality.LightDetail, "LightDetail");
        Add(DenoQuality.Background, "Background");

        Button ActionButton(string caption, string key, Action action)
        {
            var button = new Button { Content = caption, HorizontalContentAlignment = HorizontalAlignment.Center };
            AutomationProperties.SetAutomationId(button, id + "." + key);
            AutomationProperties.SetName(button, caption);
            button.Click += (_, _) => action();
            return button;
        }

        void Add(DenoQuality option, string key)
        {
            var title = localize("DenoQuality." + key);
            var hint = localize("DenoQuality." + key + "Hint");
            if (supportsPerformer && option == DenoQuality.Background)
                hint += " " + localize("DenoQuality.BackgroundReplacesLight");
            var body = new StackPanel();
            body.Children.Add(Label(title, 15, true));
            var description = Label(hint, 13);
            description.Margin = new(0, 3, 0, 0);
            body.Children.Add(description);
            var toggle = new CheckBox { Content = body, IsChecked = value.HasFlag(option) };
            AutomationProperties.SetAutomationId(toggle, id + "." + key);
            AutomationProperties.SetName(toggle, title);
            AutomationProperties.SetHelpText(toggle, hint);
            _options.Add(option, toggle);
            var row = new Border
            {
                Padding = new(12, 8, 12, 8), Margin = new(0, 7, 0, 0),
                CornerRadius = new(8), BorderThickness = new(1), Child = toggle
            };
            row.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            void UpdateBorder() => row.SetResourceReference(Border.BorderBrushProperty,
                toggle.IsChecked == true ? "AccentBrush" : "LineBrush");
            UpdateBorder();
            toggle.Checked += (_, _) =>
            {
                UpdateBorder();
                var other = option switch
                {
                    DenoQuality.LightDetail => DenoQuality.Background,
                    DenoQuality.Background => DenoQuality.LightDetail,
                    _ => DenoQuality.None
                };
                if (_options.TryGetValue(other, out var opposite)) opposite.IsChecked = false;
            };
            toggle.Unchecked += (_, _) => UpdateBorder();
            list.Children.Add(row);
        }
    }

    private static TextBlock Label(string text, double size, bool heading = false)
    {
        var label = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, heading ? "TextPrimaryBrush" : "TextSecondaryBrush");
        return label;
    }
}
