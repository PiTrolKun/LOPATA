using AIHub.Services.Reports;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls;

// The built-in check uses an isolated demo and unshown controls, never the main window's permissions.
internal static class ReportUiChecks
{
    internal static bool Verify()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return false;
        var reminder = new ReportReminder();
        var later = TimeSpan.FromMinutes(10);
        if (!reminder.Due(TimeSpan.Zero, false, true, false)) return false;
        reminder.Dismiss(TimeSpan.Zero);
        if (reminder.Due(later - TimeSpan.FromSeconds(1), false, true, false) ||
            !reminder.Due(later, false, true, false) ||
            reminder.Due(later, true, true, false) ||
            reminder.Due(later, false, false, false) ||
            reminder.Due(later, false, true, true)) return false;

        var header = new HeaderResourceMonitor();
        var indicator = header.ReportsButton;
        foreach (var state in Enum.GetValues<ReportActivity>())
        {
            indicator.Present(state, state.ToString());
            if ((indicator.Arrows.Visibility == Visibility.Visible) != (state == ReportActivity.Sending) ||
                indicator.Spade.Visibility == indicator.Arrows.Visibility ||
                AutomationProperties.GetName(indicator) != state.ToString() || !indicator.Focusable) return false;
        }

        var temp = Directory.CreateTempSubdirectory("Lopata-report-ui-");
        try
        {
            using var demo = ReportCenter.CreateDemo(temp.FullName);
            var parent = new Window();
            var dialog = new ReportWindow(parent, key => key, demo, true, (_, _) => { });
            try
            {
                var customize = dialog.Panel.Actions.Children.OfType<Button>()
                    .Single(item => AutomationProperties.GetAutomationId(item) == "Reports.Customize");
                customize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var checks = Elements(dialog.Panel.Body).OfType<CheckBox>().ToList();
                return checks.Count == 6 && checks.All(box => box.IsChecked == false) &&
                    checks.Select(AutomationProperties.GetAutomationId).Distinct().Count() == 6 &&
                    !demo.Choice.Decided && demo.Choice.InstallId == null && demo.Preview().Length == 0;
            }
            finally
            {
                dialog.Close();
                parent.Close();
            }
        }
        finally { temp.Delete(true); }
    }

    private static IEnumerable<DependencyObject> Elements(DependencyObject owner)
    {
        foreach (var element in LogicalTreeHelper.GetChildren(owner).OfType<DependencyObject>())
        {
            yield return element;
            foreach (var child in Elements(element)) yield return child;
        }
    }
}
