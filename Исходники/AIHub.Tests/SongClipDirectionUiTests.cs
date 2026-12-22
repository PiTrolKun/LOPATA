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
    public void ExistingProjectKeepsOriginalPipelineAndNewButtonOffersOptIn()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var old = new SongClipProject
        {
            Name = "Existing", Model = H3MusicRunner.ModelId, Settings = SongClipProject.DefaultDenoSettings()
        };
        store.Save(old);
        var view = Workspace(store);
        view.OpenProject(old.Id);
        var toggle = Find<CheckBox>(view, "Direction.Toggle");
        Assert.AreEqual(Visibility.Collapsed, toggle.Visibility);
        Assert.IsFalse(toggle.IsEnabled);
        Click(Find<Button>(view, "New"));
        Assert.AreEqual(Visibility.Visible, toggle.Visibility);
        Assert.IsTrue(toggle.IsEnabled);
        Assert.IsFalse(toggle.IsChecked);
        Set(toggle, true);
        Assert.IsNull(store.Load(old.Id).NewDirection);
        var created = store.List().Single(p => p.Id != old.Id);
        Assert.IsTrue(created.NewDirection);
        Set(toggle, false);
        Assert.IsFalse(store.Load(created.Id).NewDirection);
        view.OpenProject(old.Id);
        Assert.AreEqual(Visibility.Collapsed, toggle.Visibility);
    }

    [STATestMethod]
    public void TimingCheckProtectsTheChosenDraftAndCancellationReleasesIt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var view = Workspace(store);
        var toggle = Find<CheckBox>(view, "Direction.Toggle");
        Set(toggle, true);
        var project = store.List().Single();
        var other = new SongClipProject { Name = "Other" };
        store.Save(other);
        var newProject = Find<Button>(view, "New");
        var workspace = Find<ScrollViewer>(view, "WorkspaceScroll");
        Invoke(view, "SetOpeningScreenwriter", true);
        Assert.IsFalse(toggle.IsEnabled);
        Assert.IsFalse(newProject.IsEnabled);
        Assert.IsFalse(workspace.IsEnabled);
        Set(toggle, false);
        Click(newProject);
        view.OpenProject(other.Id);
        Assert.IsTrue(toggle.IsChecked);
        Assert.IsTrue(store.Load(project.Id).NewDirection);
        Assert.AreEqual(2, store.List().Count());
        Invoke(view, "SetOpeningScreenwriter", false);
        Assert.IsTrue(newProject.IsEnabled && workspace.IsEnabled && toggle.IsEnabled);
        Set(toggle, false);
        Assert.IsFalse(store.Load(project.Id).NewDirection);
    }

    [STATestMethod]
    public void PreserveChoiceAcrossAllFourUltraProfilesAndDenoAndExplainPi()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var view = Workspace(store);
        var toggle = Find<CheckBox>(view, "Direction.Toggle");
        Set(toggle, true);
        var project = store.List().Single();
        Invoke(view, "CommitUltraSwitch", SongClipUltraSwitch.Selection(project, false), false);
        var ultra = Find<CheckBox>(view, "Ultra.Toggle");
        Assert.IsTrue(ultra.IsChecked);
        var slider = Find<Slider>(view, "Ultra.Slider");
        for (int i = 0; i < SongClipUltra.Profiles.Length; i++)
        {
            slider.Value = i + 1;
            Assert.IsTrue(toggle.IsChecked);
            Assert.IsTrue(toggle.IsEnabled);
            var saved = store.Load(project.Id);
            Assert.IsTrue(saved.NewDirection);
            Assert.AreEqual(SongClipUltra.Profiles[i], saved.Settings.Deno!.UltraProfile);
        }
        view.OpenProject(project.Id);
        Assert.IsTrue(toggle.IsChecked);
        Set(ultra, false);
        Assert.IsFalse(SongClipUltraSwitch.Active(store.Load(project.Id)));
        Assert.IsTrue(toggle.IsChecked);
        Assert.IsTrue(view.SelectVariant(PiH3Components.VariantId));
        Assert.IsFalse(toggle.IsEnabled);
        Assert.IsFalse(toggle.IsChecked);
        Assert.AreEqual(Visibility.Visible, toggle.Visibility);
        Assert.IsTrue(ToolTipService.GetShowOnDisabled(toggle));
        var localizer = new LocalizationService();
        localizer.Load("ru");
        Assert.AreEqual(localizer.T("SongClip.Direction.Unsupported"), toggle.ToolTip);
        Set(toggle, true);
        var pi = store.Load(project.Id);
        Assert.AreEqual(PiH3Components.ModelId, pi.Model);
        Assert.IsFalse(pi.NewDirection);
        Assert.IsTrue(view.SelectVariant(SongClipDeno.Mode));
        Assert.IsTrue(toggle.IsEnabled);
        Assert.IsFalse(toggle.IsChecked);
    }

    [TestMethod]
    public void RestoringPiCannotBypassALockedDirection()
    {
        var project = SongClipProject.CreateDraft();
        project.Model = PiH3Components.ModelId;
        project.Settings = new();
        var selected = SongClipUltraSwitch.Selection(project, false);
        SongClipUltraSwitch.Enter(project, selected);
        project.NewDirection = true;
        project.DirectionLocked = true;
        Assert.Throws<InvalidDataException>(() => SongClipUltraSwitch.Leave(project));
        Assert.IsTrue(SongClipUltraSwitch.Active(project));
        Assert.IsTrue(project.NewDirection);
        project.DirectionLocked = false;
        SongClipUltraSwitch.Leave(project);
        Assert.AreEqual(PiH3Components.ModelId, project.Model);
        Assert.IsFalse(project.NewDirection);
        SongClipUltraSwitch.Enter(project, selected);
        project.NewDirection = project.DirectionLocked = true;
        SongClipUltraSwitch.Leave(project, useDeno: true);
        Assert.AreEqual(H3MusicRunner.ModelId, project.Model);
        Assert.AreEqual(SongClipDeno.Mode, project.Settings.Motion.Mode);
        Assert.IsTrue(project.DirectionLocked && project.NewDirection == true);
    }

    private static void Picture(string path)
    {
        var pixels = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 95, 50, 25, 255 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    [STATestMethod]
    public void CancellingTheFirstCardKeepsTheOptInEditable()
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
            var toggle = Find<CheckBox>(view, "Direction.Toggle");
            Set(toggle, true);
            var path = files.File("guitarist.png");
            Picture(path);
            close.Start();
            var import = (Task<bool>)Invoke(view, "ImportDirectionFileAsync", path, CancellationToken.None)!;
            Assert.IsTrue(cancelled && import.IsCompletedSuccessfully);
            Assert.IsFalse(import.GetAwaiter().GetResult());
            Assert.IsTrue(toggle.IsEnabled);
            var project = store.List().Single();
            Assert.IsTrue(project.CanChooseDirection);
            Set(toggle, false);
            Assert.IsFalse(store.Load(project.Id).NewDirection);
        }
        finally { close.Stop(); host.Close(); }
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void FirstAcceptedReferenceLocksTheChoiceEvenAfterRemovingItAndReopening(bool directed)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = SongClipProject.CreateDraft();
        project.Name = "Sample";
        store.Save(project);
        var view = Workspace(store);
        view.OpenProject(project.Id);
        var toggle = Find<CheckBox>(view, "Direction.Toggle");
        if (directed) Set(toggle, true);
        const string image = "performer.png";
        Picture(store.Resolve(project.Id, image));
        if (directed)
            Invoke(view, "SaveDirectionReference", SongClipDirectionReference.Create(image, "Guitarist", new()));
        else
        {
            Invoke(view, "SaveReferences", new SongClipReference[] { new(image, "performer", "Guitarist") }, 0);
            Invoke(view, "RefreshReference");
        }
        Assert.IsTrue(store.Load(project.Id).DirectionLocked);
        Assert.IsFalse(toggle.IsEnabled);
        Click(Find<Button>(view, "RemoveReference"));
        var saved = store.Load(project.Id);
        Assert.IsEmpty(SongClipReferences.For(saved));
        Assert.IsTrue(saved.DirectionLocked);
        var restored = Workspace(store);
        restored.OpenProject(project.Id);
        toggle = Find<CheckBox>(restored, "Direction.Toggle");
        Assert.IsFalse(toggle.IsEnabled);
        Set(toggle, !directed);
        Assert.AreEqual(directed, toggle.IsChecked);
        if (directed) Assert.IsFalse(restored.SelectVariant(PiH3Components.VariantId));
        Assert.AreEqual(directed, store.Load(project.Id).NewDirection);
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
            var toggles = new[] { "Ultra.Toggle", "Direction.Toggle", "Screenwriter.Toggle" }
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
