using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipDirectionUiTests
{
    private static T Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .Single(item => AutomationProperties.GetAutomationId(item) == "SongClip." + id);

    private static void Click(ButtonBase element) => element.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void Set(CheckBox toggle, bool enabled)
    {
        toggle.IsChecked = enabled;
        Click(toggle);
    }

    private static SongClipControl Workspace(SongClipStore store, string language = "ru")
    {
        var localizer = new LocalizationService();
        localizer.Load(language);
        return new SongClipControl(localizer.T, store);
    }

    // Exercise the same UI commits as an approved component check or an accepted file picker.
    // Neither the model store nor the user's settings are involved in this suite.
    private static object? Invoke(SongClipControl view, string name, params object[] args) =>
        typeof(SongClipControl).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(view, args);

    [STATestMethod]
    [DataRow("ru", "views", "Views", "1", "CheckViewsMany")]
    [DataRow("en", "states", "Views", "1", "CheckViewsMany")]
    [DataRow("ru", "group", "Subjects", "1", "CheckSubjectsMany")]
    [DataRow("en", "kit", "Subjects", "1", "CheckSubjectsMany")]
    [DataRow("en", "options", "Subjects", "abc", "CheckSubjects")]
    [DataRow("ru", "group", "Views", "0", "CheckViews")]
    public void CountErrorOpensAdvancedAndSelectsOnlyTheInvalidInput(
        string language, string layout, string field, string input, string message)
    {
        var localizer = new LocalizationService();
        localizer.Load(language);
        var source = new SongClipReference("test.png", "performer", "Lead singer");
        var dialog = new SongClipDirectionReferenceWindow(null, localizer.T, source.File, source, [], language == "en");
        try
        {
            var choice = Find<ComboBox>(dialog, "DirRef.Layout");
            choice.SelectedItem = choice.Items.Cast<ComboBoxItem>().Single(i => (string)i.Tag == layout);
            var box = Find<TextBox>(dialog, "DirRef." + field);
            var count = Find<TextBox>(dialog, "DirRef.Count");
            var expander = Find<Expander>(dialog, "DirRef.Advanced");
            var problem = Find<TextBlock>(dialog, "DirRef.Problem");
            count.Text = "1";
            box.Text = input;
            expander.IsExpanded = false;
            Click(Find<Button>(dialog, "DirRef.Save"));
            Assert.IsTrue(expander.IsExpanded);
            Assert.AreEqual(input, box.SelectedText);
            Assert.AreEqual(localizer.T("SongClip.DirRef." + message), problem.Text);
            Assert.AreEqual(problem.Text, AutomationProperties.GetHelpText(box));
            Assert.AreEqual("1", count.Text);
            Assert.AreEqual(source.Description, Find<TextBox>(dialog, "DirRef.Description").Text);
            box.Clear();
            Assert.AreEqual("", problem.Text);
            Assert.IsTrue(string.IsNullOrEmpty(AutomationProperties.GetHelpText(box)));
            Assert.AreEqual("1", count.Text);
        }
        finally { dialog.Close(); }
    }

    private static SongClipProject NamedDraft(SongClipControl view, SongClipStore store)
    {
        Find<TextBox>(view, "ProjectName").Text = "Summer";
        Assert.IsTrue(view.Checkpoint());
        return store.List().Single();
    }

    [STATestMethod]
    [DataRow(null)]
    [DataRow(false)]
    [DataRow(true)]
    public void NewWorkUsesDirectionEvenForLegacyProjectsWithoutChangingAResumedInput(bool? historical)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var old = new SongClipProject
        {
            Name = "Existing", Model = H3MusicRunner.ModelId, Settings = SongClipProject.DefaultDenoSettings(),
            NewDirection = historical, ScreenwriterModel = "executor"
        };
        var snapshot = new SongClipAttempt(Guid.NewGuid().ToString("N"), old.Id, "", "", old.Name, "", "",
            old.Settings, files.Root, 2) { Model = old.Model };
        store.EnsureAttemptSnapshot(snapshot);
        old.PendingAttemptId = snapshot.Id;
        store.Save(old);
        var path = store.Resolve(old.Id, $"attempts/{snapshot.Id}/snapshot.json");
        var before = File.ReadAllBytes(path);
        var view = Workspace(store);
        view.OpenProject(old.Id);
        Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(view).OfType<CheckBox>()
            .Any(c => AutomationProperties.GetAutomationId(c) == "SongClip.Direction.Toggle"));
        Assert.IsTrue(Find<CheckBox>(view, "Screenwriter.Toggle").IsChecked);
        Assert.AreSame(snapshot, view.SelectStartAttempt(snapshot));
        Assert.IsFalse(snapshot.NewDirection);
        Assert.IsTrue(view.SelectStartAttempt(fresh: true).NewDirection);
        Assert.IsFalse(view.SelectStartAttempt(fresh: true).AutomaticGemma);
        Assert.AreEqual(historical, store.Load(old.Id).NewDirection);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
        Click(Find<Button>(view, "New"));
        Assert.IsTrue(view.SelectStartAttempt().NewDirection);
        Assert.AreEqual(ManagedModelCatalog.LetItOutArtifactId, SongClipPlannerModel.ModelIdFor(view.SelectStartAttempt()));
        Assert.IsFalse(Find<CheckBox>(view, "Screenwriter.Toggle").IsChecked);
        Assert.IsTrue(view.Checkpoint());
        Assert.AreEqual(1, store.List().Count, "An untouched direction workspace must not generate a project.");
    }

    [STATestMethod]
    public void TimingCheckProtectsTheChosenDraftAndCancellationReleasesIt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var view = Workspace(store);
        var project = NamedDraft(view, store);
        var toggle = Find<CheckBox>(view, "Screenwriter.Toggle");
        var other = new SongClipProject { Name = "Other" };
        store.Save(other);
        var newProject = Find<Button>(view, "New");
        var workspace = Find<ScrollViewer>(view, "WorkspaceScroll");
        Invoke(view, "SetOpeningScreenwriter", true);
        Assert.IsFalse(toggle.IsEnabled);
        Assert.IsFalse(newProject.IsEnabled);
        Assert.IsFalse(workspace.IsEnabled);
        Click(newProject);
        view.OpenProject(other.Id);
        Assert.AreEqual(project.Name, Find<TextBox>(view, "ProjectName").Text);
        Assert.IsTrue(store.Load(project.Id).NewDirection);
        Assert.AreEqual(2, store.List().Count);
        Invoke(view, "SetOpeningScreenwriter", false);
        Assert.IsTrue(newProject.IsEnabled && workspace.IsEnabled && toggle.IsEnabled);
        Assert.IsTrue(view.SelectStartAttempt().NewDirection);
    }

    [STATestMethod]
    public void AllFourUltraProfilesAndDenoUseDirectionWhilePiKeepsItsOwnPath()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var view = Workspace(store);
        var project = NamedDraft(view, store);
        Invoke(view, "CommitUltraSwitch", SongClipUltraSwitch.Selection(project, false), false);
        var ultra = Find<CheckBox>(view, "Ultra.Toggle");
        var editor = Find<CheckBox>(view, "Screenwriter.Toggle");
        Assert.IsTrue(ultra.IsChecked);
        var slider = Find<Slider>(view, "Ultra.Slider");
        for (int i = 0; i < SongClipUltra.Profiles.Length; i++)
        {
            slider.Value = i + 1;
            var saved = store.Load(project.Id);
            Assert.IsTrue(saved.NewDirection);
            Assert.IsTrue(view.SelectStartAttempt().NewDirection);
            Assert.AreEqual(SongClipUltra.Profiles[i], saved.Settings.Deno!.UltraProfile);
            Assert.AreEqual(Visibility.Visible, editor.Visibility);
        }
        view.OpenProject(project.Id);
        Set(ultra, false);
        Assert.IsFalse(SongClipUltraSwitch.Active(store.Load(project.Id)));
        Assert.IsTrue(view.SelectStartAttempt().NewDirection);
        Assert.IsTrue(view.SelectVariant(PiH3Components.VariantId));
        Assert.AreEqual(Visibility.Collapsed, editor.Visibility);
        var pi = store.Load(project.Id);
        Assert.AreEqual(PiH3Components.ModelId, pi.Model);
        Assert.IsFalse(pi.NewDirection);
        Assert.IsFalse(view.SelectStartAttempt().NewDirection);
        Assert.IsTrue(view.SelectVariant(SongClipDeno.Mode));
        Assert.AreEqual(Visibility.Visible, editor.Visibility);
        Assert.IsTrue(view.SelectStartAttempt().NewDirection);
    }

    [TestMethod]
    public void ReturningToPiCannotDropDirectionCards()
    {
        var project = SongClipProject.CreateDraft();
        project.Model = PiH3Components.ModelId;
        project.Settings = new();
        var selected = SongClipUltraSwitch.Selection(project, false);
        SongClipUltraSwitch.Enter(project, selected);
        project.Reference = "actor.png";
        project.References = [SongClipDirectionReference.Create(project.Reference, "Guitarist", new())];
        Assert.Throws<InvalidDataException>(() => SongClipUltraSwitch.Leave(project));
        Assert.IsTrue(SongClipUltraSwitch.Active(project));
        Assert.IsTrue(project.NewDirection);
        SongClipUltraSwitch.Leave(project, useDeno: true);
        Assert.AreEqual(H3MusicRunner.ModelId, project.Model);
        Assert.AreEqual(SongClipDeno.Mode, project.Settings.Motion.Mode);
        Assert.IsTrue(project.HasDirectionCards && project.NewDirection == true);
    }

    internal static void Picture(string path)
    {
        var pixels = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 95, 50, 25, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    [STATestMethod]
    public void CancellingTheFirstCardKeepsTheDraftEmpty()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var view = Workspace(store);
        var host = new Window { Content = view, Width = 1360, Height = 800, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        var close = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(10) };
        bool cancelled = false;
        close.Tick += (_, _) =>
        {
            if (host.OwnedWindows.OfType<SongClipDirectionReferenceWindow>().FirstOrDefault(w => w.IsVisible) is not { } card) return;
            close.Stop();
            var cancel = ScenarioNavigationTests.LogicalDescendants(card).OfType<Button>()
                .FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == "SongClip.DirRef.Cancel");
            if (cancel is null) { card.Close(); return; }
            Click(cancel);
            cancelled = true;
        };
        try
        {
            host.Show();
            var path = files.File("guitarist.png");
            Picture(path);
            close.Start();
            var import = (Task<bool>)Invoke(view, "ImportDirectionFileAsync", path, CancellationToken.None)!;
            Assert.IsTrue(cancelled && import.IsCompletedSuccessfully);
            Assert.IsFalse(import.GetAwaiter().GetResult());
            Assert.IsTrue(view.Checkpoint());
            Assert.IsEmpty(store.List());
            Assert.IsTrue(view.SelectStartAttempt().NewDirection);
        }
        finally { close.Stop(); host.Close(); }
    }

    [STATestMethod]
    public void AcceptedCardsUseTheCurrentEditorAndCannotBeAccidentallyLostOnSwitch()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var view = Workspace(store);
        var project = NamedDraft(view, store);
        const string image = "performer.png";
        Picture(store.Resolve(project.Id, image));
        Invoke(view, "SaveDirectionReference", SongClipDirectionReference.Create(image, "Guitarist", new()));
        var restored = Workspace(store);
        restored.OpenProject(project.Id);
        Assert.IsTrue(store.Load(project.Id).HasDirectionCards);
        Assert.IsTrue(Find<Button>(restored, "DirRef.Open").IsEnabled);
        Assert.IsFalse(restored.SelectVariant(PiH3Components.VariantId));
        Click(Find<Button>(restored, "RemoveReference"));
        Assert.IsEmpty(SongClipReferences.For(store.Load(project.Id)));
        Assert.IsTrue(restored.SelectVariant(PiH3Components.VariantId));
        Assert.IsFalse(store.Load(project.Id).NewDirection);
    }

    [STATestMethod]
    [DataRow("ru", 860d, 1d)]
    [DataRow("ru", 860d, 1.4d)]
    [DataRow("en", 860d, 1.4d)]
    [DataRow("en", 1360d, 1d)]
    public void HeadingRetainsUsableTogglesAtCompactWidths(string language, double width, double scale)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var view = Workspace(new SongClipStore(files.File("projects")), language);
        view.Margin = new Thickness(18, 16, 18, 16);
        var host = new Window
        {
            Width = width, Height = 560, Content = view, FontSize = 14 * scale,
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            ShowInTaskbar = false, ShowActivated = false, Opacity = 0,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize
        };
        host.Resources["UiBodyFontSize"] = 14d * scale;
        host.Resources["UiButtonFontSize"] = 14d * scale;
        try
        {
            host.Show();
            var toggles = new[] { "Ultra.Toggle", "Screenwriter.Toggle" }
                .Select(id => Find<CheckBox>(view, id)).ToArray();
            foreach (var target in new[] { width, width < 1000 ? 1600d : 860d, width })
            {
                host.Width = target;
                host.UpdateLayout();
                host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                host.UpdateLayout();
                var rects = toggles.Select(t => t.TransformToAncestor(view).TransformBounds(new Rect(t.RenderSize))).ToArray();
                string context = $"Width {view.ActualWidth}, {language} x{scale}. " + string.Join(" / ", rects);
                Assert.IsTrue(toggles.All(t => t.IsVisible && t.IsEnabled), context);
                Assert.IsTrue(rects.All(r => r.Left >= -1 && r.Right <= view.ActualWidth + 1 && r.Height >= 16), context);
                for (int i = 0; i < rects.Length; i++)
                    for (int j = 0; j < i; j++) Assert.IsFalse(rects[i].IntersectsWith(rects[j]), context);
                if (target >= 1360)
                    Assert.IsTrue(rects[0].Bottom > rects[1].Top && rects[0].Top < rects[1].Bottom, context);
            }
        }
        finally { host.Close(); }
    }
}
