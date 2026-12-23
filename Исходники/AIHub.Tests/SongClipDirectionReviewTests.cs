using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipDirectionReviewTests
{
    private static T? Find<T>(DependencyObject root, string suffix) where T : FrameworkElement =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .SingleOrDefault(item => AutomationProperties.GetAutomationId(item) == "SongClip.DirRef." + suffix);

    [STATestMethod]
    [DataRow("ru", "performer", "Исполнительница", true, false)]
    [DataRow("en", "object", "A motorcycle", true, false)]
    [DataRow("ru", "", "Уточнить", false, false)]
    [DataRow("en", "world", "", false, false)]
    [DataRow("ru", "world", "", false, true)]
    public void OneNoticeBeforeNewWorkCanCommitOrOpenTheIncompleteCard(
        string language, string kind, string text, bool ready, bool complete)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = new SongClipProject
        {
            Name = "Лето",
            Model = H3MusicRunner.ModelId,
            Settings = SongClipProject.DefaultDenoSettings(),
            Reference = "view.png",
            References = [new("view.png", kind, text), new("river.png", "world", "River")]
        };
        store.Save(project);
        foreach (var reference in project.References)
            SongClipDirectionUiTests.Picture(store.Resolve(project.Id, reference.File));
        var locale = new LocalizationService();
        locale.Load(language);
        var view = new SongClipControl(locale.T, store);
        view.OpenProject(project.Id);
        var host = new Window
        {
            Content = view,
            Width = 1080,
            Height = 680,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = -30000,
            ShowActivated = false,
            ShowInTaskbar = false
        };
        var timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(20) };
        int notices = 0, forms = 0;
        Exception? error = null;
        timer.Tick += (_, _) =>
        {
            if (host.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible) is not { } child) return;
            try
            {
                if (child is SongClipDirectionReferenceWindow)
                {
                    forms++;
                    Assert.AreEqual(text, Find<TextBox>(child, "Description")!.Text);
                    var type = (ComboBoxItem)Find<ComboBox>(child, "Category")!.SelectedItem;
                    Assert.AreEqual(kind, (string)type.Tag);
                    Assert.IsFalse(Find<Button>(child, "Save")!.IsEnabled);
                    if (complete)
                    {
                        Find<TextBox>(child, "Description")!.Text = "Летний луг";
                        child.Dispatcher.BeginInvoke(() =>
                        {
                            if (child.OwnedWindows.Count == 0) return;
                            var analysis = child.OwnedWindows[0];
                            if (Find<Button>(analysis, "No") is { } no)
                                no.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            else analysis.Close();
                        });
                        Find<Button>(child, "Save")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (child.IsVisible) child.Close();
                    }
                    else Find<Button>(child, "Cancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return;
                }
                notices++;
                Assert.AreEqual("SongClip.DirRef.Review", AutomationProperties.GetAutomationId(child));
                Assert.AreEqual(ready, Find<Button>(child, "Review.Continue") is not null);
                Find<Button>(child, ready ? "Review.Continue" : "Review.Open")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception problem) { error = problem; child.Close(); }
        };
        Task<bool> Review() => (Task<bool>)typeof(SongClipControl)
            .GetMethod("ResolveStartReferencesAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(view, null)!;
        try
        {
            host.Show();
            Assert.AreEqual(0, host.OwnedWindows.Count);
            Assert.IsTrue(Find<Button>(view, "Open")!.IsEnabled);
            timer.Start();
            var result = Review();
            Assert.IsNull(error, error?.ToString());
            Assert.IsTrue(result.IsCompleted);
            Assert.AreEqual(ready, result.GetAwaiter().GetResult());
            Assert.AreEqual(ready ? 0 : 1, forms);
            var saved = store.Load(project.Id);
            if (ready || complete)
            {
                Assert.IsTrue(Review().GetAwaiter().GetResult());
                Assert.IsTrue(saved.NewDirection);
                Assert.IsTrue(saved.References!.All(r => r.Direction is not null));
                Assert.AreEqual(kind, saved.References![0].Direction!.Category);
                Assert.AreEqual(complete ? "Летний луг" : text, saved.References[0].Description);
                Assert.AreEqual("River", saved.References[1].Description);
                Assert.IsTrue(saved.References.All(item => item.Direction!.Reading is null));
                SongClipReferences.ValidateNewAttempt(view.SelectStartAttempt());
            }
            else CollectionAssert.AreEqual(project.References, saved.References!);
            Assert.AreEqual(1, notices);
        }
        finally { timer.Stop(); host.Close(); }
    }
}
