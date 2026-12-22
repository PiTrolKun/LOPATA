using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipDirectionReferenceUiTests
{
    [STATestMethod]
    [DataRow("ru", "No")]
    [DataRow("en", "Yes")]
    public void QuestionFollowsExplicitSaveAndCancelPreservesGroupInput(string language, string decision)
    {
        var localizer = new LocalizationService();
        localizer.Load(language);
        using var files = new MusicProjectTests.Files();
        var form = new SongClipDirectionReferenceWindow(null, localizer.T, files.Root + "/unused.jpg",
            new("", "performer", "") { CharacterId = "library", CharacterImageId = "photo" }, [], false)
        {
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Top = -30000, Left = -30000
        };
        var save = Find<Button>(form, "Save");
        Assert.IsFalse(save.IsEnabled);
        Find<TextBox>(form, "Description").Text = "Гость на правом краю снимка.";
        Set(form, "Category", "support");
        Set(form, "Layout", "group");
        Assert.IsFalse(Find<ComboBox>(form, "Gender").IsEnabled);
        Find<TextBox>(form, "Subjects").Text = "3";
        Set(form, "GroupPart", "right");
        Assert.IsTrue(Find<ComboBox>(form, "Gender").IsEnabled);
        Set(form, "Gender", "male");
        Set(form, "Trait.face", "strict");
        Assert.IsTrue(save.IsEnabled);
        Assert.IsFalse(form.Analyze);
        Assert.IsNull(form.Saved.Direction);
        Assert.AreEqual(0, form.OwnedWindows.Count);
        Exception? error = null;
        int questions = 0;
        void Respond(string answer)
        {
            if (form.OwnedWindows.Count != 1) return;
            var question = form.OwnedWindows[0];
            try
            {
                questions++;
                Find<Button>(question, answer).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { error = ex; question.Close(); }
        }
        form.ContentRendered += (_, _) =>
        {
            try
            {
                form.Dispatcher.BeginInvoke(() => Respond("Cancel"));
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (form.Saved.Direction is not null || !form.IsVisible) return;
                form.Dispatcher.BeginInvoke(() => Respond(decision));
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { error = ex; }
            finally { if (form.IsVisible) form.Close(); }
        };
        var saved = form.ShowDialog();
        Assert.IsNull(error, error?.ToString());
        Assert.IsTrue(saved);
        Assert.AreEqual(2, questions);
        Assert.AreEqual(decision == "Yes", form.Analyze);
        Assert.AreEqual("library", form.Saved.CharacterId);
        Assert.AreEqual("photo", form.Saved.CharacterImageId);
        Assert.AreEqual("Гость на правом краю снимка.", form.Saved.Description);
        Assert.AreEqual("right", form.Saved.Direction!.GroupPart);
        Assert.AreEqual("strict", form.Saved.Direction.Traits!.Values["face"]);
        Assert.AreEqual("male", form.Saved.Direction.Gender);
        Assert.IsFalse(form.Saved.Direction.CanSing);
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .Single(element => AutomationProperties.GetAutomationId(element) == SongClipDirectionReferenceWindow.Prefix + id);

    private static void Set(Window form, string key, string value)
    {
        var field = Find<ComboBox>(form, key);
        field.SelectedItem = field.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == value);
    }
}
