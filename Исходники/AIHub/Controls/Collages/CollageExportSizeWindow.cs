using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.Collages;
using Size = System.Windows.Size;

namespace AIHub.Controls.Collages;

internal sealed class CollageExportSizeWindow : Window
{
    internal int? LongEdge { get; private set; }

    internal CollageExportSizeWindow(Func<string, string> localize, Size bounds, int? current)
    {
        string T(string key) => localize("Collage." + key);
        MusicWishUi.PrepareWindow(this, T("ExportSizeTitle"), "Collage.ExportSizeDialog", 440);
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(MusicWishUi.Text(T("LongEdge")));
        var limit = CollageDocument.ExportLongEdgeLimit(bounds);
        var input = new ExampleTextInput(T("LongEdge"), T("AutomaticSize"), "Collage.LongEdge");
        input.Input.Text = current is { } edge ? Math.Min(edge, limit).ToString(CultureInfo.CurrentCulture) : "";
        panel.Children.Add(input);
        var dimensions = MusicWishUi.Text("");
        AutomationProperties.SetAutomationId(dimensions, "Collage.ExportSize");
        panel.Children.Add(dimensions);
        var apply = MusicWishUi.Button(localize("Music.Wishes.Apply"), "Collage.ExportSize.Apply", () => DialogResult = true);
        apply.IsDefault = true;
        var cancel = MusicWishUi.Button(localize("Music.Wishes.Cancel"), "Collage.ExportSize.Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        var footer = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        footer.Children.Add(apply);
        footer.Children.Add(cancel);
        panel.Children.Add(footer);
        Content = panel;

        input.Input.TextChanged += (_, _) => Refresh();
        Loaded += (_, _) => { input.Input.Focus(); input.Input.SelectAll(); };
        Refresh();

        void Refresh()
        {
            var value = input.Input.Text.Trim();
            var valid = int.TryParse(value, out var length) && length >= CollageDocument.MinEdge && length <= limit;
            apply.IsEnabled = valid || value.Length == 0;
            LongEdge = valid ? length : null;
            var size = CollageDocument.ExportSize(bounds, LongEdge);
            dimensions.Text = apply.IsEnabled
                ? string.Format(CultureInfo.CurrentCulture, T("ExportSize"), size.Width, size.Height)
                : string.Format(CultureInfo.CurrentCulture, T("SizeRange"), CollageDocument.MinEdge, limit);
        }
    }
}
