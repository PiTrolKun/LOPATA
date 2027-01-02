using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.Reports;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ReportUiTests
{
    [STATestMethod]
    public void StandUsesOnlyFictionalControlsAndHonorsReminders() => Assert.IsTrue(ReportUiChecks.Verify());

    [STATestMethod]
    [DataRow("ru", true)]
    [DataRow("en", false)]
    public void ConsentAndEditingApplyOnlySavedChoices(string lang, bool dark) => OnUi(async () =>
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-report-dialog-");
        var owner = new Window();
        MainWindow.ApplyShellColors(owner.Resources, dark);
        var labels = new LocalizationService();
        labels.Load(lang);
        try
        {
            using var center = ReportCenter.CreateDemo(temp.FullName);
            ReportWindow Dialog(bool intro) => new(owner, labels.T, center, intro, (_, _) => { });
            foreach (var state in Enum.GetValues<ReportActivity>())
                Assert.AreNotEqual("Reports.State." + state, labels.T("Reports.State." + state));
            var dialog = Dialog(true);
            Assert.AreEqual(labels.T("Reports.Title"), dialog.Title);
            Assert.AreEqual(dark, ((SolidColorBrush)dialog.Background).Color.R < 128);
            dialog.Close();
            Assert.IsFalse(center.Choice.Decided);
            Assert.IsNull(center.Choice.InstallId);
            dialog = Dialog(true);
            Click(dialog, "Accept");
            await Complete(dialog);
            Assert.AreEqual(ReportFlags.Basic, center.Choice.Flags);
            Assert.AreEqual("", center.Choice.Alias);
            Assert.IsNotNull(center.Choice.InstallId);
            dialog = Dialog(false);
            try
            {
                var oldCode = center.Choice.InstallId;
                Click(dialog, "Reset");
                await Complete(dialog);
                Assert.AreNotEqual(oldCode, center.Choice.InstallId);
                var timings = Find<CheckBox>(dialog, "Allow.Timings");
                Assert.IsFalse(timings.IsChecked);
                timings.IsChecked = true;
                timings.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Find<TextBox>(dialog, "Alias").Text = "=test";
                Click(dialog, "Save");
                Assert.AreEqual(labels.T("Reports.AliasInvalid"), dialog.Panel.Notice.Text);
                Assert.AreEqual(ReportFlags.Basic, center.Choice.Flags);
                Find<TextBox>(dialog, "Alias").Text = "Example_1";
                Click(dialog, "Preview");
                Click(dialog, "Options");
                Assert.AreEqual("Example_1", Find<TextBox>(dialog, "Alias").Text);
                Assert.AreEqual("", center.Choice.Alias);
                Click(dialog, "Save");
                await Complete(dialog);
                Assert.AreEqual(ReportFlags.All, center.Choice.Flags);
                Assert.AreEqual("Example_1", center.Choice.Alias);
                Click(dialog, "DisableAll");
                await Complete(dialog);
                Assert.AreEqual(new ReportChoice(true, ReportFlags.None, "", null), center.Choice);
            }
            finally { dialog.Close(); }
        }
        finally { owner.Close(); temp.Delete(true); }
    });

    [STATestMethod]
    public void OfflineDemoShowsFictionalTransferAndDiscardsSessionOnClose() => OnUi(async () =>
    {
        var owner = new Window();
        var states = new HashSet<ReportActivity>();
        var dialog = new ReportWindow(owner, key => key, null, false, (state, _) => states.Add(state));
        try
        {
            Assert.IsFalse(dialog.IsDemo);
            Click(dialog, "Demo");
            Assert.IsTrue(dialog.IsDemo);
            Click(dialog, "Accept");
            await Complete(dialog);
            Click(dialog, "Simulate");
            await Complete(dialog);
            Assert.IsTrue(states.Contains(ReportActivity.Collecting));
            Assert.IsTrue(states.Contains(ReportActivity.Sending));
            Assert.IsTrue(states.Contains(ReportActivity.Delivered));
            var packet = Find<TextBox>(dialog, "Packet").Text;
            StringAssert.Contains(packet, "packetId");
            Assert.IsFalse(packet.Contains("timings"));
            Click(dialog, "History");
            Click(dialog, "ClearHistory");
            await Complete(dialog);
            Assert.IsFalse(Find<Button>(dialog, "ClearHistory").IsEnabled);
        }
        finally { dialog.Close(); owner.Close(); }
        Assert.IsFalse(dialog.IsDemo);
    });

    [STATestMethod]
    public void NetworkAndReportsStayAdjacentAtBothWidths()
    {
        var monitor = new HeaderResourceMonitor();
        foreach (var width in new[] { 214d, 1240d })
        {
            var size = new Size(width, 54);
            monitor.Measure(size);
            monitor.Arrange(new Rect(size));
            monitor.UpdateLayout();
            var sender = monitor.ReportsButton;
            var network = monitor.NetworkMetric;
            var senderX = sender.TranslatePoint(new Point(), monitor).X;
            var networkX = network.TranslatePoint(new Point(), monitor).X;
            Assert.IsTrue(senderX + sender.ActualWidth <= width + 1);
            Assert.IsTrue(network.ActualWidth >= 90);
            Assert.AreEqual(2d, senderX - networkX - network.ActualWidth, 1d);
            Assert.AreEqual(width < 300, monitor.MetricScroll.ScrollableWidth > 0);
        }
    }

    [STATestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void DiagnosticsOpensOptionsDirectlyInOfflineBuild(string lang) => OnUi(async () =>
    {
        var labels = new LocalizationService();
        labels.Load(lang);
        var panel = new ReportPanel(labels.T, null, (_, _) => { }, inline: true);
        try
        {
            Assert.IsTrue(panel.IsDemo);
            Assert.AreEqual(6, Elements(panel).OfType<CheckBox>().Count());
            Assert.IsFalse(Elements(panel).OfType<ScrollViewer>().Any());
            Assert.IsFalse(Elements(panel).OfType<TextBlock>().Any(x => x.Text.StartsWith("Reports.")));
            Assert.AreEqual("", Find<TextBox>(panel, "Alias").Text);
            Find<CheckBox>(panel, "Allow.Errors").IsChecked = true;
            Click(panel, "Save");
            await Complete(panel);
            Assert.IsTrue(Find<CheckBox>(panel, "Allow.Errors").IsChecked);
            Click(panel, "Preview");
            Assert.IsFalse(Elements(panel).OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "Reports.Close"));
            Click(panel, "History");
            Click(panel, "Options");
            Assert.IsTrue(Find<CheckBox>(panel, "Allow.Errors").IsChecked);
            Assert.IsFalse(Find<CheckBox>(panel, "Allow.Timings").IsChecked);
        }
        finally { panel.EndSession(); }
        Assert.IsFalse(panel.IsDemo);
    });

    [STATestMethod]
    public void SavedPermissionsSyncAcrossViewsWithoutApplyingDrafts() => OnUi(async () =>
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-report-shared-");
        try
        {
            using var center = ReportCenter.CreateDemo(temp.FullName);
            var first = new ReportPanel(key => key, center, (_, _) => { }, inline: true);
            var second = new ReportPanel(key => key, center, (_, _) => { }, inline: false);
            try
            {
                Find<TextBox>(first, "Alias").Text = "Example_2";
                Find<CheckBox>(first, "Allow.Timings").IsChecked = true;
                Assert.IsFalse(center.Choice.Decided);
                Assert.IsFalse(Find<CheckBox>(second, "Allow.Timings").IsChecked);
                Click(first, "Save");
                await Complete(first);
                Assert.AreEqual(ReportFlags.Timings, center.Choice.Flags);
                Assert.AreEqual("Example_2", Find<TextBox>(second, "Alias").Text);
                Assert.IsTrue(Find<CheckBox>(second, "Allow.Timings").IsChecked);
                Find<CheckBox>(first, "Allow.Usage").IsChecked = true;
                Click(second, "DisableAll");
                await Complete(second);
                Assert.IsTrue(Elements(first).OfType<CheckBox>().All(x => x.IsChecked == false));
                Assert.AreEqual("", Find<TextBox>(first, "Alias").Text);
                Assert.AreEqual(ReportFlags.None, center.Choice.Flags);
            }
            finally { first.EndSession(); second.EndSession(); }
        }
        finally { temp.Delete(true); }
    });

    private static Task Complete(ReportWindow dialog) => Complete(dialog.Panel);
    private static async Task Complete(ReportPanel dialog)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!dialog.Actions.IsEnabled) await Task.Delay(20, limit.Token);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void OnUi(Func<Task> action)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var task = dispatcher.InvokeAsync(action).Task.Unwrap();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var timeout = limit.Token.Register(() => frame.Continue = false);
        _ = task.ContinueWith(_ => dispatcher.InvokeAsync(() => frame.Continue = false), TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        Assert.IsTrue(task.IsCompleted, "Dialog did not finish in time.");
        task.GetAwaiter().GetResult();
    }

    private static T Find<T>(DependencyObject dialog, string key) where T : FrameworkElement
        => Elements(dialog).OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == "Reports." + key);

    private static void Click(DependencyObject dialog, string key)
        => Find<Button>(dialog, key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static IEnumerable<DependencyObject> Elements(DependencyObject parent)
    {
        foreach (var item in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return item;
            foreach (var child in Elements(item)) yield return child;
        }
    }
}
