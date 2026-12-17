using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipUltraSwitchTests
{
    [TestMethod]
    public void SwitchAfterRestartRetainsBothModesAndSharedEdits()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = SongClipProject.CreateDraft();
        Assert.IsFalse(SongClipUltraSwitch.Active(project));
        project.Model = PiH3Components.ModelId;
        project.Settings = new()
        {
            Width = 720, Height = 1280, Prompt = "Stage", Seed = 123,
            Geek = new() { PiH3Steps = PiH3Components.DefaultSteps },
            Deno = new(1080, 1920)
            {
                Turbo = true, SituationalTurbo = true, Quality = DenoQuality.Background,
                LipSync = SongClipLipSync.Enhanced
            }
        };
        var original = project.Settings;
        var selection = SongClipUltraSwitch.Selection(project, portrait: true);
        Assert.AreEqual(SongClipUltra.Create("RV91C", 2160, 3840, SongClipLipSync.Enhanced), selection);
        SongClipUltraSwitch.Enter(project, selection);
        project.Settings.Prompt = "After switch";
        project.Lyrics = "Keep lyrics";
        project.Settings.Deno = SongClipUltra.Create("SS12", 1920, 1080);
        store.SaveDraft(project);
        project = store.Load(project.Id);
        Assert.IsTrue(SongClipUltraSwitch.Active(project));
        SongClipUltraSwitch.Leave(project);
        Assert.AreEqual(PiH3Components.ModelId, project.Model);
        Assert.AreEqual(original with { Prompt = "After switch" }, project.Settings);
        Assert.AreEqual("Keep lyrics", project.Lyrics);
        store.SaveDraft(project);
        project = store.Load(project.Id);
        var saved = SongClipUltraSwitch.Selection(project, portrait: true);
        Assert.AreEqual(SongClipUltra.Create("SS12", 1920, 1080), saved);
        SongClipUltraSwitch.Enter(project, saved);
        Assert.AreEqual(saved, project.Settings.Deno);
        Assert.AreEqual("After switch", project.Settings.Prompt);
    }

    [TestMethod]
    public void UnsupportedSettingsCannotActivateOrSilentlySelectAnotherProfile()
    {
        var project = SongClipProject.CreateDraft();
        var settings = project.Settings;
        foreach (var invalid in new[]
        {
            SongClipUltra.Create("SS12", 3840, 2160) with { UltraRevision = 42 },
            SongClipUltra.Create("SS12", 3840, 2160) with { UltraProfile = "other" },
            SongClipUltra.Create("SS12", 3840, 2160) with { Quality = DenoQuality.Kandinsky }
        })
        {
            Assert.Throws<InvalidDataException>(() => SongClipUltraSwitch.Enter(project, invalid));
            Assert.AreSame(settings, project.Settings);
            Assert.IsNull(project.LegacyModel);
        }
    }

    [TestMethod]
    [DataRow("ru", true)]
    [DataRow("en", false)]
    public Task UltraSliderPersistsEvenWhenModelsAreUnavailable(string language, bool dark) => OnUi(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var localizer = new LocalizationService();
        localizer.Load(language);
        var project = SongClipProject.CreateDraft();
        project.Settings.Deno = new() { Turbo = true, SituationalTurbo = true, Quality = DenoQuality.LightDetail };
        var original = project.Settings.Deno;
        SongClipUltraSwitch.Enter(project, SongClipUltraSwitch.Selection(project, false));
        store.SaveDraft(project);
        var control = new SongClipControl(localizer.T, store);
        var primary = dark ? Brushes.White : Brushes.Black;
        var panel = dark ? new SolidColorBrush(Color.FromRgb(23, 32, 50)) : Brushes.WhiteSmoke;
        control.Resources["PanelBrush"] = panel;
        control.Resources["TextPrimaryBrush"] = primary;
        control.Resources["TextSecondaryBrush"] = dark ? Brushes.LightGray : Brushes.DarkSlateGray;
        control.Resources["SecondaryButtonBackgroundBrush"] = panel;
        control.Resources["LineBrush"] = Brushes.DimGray;
        control.Resources["UiBodyFontSize"] = 14d;
        var host = new Window
        {
            Content = control, Width = 1400, Height = 800, Background = dark ? Brushes.Black : Brushes.White,
            ShowInTaskbar = false, ShowActivated = false
        };
        try
        {
            host.Show();
            control.OpenProject(project.Id);
            host.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            host.UpdateLayout();
            var nodes = ScenarioNavigationTests.LogicalDescendants(control).ToArray();
            T Find<T>(string id) where T : FrameworkElement => nodes.OfType<T>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "SongClip." + id);
            var toggle = Find<CheckBox>("Ultra.Toggle");
            var slider = Find<Slider>("Ultra.Slider");
            var model = Find<Button>("Model");
            Assert.IsTrue(toggle.IsChecked == true && slider.IsVisible && slider.IsEnabled);
            Assert.AreEqual(2d, slider.Value);
            Assert.IsTrue(slider.IsMoveToPointEnabled && slider.IsSnapToTickEnabled);
            Assert.IsTrue(Find<Button>("Ultra.Help").IsVisible);
            Assert.IsTrue(Find<Button>("Ultra.Retry").IsVisible);
            Assert.AreEqual(SongClipUltra.Title, ((TextBlock)model.Content).Text);
            Assert.IsFalse(model.IsEnabled);
            Assert.IsFalse(Find<Button>("Components").IsVisible);
            Assert.IsFalse(Find<CheckBox>("DenoAccelerate").IsVisible);
            Assert.IsFalse(Find<CheckBox>("DenoTurbo").IsVisible);
            Assert.IsTrue(Find<CheckBox>("LipSyncToggle").IsVisible);
            var track = (Track)slider.Template.FindName("PART_Track", slider);
            Assert.IsTrue(track.ActualWidth > 200);
            Assert.AreEqual(track.ActualWidth / 4, track.Thumb.ActualWidth, 2d);
            Evidence(host, "ultra-" + language);
            bool? canMeasure = null;
            Exception? dialogError = null;
            host.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                foreach (Window dialog in host.OwnedWindows.Cast<Window>().ToArray())
                {
                    try
                    {
                        dialog.Resources["WindowBackgroundBrush"] = panel;
                        dialog.Resources["TextPrimaryBrush"] = primary;
                        dialog.Resources["SecondaryButtonBackgroundBrush"] = panel;
                        dialog.Resources["LineBrush"] = Brushes.DimGray;
                        dialog.UpdateLayout();
                        canMeasure = ScenarioNavigationTests.LogicalDescendants(dialog).OfType<Button>()
                            .Single(button => AutomationProperties.GetAutomationId(button) == "SongClip.Ultra.Measure").IsEnabled;
                        Evidence(dialog, "ultra-help-" + language);
                    }
                    catch (Exception error) { dialogError = error; }
                    finally { dialog.Close(); }
                }
            });
            Find<Button>("Ultra.Help").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.IsNull(dialogError);
            Assert.IsTrue(canMeasure is false);
            Find<ComboBox>("Size").SelectedIndex = 0;
            foreach (var position in new[] { 4, 2, 3, 1 })
            {
                slider.Value = position;
                var profile = SongClipUltra.Profiles[position - 1];
                var expected = SongClipUltra.Create(profile, 1920, 1080);
                Assert.AreEqual(expected, store.Load(project.Id).Settings.Deno);
                Assert.AreEqual(expected, control.SelectStartAttempt().Settings.Deno);
                Assert.Contains(localizer.T(SongClipUltra.NameKey(profile)), AutomationProperties.GetName(slider));
            }
            toggle.IsChecked = false;
            toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.AreEqual(original, store.Load(project.Id).Settings.Deno);
            Assert.IsTrue(model.IsEnabled);
            Assert.IsFalse(slider.IsVisible);
            Assert.IsTrue(Find<Button>("Components").IsVisible);
            Assert.IsTrue(Find<CheckBox>("DenoTurbo").IsVisible);
        }
        finally { host.Close(); }
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task DeclineMissingKitKeepsTheOriginalModeAndSelection(bool savedUltra) => OnUi(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: true);
        var root = files.File("empty-models");
        var cards = SongClipUltraComponents.Cards(root);
        if (!SongClipAutomaticPreparation.NeedsDownload(cards))
            Assert.Inconclusive("All models are mapped to an external installation.");
        var store = new SongClipStore(files.File("projects"));
        var project = SongClipProject.CreateDraft();
        project.Name = "Offline test";
        if (savedUltra) SongClipUltraSwitch.Enter(project, SongClipUltra.Create("RG91", 1080, 1920));
        store.SaveDraft(project);
        var l = new LocalizationService();
        l.Load("ru");
        var control = new SongClipControl(l.T, store);
        control.Configure(l.T, root, 1);
        var owner = new Window { Content = control, Width = 1400, Height = 800, ShowInTaskbar = false, ShowActivated = false };
        var dialogs = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            foreach (var dialog in owner.OwnedWindows.Cast<Window>().Where(window => window.IsVisible).ToArray())
            {
                var button = ScenarioNavigationTests.LogicalDescendants(dialog).OfType<Button>()
                    .FirstOrDefault(candidate => AutomationProperties.GetAutomationId(candidate) == "SongClip.Ultra.Decline");
                if (button is null) { dialog.Close(); continue; }
                dialogs++;
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
        };
        try
        {
            owner.Show();
            timer.Start();
            control.OpenProject(project.Id);
            var nodes = ScenarioNavigationTests.LogicalDescendants(control).ToArray();
            var toggle = nodes.OfType<CheckBox>().Single(x => AutomationProperties.GetAutomationId(x) == "SongClip.Ultra.Toggle");
            if (!savedUltra)
            {
                toggle.IsChecked = true;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            owner.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.AreEqual(1, dialogs);
            Assert.AreEqual(savedUltra, toggle.IsChecked);
            Assert.IsTrue(toggle.IsEnabled);
            Assert.AreEqual(savedUltra, nodes.OfType<Button>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "SongClip.Ultra.Retry").IsVisible);
            var restored = store.Load(project.Id);
            Assert.AreEqual(savedUltra, SongClipUltraSwitch.Active(restored));
            Assert.AreEqual(project.Settings.Deno, restored.Settings.Deno);
            Assert.IsFalse(Directory.Exists(root) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
        }
        finally { timer.Stop(); owner.Close(); }
    });

    private static void Evidence(Window host, string filename)
    {
        if (Environment.GetEnvironmentVariable("LOPATA_ULTRA_UI_EVIDENCE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(directory, filename + ".png"));
        png.Save(output);
    }

    private static Task OnUi(Action test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { test(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(TimeSpan.FromSeconds(35));
    }
}
