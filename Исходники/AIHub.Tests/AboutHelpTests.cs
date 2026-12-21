using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class AboutHelpTests
{
    private static Dictionary<string, string> ReadBuiltInText(string language)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Localization", language + ".json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    }

    [TestMethod]
    public void BuiltInGuidesCoverMusicAndVideoWithoutLanguageFallback()
    {
        const string prefix = "About.Guide.";
        var russian = ReadBuiltInText("ru");
        var english = ReadBuiltInText("en");
        static string[] GuideKeys(Dictionary<string, string> text) =>
            text.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();

        CollectionAssert.AreEquivalent(GuideKeys(russian), GuideKeys(english));
        foreach (var text in new[] { russian, english })
        {
            foreach (var key in GuideKeys(text))
                Assert.IsFalse(string.IsNullOrWhiteSpace(text[key]) || text[key] == key, key);

            Assert.AreEqual(text["SoundWorkshop.Title"], text[prefix + "SoundWorkshopTitle"]);
            StringAssert.Contains(text[prefix + "SoundWorkshop"], text["SoundWorkshop.Save"]);
            var music = text[prefix + "Music"];
            StringAssert.Contains(music, "ACE Music V1 Flash");
            StringAssert.Contains(music, "Flash + YuE2 FTW");
            StringAssert.Contains(music, text["SoundWorkshop.Title"]);
            StringAssert.Contains(music, text["Music.Resing.Open"]);
            var video = text[prefix + "Video"];
            StringAssert.Contains(video, ".lopataVRP");
            foreach (var name in new[] { "VideoGeneration", "SongClip", "Shorts", "VideoRepair",
                                         "LyricVideo", "PhotoNarrator", "VideoEditor", "VideoUpscale", "VideoConverter" })
                StringAssert.Contains(video, text[name + ".Title"]);
        }
    }

    [TestMethod]
    public async Task HelpSectionsRenderLocalizedContentInBothLanguagesAndThemes()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var language in new[] { "ru", "en" })
                foreach (var dark in new[] { false, true })
                {
                    var localizer = new LocalizationService(); localizer.Load(language);
                    var owner = new Window { Width = 460, Height = 360, ShowActivated = false, ShowInTaskbar = false };
                    owner.Resources["PanelBrush"] = dark ? Brushes.Black : Brushes.White;
                    owner.Resources["TextPrimaryBrush"] = dark ? Brushes.White : Brushes.Black;
                    owner.Show();
                    var help = new AboutWindow(owner, "LOPATA", "0.3.32-dev", localizer.T, () => { });
                    const string modelsKey = "About.HuggingFaceModels";
                    const string modelsUrl = "https://huggingface.co/LOPATA-AI-Hub";
                    var models = Descendants(help).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == modelsKey);
                    var label = localizer.T(modelsKey);
                    Assert.AreNotEqual(modelsKey, label);
                    Assert.AreEqual(label, AutomationProperties.GetName(models));
                    Assert.AreEqual(modelsUrl, AutomationProperties.GetHelpText(models));
                    Assert.AreEqual(label + "\n" + modelsUrl, models.ToolTip);
                    Assert.IsTrue(models.Content is Image { Source: BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } });
                    const string telegramKey = "About.TelegramGroup";
                    const string telegramUrl = "https://t.me/LOPATA_AI_Hub";
                    var telegram = Descendants(help).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == telegramKey);
                    var group = localizer.T(telegramKey);
                    StringAssert.Contains(group, "Telegram");
                    Assert.AreEqual(group, AutomationProperties.GetName(telegram));
                    Assert.AreEqual(telegramUrl, AutomationProperties.GetHelpText(telegram));
                    Assert.AreEqual(group + "\n" + telegramUrl, telegram.ToolTip);
                    Assert.AreSame(models.Parent, telegram.Parent);
                    Assert.IsTrue(telegram.Content is Canvas { Width: 24, Height: 24, Children.Count: 2 });
                    const string bilibiliUrl = "https://space.bilibili.com/3744986772278590";
                    var links = ((WrapPanel)models.Parent).Children;
                    var bilibili = links.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "About.BilibiliChannel");
                    var channel = language == "ru" ? "Канал ЛОПАТА на Bilibili" : "LOPATA channel on Bilibili";
                    Assert.AreEqual(channel, AutomationProperties.GetName(bilibili));
                    Assert.AreEqual(bilibiliUrl, AutomationProperties.GetHelpText(bilibili));
                    Assert.AreEqual(channel + "\n" + bilibiliUrl, bilibili.ToolTip);
                    Assert.IsTrue(bilibili.Content is System.Windows.Shapes.Path { Width: 24, Height: 24, Data: not null });
                    Assert.AreEqual("About.YouTubeChannel", AutomationProperties.GetAutomationId(links[links.IndexOf(bilibili) - 1]));
                    Assert.AreEqual(links.IndexOf(models) - 1, links.IndexOf(bilibili));
                    var sections = Descendants(help).OfType<Expander>().ToArray();
                    var guide = ReadBuiltInText(language);
                    var keys = guide.Keys.Where(k => k.StartsWith("About.Guide.", StringComparison.Ordinal)
                                                     && !k.EndsWith("Title", StringComparison.Ordinal)).ToArray();
                    Assert.AreEqual(keys.Length, sections.Count(s => s.Content is TextBlock));
                    foreach (var key in keys)
                    {
                        var title = localizer.T(key + "Title");
                        Assert.AreNotEqual(key + "Title", title);
                        var section = sections.Single(s => s.Header is TextBlock heading && heading.Text == title);
                        section.IsExpanded = true;
                        Assert.AreEqual(localizer.T(key), ((TextBlock)section.Content).Text, key);
                        Assert.IsFalse(((TextBlock)section.Content).Text.StartsWith("About.", StringComparison.Ordinal));
                        Assert.AreEqual(owner.Resources["TextPrimaryBrush"], ((TextBlock)section.Content).Foreground);
                    }
                    help.Measure(new Size(760, 640)); help.Arrange(new Rect(0, 0, 760, 640)); help.UpdateLayout();
                    Assert.IsTrue(Descendants(help).OfType<ScrollViewer>().Any());
                    help.Close(); owner.Close();
                }
                done.SetResult();
            }
            catch (Exception error) { done.SetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        yield return parent;
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        foreach (var descendant in Descendants(child)) yield return descendant;
    }
}
