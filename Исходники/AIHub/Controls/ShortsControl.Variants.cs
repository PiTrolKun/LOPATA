using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.Shorts;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed partial class ShortsControl
{
    private readonly ShortsDice _dice = new();
    private string? _publishedJob;
    private readonly TextBox _number = new()
    {
        IsReadOnly = true, BorderThickness = new(0), Background = System.Windows.Media.Brushes.Transparent,
        FontWeight = FontWeights.SemiBold, FontSize = 20, MinWidth = 94, TextAlignment = TextAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center, Padding = new(2)
    };

    private FrameworkElement BuildRoll()
    {
        var panel = new StackPanel { Width = 342, Margin = new(0, 0, 0, 12) };
        AutomationProperties.SetAutomationId(_dice, "Shorts.Dice");
        AutomationProperties.SetAutomationId(_number, "Shorts.Roll");
        _number.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        panel.Children.Add(_dice);
        var row = Row();
        row.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        var title = Label("Shorts.Number");
        AutomationProperties.SetLabeledBy(_number, title);
        row.Children.Add(title);
        row.Children.Add(_number);
        panel.Children.Add(row);
        return panel;
    }

    private void ShowRoll(ShortsJob? job, bool animate = false)
    {
        _publishedJob = job?.Published == true ? job.Id : null;
        var digits = job?.Roll is { } roll && ShortsRoulette.Valid(roll)
            ? roll.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        _number.Text = digits.Length == 0 ? "—" : digits;
        _number.ToolTip = digits.Length == 0 ? null : _localize("Shorts.NumberHint");
        _dice.Show(digits, animate);
    }
}
