using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicAudioTaskUiTests
{
    private static void SavePreview(Window window, string name)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "music-cover-ui");
        Directory.CreateDirectory(directory);
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(stream);
    }

    private static void ApplyTheme(Window window, bool dark)
    {
        window.Resources["TextPrimaryBrush"] = dark ? Brushes.White : Brushes.Black;
        window.Resources["TextSecondaryBrush"] = Brushes.Gray;
        window.Resources["PanelBrush"] = dark ? new SolidColorBrush(Color.FromRgb(23,32,50)) : Brushes.White;
        window.Resources["InputBrush"] = window.Resources["PanelBrush"];
        window.Resources["SecondaryButtonBackgroundBrush"] = window.Resources["PanelBrush"];
        window.Resources["WindowBackgroundBrush"] = dark ? new SolidColorBrush(Color.FromRgb(16,24,39)) : Brushes.WhiteSmoke;
        window.Resources["LineBrush"] = Brushes.Gray; window.Resources["AccentBrush"] = Brushes.RoyalBlue; window.Resources["UiBodyFontSize"] = 14d;
    }

    [TestMethod, DataRow("ru", false, MusicAudioTaskMode.Cover), DataRow("en", true, MusicAudioTaskMode.Cover),
        DataRow("ru", true, MusicAudioTaskMode.Restore), DataRow("ru", true, MusicAudioTaskMode.StyleAndVoice),
        DataRow("en", false, MusicAudioTaskMode.StyleAndVoice)]
    public Task FlashUsesTheSelectedTrackAndKeepsSampleWordsSeparate(string language, bool chords, MusicAudioTaskMode mode) => ScenarioNavigationTests.Sta(() => {
        var l = new LocalizationService(); l.Load(language);
        var track = Path.GetFullPath("Моя песня.mp3");
        var sample = mode == MusicAudioTaskMode.StyleAndVoice;
        var task = new MusicAudioTask { References = [new(Path.GetFullPath("reference.wav"))],
            Source = sample ? new(Path.GetFullPath("Another.wav")) : null };
        var window = new MusicAudioTaskWindow(null, MusicFlashCatalog.Variation, task, "New lyrics", track, l.T) {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowInTaskbar = false
        };
        ApplyTheme(window, language == "ru");
        Exception? failure = null;
        window.ContentRendered += (_, _) => {
            try {
                var elements = ScenarioNavigationTests.LogicalDescendants(window).ToArray();
                T Find<T>(string id) where T : DependencyObject => elements.OfType<T>().Single(x =>
                    AutomationProperties.GetAutomationId(x) == "Music.Transform." + id);
                var tabs = elements.OfType<TabControl>().Single();
                Assert.AreEqual(l.T("Music.Transform.FlashTitle"), window.Title);
                CollectionAssert.AreEqual(new[] { l.T("Music.Transform.TabCover"), l.T("Music.Transform.Mode.StyleAndVoice"), l.T("Music.Transform.Mode.Restore") },
                    tabs.Items.OfType<TabItem>().Select(t => t.Header.ToString()).ToArray());
                Assert.AreEqual(0, tabs.SelectedIndex);
                Assert.IsFalse(elements.OfType<TextBlock>().Any(t => t.Text.Contains("Music.Transform.")));
                Assert.IsFalse(elements.Select(AutomationProperties.GetAutomationId).Any(id =>
                    id is "Music.Transform.AddReferences" or "Music.Transform.Mode" or "Music.Transform.Strength"));
                Find<CheckBox>("Enabled").IsChecked = true;
                Find<CheckBox>("KeepHarmony").IsChecked = chords;
                Assert.AreEqual(l.T(chords ? "Music.Transform.FlashMelodyChords" : "Music.Transform.FlashMelody"), Find<TextBlock>("InputUsage").Text);
                Find<TextBox>("SourceLyrics").Text = "Original";
                Assert.AreEqual("New lyrics", Find<TextBox>("Lyrics").Text);
                tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(t => Equals(t.Tag, mode));
                window.UpdateLayout();
                if (sample) {
                    Assert.IsFalse(Find<Button>("EmbeddedLyrics").IsVisible);
                    Assert.IsFalse(Find<Button>("UseSourceLyrics").IsVisible);
                    Assert.IsTrue(Find<Button>("RecognizeSample").IsVisible);
                    Assert.IsTrue(Find<Button>("ListenSample").IsVisible);
                    Assert.AreEqual("", Find<TextBox>("SampleLyrics").Text);
                    Find<TextBox>("SampleLyrics").Text = "Previous song";
                }
                Find<Button>("Current").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (sample) {
                    var words = Find<TextBox>("SampleLyrics");
                    Assert.AreEqual("", words.Text);
                    Assert.AreEqual("12", Find<TextBox>("SampleEnd").Text);
                    words.Text = "Previous segment";
                    Find<TextBox>("SampleStart").Text = "10,5";
                    Assert.AreEqual("", words.Text);
                    words.Text = "Another segment";
                    Find<TextBox>("SampleEnd").Text = "25";
                    Assert.AreEqual("", words.Text);
                    words.Text = "Selected words";
                    Assert.AreEqual("New lyrics", Find<TextBox>("Lyrics").Text);
                }
                SavePreview(window, language + "-" + MusicFlashCatalog.Variation + (sample ? "-sample" : mode == MusicAudioTaskMode.Restore ? "-processing" : ""));
                Find<Button>("Apply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            } catch (Exception e) { failure = e; }
            finally { if (window.IsVisible) window.Close(); }
        };
        var applied = window.ShowDialog();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        Assert.IsTrue(applied == true && window.Result.Enabled);
        Assert.AreEqual(mode, window.Result.Mode);
        Assert.AreEqual(track, window.Result.Source?.Path);
        Assert.AreEqual(chords && !sample, window.Result.KeepHarmony);
        Assert.AreEqual(sample ? "Selected words" : "Original", window.Result.SourceLyrics);
        if (sample) {
            Assert.AreEqual(10.5, window.Result.Source!.Start);
            Assert.AreEqual(25d, window.Result.Source.End);
        }
        Assert.AreEqual("New lyrics", window.Lyrics);
        Assert.AreEqual(1, window.Result.References.Length);
        Assert.IsFalse(MusicAudioInputPolicy.ActiveReferences(window.Result, MusicFlashCatalog.Variation).Any());
    });

    [TestMethod, DataRow("ru", true), DataRow("en", false)]
    public Task WindowOffersModelCapabilitiesWithoutUntranslatedLabels(string language, bool dark) => ScenarioNavigationTests.Sta(() => {
        var l = new LocalizationService(); l.Load(language);
        foreach (var variation in new[] { MusicAceCatalog.Variation, MusicStudioRuntime.Variation, MusicHeartMuLaCatalog.Variation }) {
            var window = new MusicAudioTaskWindow(null, variation, new() { References = [new(Path.GetFullPath("reference.wav"))] }, "Words\nMore words", null, l.T);
            ApplyTheme(window, dark);
            try {
                window.Show(); window.UpdateLayout();
                var elements = ScenarioNavigationTests.LogicalDescendants(window).ToArray();
                Assert.IsFalse(elements.OfType<TextBlock>().Any(t => t.Text.Contains("Music.Transform.")));
                var sourceWords = elements.OfType<System.Windows.Controls.TextBox>().Single(t => AutomationProperties.GetAutomationId(t) == "Music.Transform.SourceLyrics");
                Assert.IsTrue(sourceWords.IsVisible); sourceWords.Text = "Оригинальные слова / Source words";
                var targetWords = elements.OfType<System.Windows.Controls.TextBox>().Single(t => AutomationProperties.GetAutomationId(t) == "Music.Transform.Lyrics");
                Assert.AreEqual("Words\nMore words", targetWords.Text);
                Assert.IsTrue(elements.OfType<System.Windows.Controls.Button>().Any(b => AutomationProperties.GetAutomationId(b) == "Music.Transform.OpenSourceText"));
                var usage = elements.OfType<TextBlock>().Single(t => AutomationProperties.GetAutomationId(t) == "Music.Transform.InputUsage");
                Assert.AreEqual(l.T("Music.Transform.UsageOff"), usage.Text);
                var tabs = elements.OfType<TabControl>().Single(); Assert.AreEqual(3, tabs.Items.Count);
                var referenceControls = elements.OfType<StackPanel>().Single(t => AutomationProperties.GetAutomationId(t) == "Music.Transform.ReferenceControls");
                var referenceRole = elements.OfType<TextBlock>().Single(t => AutomationProperties.GetAutomationId(t) == "Music.Transform.ReferenceRole");
                var referenceEnabled = elements.OfType<System.Windows.Controls.CheckBox>().Single(t => AutomationProperties.GetAutomationId(t) == "Music.Transform.Reference.Enabled");
                foreach (var tab in tabs.Items.OfType<TabItem>().Where(t => t.IsEnabled)) {
                    tabs.SelectedItem = tab; window.UpdateLayout();
                    var mode = tabs.SelectedIndex == 1 ? MusicAudioTaskMode.NewSong : tabs.SelectedIndex == 0 ? MusicAudioTaskMode.Cover
                        : variation == MusicAceCatalog.Variation ? MusicAudioTaskMode.Repaint : MusicAudioTaskMode.Restore;
                    Assert.AreEqual(MusicAudioInputPolicy.AllowsReferences(variation, mode), referenceControls.IsEnabled);
                    Assert.AreEqual(l.T(MusicAudioInputPolicy.ReferenceHintKey(variation, mode)), referenceRole.Text);
                    Assert.IsTrue(referenceEnabled.IsChecked == true, "Changing modes must preserve reference choices.");
                }
                Assert.IsTrue(elements.OfType<System.Windows.Controls.Button>().Any(b => AutomationProperties.GetAutomationId(b) == "Music.Transform.RecognizeLyrics"));
                tabs.SelectedIndex = 0;
                SavePreview(window, language + "-" + variation);
                referenceRole.BringIntoView();
                SavePreview(window, language + "-" + variation + "-references");
            } finally { window.Close(); }
        }
    });
}
