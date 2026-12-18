using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.MusicScore;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashUiTests
{
    [TestMethod]
    public void StandaloneFlashIsTheFirstPickerEntryAndUsesTheModelDirectory()
    {
        var models = MusicModelSelectionCatalog.Cards;
        Assert.AreEqual(MusicFlashCatalog.Variation, models[0].Id);
        Assert.AreEqual("yue2", models[1].Id);
        var variant = models[0].Variants.Single();
        Assert.IsTrue(MusicModelSelectionCatalog.CanOpen(models[0].Id, variant.Id));
        using var files = new MusicProjectTests.Files();
        var id = MusicModelVariants.Normalize(variant.Id);
        Assert.AreEqual(MusicFlashCatalog.Cards(files.Root).Single().InstallDirectory,
            MusicModelVariants.Artifact(files.Root, id, id));
    }

    [STATestMethod]
    public void FlashUsesMusicPlansAndKeepsPreviewAvailableDuringGeneration()
    {
        using var files = new MusicProjectTests.Files();
        using var view = new MusicWorkspaceControl(new MusicProjects(Path.Combine(files.Root, "projects")),
            new MusicGenerationJobs(Path.Combine(files.Root, "jobs")), new(Path.Combine(files.Root, "output.json")));
        var l = new LocalizationService();
        l.Load("ru");
        view.Localize(l.T);
        var settings = MusicFlashCatalog.Defaults();
        view.Generation.ConfigureVariation(MusicFlashCatalog.Variation, settings);
        view.Session.ModelChanged();
        view.ConfigureGeneration(files.Root, l.T);
        view.Editor.Lyrics = "Громче музыки звучит весна";
        var controls = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
        Assert.IsFalse(controls.Any(x => AutomationProperties.GetAutomationId(x) == "Music.Flash.abc"));
        var credit = controls.Single(x => AutomationProperties.GetAutomationId(x) == "Music.Flash.Attribution");
        Assert.AreEqual(Visibility.Visible, ((FrameworkElement)LogicalTreeHelper.GetParent(credit)).Visibility);
        var preview = controls.OfType<ToggleButton>().Single(x => AutomationProperties.GetAutomationId(x) == "Music.Flash.preview");
        Assert.AreEqual(true, preview.IsChecked);
        Assert.AreEqual(l.T("Music.Flash.preview"), AutomationProperties.GetName(preview));
        Assert.AreEqual(l.T("Music.Score.Plans"), view.Generation.ScorePlansButton.ToolTip);
        Assert.IsTrue(view.Generation.ScorePlansButton.IsEnabled);
        Assert.AreEqual(Visibility.Collapsed, view.Generation.LoraButton.Visibility);
        Assert.AreEqual(Visibility.Collapsed, view.Generation.MelodyButton.Visibility);
        Assert.IsTrue(view.Editor.CanGenerate);
        settings.Values["abc"] = 1;
        settings.Values["preview"] = 0;
        view.Generation.SetExpertSettings(settings, false);
        Assert.AreEqual("full", view.Projects.Capture().Expert.Cot);
        l.Load("en");
        view.Localize(l.T);
        Assert.AreEqual(false, preview.IsChecked);
        Assert.AreEqual(l.T("Music.Flash.preview"), AutomationProperties.GetName(preview));
        StringAssert.Contains(preview.ToolTip!.ToString()!, l.T("Music.Flash.preview.Hint"));
        view.Generation.UpdateState(false, true, false, true);
        Assert.IsTrue(preview.IsEnabled);
        Assert.IsFalse(view.Generation.ScorePlansButton.IsEnabled);
        var toggle = (IToggleProvider)new ToggleButtonAutomationPeer(preview);
        toggle.Toggle();
        Assert.AreEqual(1, view.Projects.Capture().Expert.Integer("preview"));
        toggle.Toggle();
        Assert.AreEqual(0, view.Projects.Capture().Expert.Integer("preview"));
        Assert.AreEqual("full", view.Projects.Capture().Expert.Cot);
    }

    [STATestMethod]
    [DataRow("ru", true, 530)]
    [DataRow("en", false, 350)]
    public void PreviewAndCancelShareARowBelowStartOnlyInFlash(string language, bool dark, int width)
    {
        using var files = new MusicProjectTests.Files();
        var panel = new MusicGenerationControl(new(Path.Combine(files.Root, "output.json")));
        var theme = ScenarioNavigationTests.Create(language, 1, dark).Resources;
        foreach (var key in theme.Keys) panel.Resources[key] = theme[key];
        panel.Resources["SecondaryButtonBackgroundBrush"] = theme["PanelBrush"];
        panel.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) });
        var l = new LocalizationService();
        l.Load(language);
        panel.Localize(l.T);
        var settings = MusicFlashCatalog.Defaults();
        settings.Values["preview"] = dark ? 1 : 0;
        panel.ConfigureVariation(MusicFlashCatalog.Variation, settings);
        var host = new Border { Background = (System.Windows.Media.Brush)theme["PanelBrush"], Child = panel };
        var elements = ScenarioNavigationTests.LogicalDescendants(panel).OfType<FrameworkElement>().ToArray();
        FrameworkElement Find(string id) => elements.Single(x => AutomationProperties.GetAutomationId(x) == id);
        var start = Find("Music.Generation.StartPause");
        var cancel = Find("Music.Audio.CancelGeneration");
        var preview = Find("Music.Flash.preview");
        Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(new Point(), panel), element.RenderSize);
        void Layout()
        {
            host.Measure(new Size(width, 630));
            host.Arrange(new Rect(0, 0, width, 630));
            host.UpdateLayout();
        }
        panel.UpdateState(true, false, false, true);
        Layout();
        var middle = Bounds(start).X + start.ActualWidth / 2;
        Assert.AreEqual(Visibility.Visible, preview.Visibility);
        Assert.AreEqual(26d, preview.ActualWidth);
        Assert.AreEqual(Bounds(cancel).Top, Bounds(preview).Top, 0.1);
        Assert.IsTrue(Bounds(start).Bottom < Bounds(preview).Top);
        Assert.IsTrue(Bounds(preview).Right < middle && middle < Bounds(cancel).Left);
        Assert.IsTrue(Bounds(cancel).Right <= width);
        if (Environment.GetEnvironmentVariable("LOPATA_FLASH_UI_PROOF") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            var bitmap = new RenderTargetBitmap(width * 2, 220, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(host);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(dir, $"flash-{language}.png"));
            png.Save(stream);
        }
        panel.ConfigureVariation(MusicStudioRuntime.Variation, new MusicExpertSettings { Variation = MusicStudioRuntime.Variation });
        Layout();
        Assert.AreEqual(Visibility.Collapsed, preview.Visibility);
        Assert.AreEqual(middle, Bounds(cancel).X + cancel.ActualWidth / 2, 0.1);
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    [DataRow(0)]
    [DataRow(1)]
    public async Task SelectingAndClearingAFlashScorePreservesAutomaticComposition(int automatic)
    {
        using var files = new MusicProjectTests.Files();
        var jobs = new MusicGenerationJobs(Path.Combine(files.Root, "jobs"));
        using var view = new MusicWorkspaceControl(new MusicProjects(Path.Combine(files.Root, "projects")),
            jobs, new(Path.Combine(files.Root, "output.json")));
        var settings = MusicFlashCatalog.Defaults();
        settings.Values["abc"] = automatic;
        view.Generation.ConfigureVariation(MusicFlashCatalog.Variation, settings);
        view.Editor.Lyrics = "[Verse]\nHello\n[Chorus]\nWorld";
        var version = new MusicScoreVersion {
            Abc = MusicScoreTests.Abc, Hash = MusicScoreVersion.Stamp(MusicScoreTests.Abc),
            InputHash = MusicScoreVersion.Bind(view.Scores.Style, view.Scores.Lyrics, "full", [])
        };
        view.Generation.Scores = new() { Versions = [version], Selected = [version.Id] };
        Assert.IsTrue(view.Scores.ApplySelected());
        var scores = view.Scores.State;
        var job = jobs.Create(files.Root, files.Root, "", 1, 45, view.Scores.Style, view.Scores.Lyrics,
            expert: view.Scores.SongSettings(scores));
        job = await MusicScorePipeline.CaptureAsync(jobs, job, scores, default);
        Assert.AreEqual(version.Id, job.Variants.Single().ScoreVersionId);
        Assert.AreEqual("full", job.Expert.Cot);
        Assert.AreEqual(automatic, view.Projects.Capture().Expert.Integer("abc"));
        view.Scores.Update(scores with { Enabled = false });
        Assert.AreEqual(automatic, view.Scores.SongSettings(view.Scores.State).Integer("abc"));
    }

    [STATestMethod]
    public void EditedGenreAfterFlashFailureStartsFreshButPauseAndUnchangedJobResume()
    {
        using var files = new MusicProjectTests.Files();
        var jobs = new MusicGenerationJobs(Path.Combine(files.Root, "jobs"));
        using var view = new MusicWorkspaceControl(new MusicProjects(Path.Combine(files.Root, "projects")),
            jobs, new(Path.Combine(files.Root, "output.json")));
        var l = new LocalizationService();
        l.Load("ru");
        view.Localize(l.T);
        view.ConfigureOutput(files.Root, _ => { });
        var settings = MusicFlashCatalog.Defaults();
        view.Generation.ConfigureVariation(MusicFlashCatalog.Variation, settings);
        view.ConfigureGeneration(files.Root, l.T);
        view.Editor.Lyrics = "Эй, ЛОПАТА, глубже рой!";
        var job = jobs.Create(files.Root, files.Root, "", 1, 45, "", view.Editor.Lyrics, expert: settings,
            wishes: MusicWishSnapshot.Capture(view.Wishes.State));
        job = view.Projects.Record(job, view.Projects.Capture());
        view.Projects.Outcome(job, MusicProjectOutcome.Failed, "the caption is empty");
        var state = new BackgroundOperationState { Kind = MusicGenerationRunner.BackgroundKind, Title = "Flash",
            Input = System.Text.Json.JsonSerializer.SerializeToElement(new { JobId = job.Id }),
            Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true };
        Assert.IsFalse(view.Session.IsEditedFlashRetry(state));
        var changed = view.Wishes.State;
        changed.Select("genres", ["Punk Rock"]);
        view.Wishes.Apply(changed);
        Assert.IsTrue(view.Session.IsEditedFlashRetry(state));
        Assert.IsFalse(view.Session.IsEditedFlashRetry(state with { UserPaused = true }));
        Assert.IsFalse(view.Session.IsEditedFlashRetry(state with { Phase = BackgroundOperationPhase.Paused }));
        Assert.AreEqual("Punk Rock", view.Wishes.RequestStyle);
        Assert.AreEqual("", jobs.Load(job.Id).Style);
    }

    [TestMethod]
    public void PreviewWaitsForSlowWindowsAndDrainsOnlyRealStereoSamples()
    {
        var reserve = new MusicFlashReserve();
        Assert.IsGreaterThan(20d, reserve.Update(20, 120, 55));
        // The second burst arrives in multiple packets after a fast 4 s decode.
        Assert.IsLessThan(5d, reserve.Update(.085, 120, 59));
        Assert.IsLessThan(5d, reserve.Update(19.915, 120, 59.01));
        Assert.AreEqual(0d, reserve.Update(2, 42, 59.02));
        var queue = new MusicFlashPcmQueue();
        Assert.AreEqual(192000, queue.WaveFormat.AverageBytesPerSecond);
        Assert.IsFalse(queue.Append([0, 1, 2]));
        Assert.IsTrue(queue.Append([1, 2, 3, 4, 5, 6, 7, 8]));
        Assert.IsTrue(queue.Append([9, 10, 11, 12]));
        var data = new byte[14];
        Assert.AreEqual(4, queue.Read(data, 1, 7));
        Assert.AreEqual(8, queue.Read(data, 5, 9));
        Assert.AreEqual(0, queue.Read(data, 0, 14));
        CollectionAssert.AreEqual(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0 }, data);
        Assert.AreEqual(0d, queue.BufferedSeconds);
        Assert.IsTrue(queue.Append([13, 14, 15, 16]));
        Assert.AreEqual(4, queue.Read(data, 0, 14));
    }
}
