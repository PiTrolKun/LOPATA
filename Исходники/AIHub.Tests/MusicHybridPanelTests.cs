using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicHybridPanelTests
{
    [STATestMethod]
    public void OneModelPerStageAfterClicksChoiceChangesAndReloads()
    {
        var panel = new MusicHybridPanel(key => key);
        var other = new MusicHybridPanel(key => key);
        var defaults = new MusicHybridSettings();
        var value = defaults;
        panel.Refresh(defaults);
        other.Refresh(defaults);
        panel.Changed += settings => value = settings;
        string[] stages = ["Plan", "Performance", "Sound"];
        for (var mask = 0; mask < 8; mask++)
        {
            for (var i = 0; i < stages.Length; i++)
            {
                var ftw = (mask & 1 << i) != 0;
                var radio = Find<RadioButton>(panel, stages[i] + (ftw ? ".Ftw" : ".Flash"));
                var provider = (ISelectionItemProvider)new RadioButtonAutomationPeer(radio);
                provider.Select();
                provider.Select();
                Assert.AreEqual(ftw, Find<RadioButton>(panel, stages[i] + ".Ftw").IsChecked);
                Assert.AreEqual(!ftw, Find<RadioButton>(panel, stages[i] + ".Flash").IsChecked);
            }
            Assert.AreEqual((mask & 1) != 0, value.PlanFtw);
            Assert.AreEqual((mask & 2) != 0, value.PerformanceFtw);
            Assert.AreEqual((mask & 4) != 0, value.SoundFtw);
            Assert.IsTrue(Find<RadioButton>(other, "Plan.Flash").IsChecked);
        }
        Find<ComboBox>(panel, "Sound.Flash.Choice").SelectedIndex = 2;
        Assert.AreEqual(16, value.FlashSteps);
        Assert.IsFalse(value.SoundFtw);
        Assert.IsFalse(Find<RadioButton>(panel, "Sound.Ftw").IsChecked);
        var decoder = Find<ComboBox>(panel, "Sound.Ftw.Choice");
        Assert.IsFalse(((ComboBoxItem)decoder.Items[1]).IsEnabled);
        panel.SetStudioAvailable(true);
        Assert.IsTrue(((ComboBoxItem)decoder.Items[1]).IsEnabled);
        decoder.SelectedIndex = 1;
        Assert.IsTrue(value.StudioDecoder && value.SoundFtw);
        panel.Refresh(defaults);
        Assert.IsTrue(Find<RadioButton>(panel, "Plan.Flash").IsChecked);
        Assert.IsFalse(Find<RadioButton>(panel, "Plan.Ftw").IsChecked);
        Assert.AreEqual(1, Find<ComboBox>(panel, "Plan.Flash.Choice").SelectedIndex);
        Assert.AreEqual(0, decoder.SelectedIndex);
    }

    [STATestMethod]
    public void RestoredHybridKeepsSelectionsAcrossSoloModelsPauseAndResume()
    {
        using var files = new MusicProjectTests.Files();
        var saved = MusicHybridSettings.Defaults() with
        {
            Hybrid = new(PlanFtw: true, PerformanceFtw: false, SoundFtw: false, ShortIntro: false,
                FlashStyle: false, FlashSteps: 16)
        };
        saved.Values["preview"] = 0;
        var store = new ModelExpertPresets(files.Root, "Expert", saved.Variation);
        store.SetCurrent(saved);
        var generation = new MusicGenerationControl(new(Path.Combine(files.Root, "output.json")));
        foreach (var solo in new[] { MusicFlashCatalog.Defaults(), MusicFtwCatalog.Defaults(MusicFtwCatalog.Bf16) })
        {
            generation.ConfigureVariation(solo.Variation, solo);
            Assert.AreEqual(Visibility.Visible, generation.Tuning.Visibility);
            Assert.IsTrue(generation.ExpertSettings.SameAs(solo));
            generation.ConfigureVariation(saved.Variation, store.Current());
            foreach (var (busy, paused) in new[] { (false, false), (true, false), (false, true), (true, false), (false, false) })
            {
                generation.UpdateState(true, busy, paused, true);
                Assert.IsTrue(generation.ExpertSettings.SameAs(saved));
                Assert.IsTrue(Find<RadioButton>(generation, "Plan.Ftw").IsChecked);
                Assert.IsTrue(Find<RadioButton>(generation, "Performance.Flash").IsChecked);
                Assert.IsTrue(Find<RadioButton>(generation, "Sound.Flash").IsChecked);
                Assert.AreEqual(2, Find<ComboBox>(generation, "Sound.Flash.Choice").SelectedIndex);
            }
        }
    }

    [STATestMethod]
    [DataRow("ru", true, 548, 620)]
    [DataRow("en", false, 350, 630)]
    public void GenerationUsesHybridStatesAndReturnsToSolo(string language, bool dark, int width, int height)
    {
        using var files = new MusicProjectTests.Files();
        var generation = new MusicGenerationControl(new(Path.Combine(files.Root, "output.json")));
        var theme = ScenarioNavigationTests.Create(language, 1, dark).Resources;
        foreach (var key in theme.Keys) generation.Resources[key] = theme[key];
        generation.Resources["SecondaryButtonBackgroundBrush"] = dark ? new SolidColorBrush(Color.FromRgb(17, 24, 39)) : Brushes.WhiteSmoke;
        generation.Resources["LineBrush"] = dark ? new SolidColorBrush(Color.FromRgb(45, 55, 75)) : Brushes.LightGray;
        generation.Resources["TextSecondaryBrush"] = new SolidColorBrush(dark ? Color.FromRgb(170, 180, 196) : Color.FromRgb(93, 100, 112));
        generation.Resources.MergedDictionaries.Add(new ResourceDictionary {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) });
        var host = new Border { Child = generation, Background = (Brush)theme["PanelBrush"] };
        var localizer = new LocalizationService();
        localizer.Load(language);
        generation.Localize(localizer.T);
        var settings = MusicHybridSettings.Defaults();
        generation.ConfigureVariation(MusicHybridCatalog.Variation, settings);
        generation.SetHybridStudioAvailable(true);
        generation.UpdateState(true, false, false, true);
        Assert.AreEqual(Visibility.Collapsed, generation.Tuning.Visibility);
        Assert.AreEqual(Visibility.Collapsed, generation.AudioTaskButton.Visibility);
        var preview = ScenarioNavigationTests.LogicalDescendants(generation).OfType<MusicFlashPreviewButton>().Single();
        Assert.AreEqual(Visibility.Collapsed, preview.Visibility);
        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        var left = Find<RadioButton>(generation, "Plan.Flash");
        var right = Find<RadioButton>(generation, "Plan.Ftw");
        Assert.IsGreaterThan(75d, left.ActualWidth);
        Assert.IsTrue(left.TranslatePoint(new Point(left.ActualWidth, 0), generation).X < right.TranslatePoint(new(), generation).X);
        Capture("idle");
        var badges = Enumerable.Range(1, 3).Select(i => Find<StackPanel>(generation, "Step." + i)).ToArray();
        generation.UpdateState(true, true, false, true);
        generation.SetHybridStep(1, "done");
        generation.SetHybridStep(2, "running");
        generation.SetHybridStep(3, "running");
        Assert.IsFalse(left.IsEnabled);
        Assert.AreEqual("done", badges[0].Tag);
        Assert.AreEqual("running", badges[1].Tag);
        Assert.AreEqual("running", badges[2].Tag);
        generation.SetHybridStep(3, "error");
        Capture("states");
        generation.SetHybridStep(0, "pause");
        Assert.AreEqual("done", badges[0].Tag);
        Assert.AreEqual("idle", badges[1].Tag);
        Assert.AreEqual("error", badges[2].Tag);
        generation.SetHybridStep(0, "reset");
        Assert.IsTrue(badges.All(b => b.Tag is "idle"));
        generation.UpdateState(true, false, false, true);
        generation.SetExpertSettings(settings with { Hybrid = new(SoundFtw: false) }, false);
        Assert.AreEqual(Visibility.Visible, preview.Visibility);
        Assert.IsTrue(preview.IsChecked);
        generation.ConfigureVariation(MusicFlashCatalog.Variation, MusicFlashCatalog.Defaults());
        Assert.AreEqual(Visibility.Visible, generation.Tuning.Visibility);
        Assert.AreEqual(Visibility.Visible, generation.AudioTaskButton.Visibility);
        Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(generation).OfType<MusicHybridPanel>().Any());

        void Capture(string suffix)
        {
            if (Environment.GetEnvironmentVariable("LOPATA_HYBRID_UI_PROOF") is not { Length: > 0 } dir) return;
            Directory.CreateDirectory(dir);
            host.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
            // On a detached WPF surface the duration combo's visual brush needs its first layout pass.
            bitmap.Render(host);
            host.UpdateLayout();
            bitmap.Render(host);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(dir, $"hybrid-{language}-{suffix}.png"));
            png.Save(stream);
        }
    }

    private static T Find<T>(DependencyObject root, string suffix) where T : FrameworkElement =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>().Single(x =>
            AutomationProperties.GetAutomationId(x) == "Music.Hybrid." + suffix);
}
