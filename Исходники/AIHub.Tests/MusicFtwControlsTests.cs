using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using AIHub.Controls;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class MusicFtwControlsTests
{
    [TestMethod]
    [DataRow(520, 360)]
    [DataRow(360, 540)]
    public Task FtwCirclesShareTheAvailableSpace(int width, int height) => ScenarioNavigationTests.Sta(() =>
    {
        var localization = new LocalizationService();
        localization.Load("ru");
        var control = new MusicTuningControl();
        control.Localize(localization.T);
        control.Refresh(MusicFtwCatalog.Defaults(MusicFtwCatalog.Bf16));
        Arrange(control, width, height);

        var upper = Find<ModelBubbleControl>(control, "Music.Tuning.Bubble");
        var lower = Find<ModelBubbleControl>(control, "Music.Ftw.Guidance.Circle");
        Assert.IsTrue(upper.ActualHeight > 70);
        Assert.AreEqual(upper.ActualHeight, lower.ActualHeight, 1);
        var upperY = upper.TranslatePoint(new Point(), control).Y;
        var lowerY = lower.TranslatePoint(new Point(), control).Y;
        Assert.IsTrue(upperY + upper.ActualHeight <= lowerY && lowerY + lower.ActualHeight <= height);
    });

    [TestMethod]
    [DataRow(1460, 760)]
    [DataRow(1280, 690)]
    public Task WholeFtwWorkspaceKeepsBothCirclesAndTheBannerVisible(int width, int height) => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new MusicProjectTests.Files();
        using var workspace = new MusicWorkspaceControl(new(Path.Combine(files.Root, "projects")),
            new(Path.Combine(files.Root, "jobs")), new(Path.Combine(files.Root, "output.json")));
        var localization = new LocalizationService();
        localization.Load("ru");
        workspace.Resources["WindowBackgroundBrush"] = Brushes.Black;
        workspace.Resources["PanelBrush"] = new SolidColorBrush(Color.FromRgb(22, 30, 47));
        workspace.Resources["TextPrimaryBrush"] = Brushes.White;
        workspace.Resources["TextSecondaryBrush"] = Brushes.LightSteelBlue;
        workspace.Resources["SecondaryButtonBackgroundBrush"] = Brushes.DarkSlateGray;
        workspace.Resources["LineBrush"] = Brushes.SlateGray;
        workspace.Resources["AccentBrush"] = Brushes.RoyalBlue;
        workspace.Resources["UiBodyFontSize"] = 13d;
        workspace.Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) });
        workspace.Localize(localization.T);
        workspace.Generation.ConfigureVariation(MusicFtwCatalog.Bf16, MusicFtwCatalog.Defaults(MusicFtwCatalog.Bf16));
        var host = new Border { Child = workspace, Background = new SolidColorBrush(Color.FromRgb(17, 24, 39)) };
        Arrange(host, width, height);

        var banner = Find<TextBlock>(workspace, "Music.Ftw.Experimental");
        Assert.AreEqual(Visibility.Visible, banner.Visibility);
        var upper = Find<ModelBubbleControl>(workspace.Generation.Tuning, "Music.Tuning.Bubble");
        var lower = Find<ModelBubbleControl>(workspace.Generation.Tuning, "Music.Ftw.Guidance.Circle");
        var seedDetail = Find<TextBlock>(workspace.Generation.Tuning, "Music.Ftw.ScoreSeed.Value");
        var ftw = Descendants(workspace.Generation.Tuning).OfType<MusicFtwGuidanceControl>().Single();
        if (Environment.GetEnvironmentVariable("LOPATA_FTW_RENDER_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
            using var image = File.Create(Path.Combine(directory, $"ftw-{width}.png"));
            png.Save(image);
        }

        Assert.IsTrue(upper.ActualHeight > 70, $"Circle height {upper.ActualHeight}; workspace height {height}");
        Assert.AreEqual(upper.ActualHeight, lower.ActualHeight, 1);
        Assert.IsTrue(banner.TranslatePoint(new Point(), workspace).Y + banner.ActualHeight <
            upper.TranslatePoint(new Point(), workspace).Y);
        Assert.IsTrue(lower.TranslatePoint(new Point(), workspace).Y + lower.ActualHeight < height);
        Assert.IsTrue(seedDetail.TranslatePoint(new Point(), ftw).Y + seedDetail.ActualHeight <= ftw.ActualHeight + 1);
        workspace.Generation.ConfigureVariation(MusicComponentCatalog.ModelId, new());
        Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
    });

    [TestMethod]
    public Task ManualSeedAndCommonGuidanceUseTheExpertSettings() => ScenarioNavigationTests.Sta(() =>
    {
        var localization = new LocalizationService();
        localization.Load("ru");
        var control = new MusicTuningControl();
        control.Localize(localization.T);
        var settings = MusicFtwCatalog.Defaults(MusicFtwCatalog.Q8);
        control.Refresh(settings);
        control.SettingsChanged += changed => settings = changed;
        Arrange(control, 520, 400);

        var automatic = Find<CheckBox>(control, "Music.Ftw.ScoreSeed.Auto");
        var seed = Find<Slider>(control, "Music.Ftw.ScoreSeed");
        var separate = Find<CheckBox>(control, "Music.Ftw.Guidance.SeparateLyrics");
        Assert.IsFalse(seed.IsEnabled);
        automatic.IsChecked = false;
        seed.Value = 123456789;
        Assert.AreEqual(123456789, settings.Ftw!.ScoreSeed);
        Assert.AreEqual(2.4, settings.Get("cfg_scale"));
        control.Refresh(settings with { Ftw = settings.Ftw with { ScoreSeed = 42 } });
        Assert.AreEqual(42d, seed.Value);
        automatic.IsChecked = true;
        Assert.IsNull(settings.Ftw!.ScoreSeed);
        separate.IsChecked = false;
        Assert.IsFalse(Find<ModelBubbleControl>(control, "Music.Ftw.Guidance.Circle").IsEnabled);
        var guidance = Find<Slider>(control, "Music.Tuning.Guidance");
        Assert.AreEqual(Visibility.Visible, ((FrameworkElement)((FrameworkElement)guidance.Parent).Parent).Visibility);
        guidance.Value = 3.42;
        Assert.AreEqual(3.42, settings.Get("cfg_scale"), .0001);
        Assert.AreEqual(1.6, settings.Ftw!.LyricsGuidance);
    });

    private static void Arrange(FrameworkElement element, int width, int height)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            element.Measure(new(width, height));
            element.Arrange(new Rect(0, 0, width, height));
            element.UpdateLayout();
        }
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        Descendants(root).OfType<T>().Single(item => AutomationProperties.GetAutomationId(item) == id);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Descendants(child)) yield return descendant;
    }
}
