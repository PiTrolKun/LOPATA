using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Tests;

[TestClass]
public sealed class DenoQualityOptionsTests
{
    [STATestMethod]
    public void DialogCombinesIndependentOptionsAndSelectsOneDetailLevel()
    {
        foreach (var language in new[] { "ru", "en" })
        {
            var dialog = Create(language, DenoQuality.Primary | DenoQuality.Kandinsky);
            var choices = Walk(dialog).OfType<CheckBox>().ToArray();
            Assert.AreEqual(6, choices.Length);
            Assert.AreEqual(2, choices.Count(x => x.IsChecked == true));
            foreach (var choice in choices)
            {
                var help = AutomationProperties.GetHelpText(choice);
                Assert.IsFalse(string.IsNullOrWhiteSpace(help) || help.StartsWith("DenoQuality.", StringComparison.Ordinal));
                Assert.IsTrue(Walk(choice).OfType<TextBlock>().Any(label => label.Text == help));
            }
            Get<CheckBox>(dialog, "Motion").IsChecked = true;
            Get<CheckBox>(dialog, "DenseFinish").IsChecked = true;
            var light = Get<CheckBox>(dialog, "LightDetail");
            var high = Get<CheckBox>(dialog, "Background");
            high.IsChecked = true;
            light.IsChecked = true;
            Assert.IsFalse(high.IsChecked == true);
            high.IsChecked = true;
            Assert.IsFalse(light.IsChecked == true);
            Assert.AreEqual(DenoQuality.Primary | DenoQuality.Kandinsky, dialog.Value);
            Assert.IsTrue(Confirm(dialog, "Apply"));
            Assert.AreEqual(DenoQuality.Primary | DenoQuality.Kandinsky | DenoQuality.Motion |
                DenoQuality.DenseFinish | DenoQuality.Background, dialog.Value);
        }
    }

    [STATestMethod]
    public void CancelKeepsSelectionAndDescriptionHasNoPerformerOption()
    {
        var original = DenoQuality.DenseFinish | DenoQuality.Motion;
        var dialog = Create("ru", original, false);
        Assert.AreEqual(5, Walk(dialog).OfType<CheckBox>().Count());
        Assert.IsFalse(Walk(dialog).Any(node => AutomationProperties.GetAutomationId(node) == "Test.LightDetail"));
        Assert.IsTrue(Get<Button>(dialog, "Cancel").IsCancel);
        Click(dialog, "Reset");
        Assert.IsFalse(Walk(dialog).OfType<CheckBox>().Any(item => item.IsChecked == true));
        Assert.IsFalse(Confirm(dialog, "Cancel"));
        Assert.AreEqual(original, dialog.Value);
        var cleared = Create("en", original, false);
        Click(cleared, "Reset");
        Assert.IsTrue(Confirm(cleared, "Apply"));
        Assert.AreEqual(DenoQuality.None, cleared.Value);
    }

    private static DenoQualityWindow Create(string code, DenoQuality input, bool performer = true)
    {
        var language = new LocalizationService();
        language.Load(code);
        return new DenoQualityWindow(key => language.T(key), "Test", input, performer)
        {
            Opacity = 0, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -16000, Top = -16000
        };
    }

    private static bool Confirm(DenoQualityWindow dialog, string key)
    {
        var button = Get<Button>(dialog, key);
        dialog.Loaded += (_, _) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return dialog.ShowDialog() == true;
    }

    private static void Click(Window dialog, string key) =>
        Get<Button>(dialog, key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Get<T>(Window root, string key) where T : FrameworkElement =>
        Walk(root).OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == "Test." + key);

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Walk(child)) yield return item;
    }
}
