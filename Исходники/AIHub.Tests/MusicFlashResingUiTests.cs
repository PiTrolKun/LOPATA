using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashResingUiTests
{
    [STATestMethod]
    public void FlashSwitchesOnlyBeyondSevenSecondsAndKeepsShortFinalLinesLocal()
    {
        var range = new MusicResingRangeControl();
        range.Configure(100, new(8, 14), key => key, flash: true);
        range.Set(new(8, 15));
        Assert.IsFalse(range.IsTail);
        Assert.AreEqual(new MusicResingSpan(8, 15), range.Span);
        var changes = 0;
        range.Changed += () => changes++;
        range.Set(new(8, 15.01));
        range.Set(new(8, 40));
        Assert.AreEqual(1, changes);
        Assert.IsTrue(range.IsTail);
        Assert.AreEqual(new MusicResingSpan(8, 100), range.Span);
        range.Set(new(93, 100));
        Assert.IsFalse(range.IsTail);
        Assert.AreEqual(new MusicResingSpan(93, 100), range.Span);

        range.Configure(100, new(8, 26), key => key);
        Assert.IsFalse(range.IsTail);
        Assert.AreEqual(new MusicResingSpan(8, 26), range.Span);
    }

    [STATestMethod]
    public void EndHandleReturnsFromTailInOneKeystrokeEvenDuringTheJump()
    {
        var range = new MusicResingRangeControl();
        using var host = new HwndSource(new HwndSourceParameters("Flash range") { Width = 900, Height = 100 });
        host.RootVisual = range;
        range.Configure(180, new(60, 67), key => key, flash: true);
        range.UpdateLayout();
        var canvas = (Canvas)range.Content;
        var end = canvas.Children.OfType<Thumb>().Single(x => AutomationProperties.GetAutomationId(x) == "Music.Resing.End");
        var left = Canvas.GetLeft(end);
        void Press(Key key) => end.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, host, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
        Press(Key.Right);
        Assert.AreEqual(new MusicResingSpan(60, 180), range.Span);
        range.PlaybackPosition(45);
        Press(Key.Left);
        Assert.AreEqual(new MusicResingSpan(60, 67), range.Span);
        Assert.AreEqual(left, Canvas.GetLeft(end), 0.001);
        Assert.IsFalse(range.IsTail);
    }

    [STATestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void FlashEditorKeepsTheOriginalPromptAndLabelsTheOperationBeforeStarting(string language)
    {
        var l = new LocalizationService();
        l.Load(language);
        const string lyrics = "[Verse 1]\nLine one\nLine two\nLine three";
        var source = new MusicGenerationJob(Guid.NewGuid().ToString("N"), "", "", "Test",
            "blues", lyrics, 60, DateTime.UtcNow, [])
        {
            Variation = MusicFlashCatalog.Variation, Expert = MusicFlashCatalog.Defaults()
        };
        var timing = new MusicTimedLyrics
        {
            JobId = source.Id, Variant = 0, SourceLyrics = lyrics,
            LyricsHash = MusicTimedLyrics.HashLyrics(lyrics), AudioPayloadHash = new string('A', 64),
            DurationSeconds = 60, Provider = "test", ProviderVersion = "1",
            Lines = [new(10, 8, 2, 4), new(19, 8, 6, 9), new(28, 10, 11, 15)]
        };
        var track = new MusicTrack("", "Test", TimeSpan.FromSeconds(60), source.CreatedAt);
        using var editor = new MusicResingEditor(track, source, "", timing, TimeSpan.FromSeconds(2), l.T);
        var controls = ScenarioNavigationTests.LogicalDescendants(editor).ToArray();
        var range = controls.OfType<MusicResingRangeControl>().Single();
        var run = controls.OfType<Button>().Single(x => AutomationProperties.GetAutomationId(x) == "Music.Resing.Generate");
        var hint = controls.OfType<TextBlock>().Single(x => AutomationProperties.GetAutomationId(x) == "Music.Resing.TextHint");
        var karaoke = controls.OfType<TextBox>().Single(x => AutomationProperties.GetAutomationId(x) == "Music.Resing.Karaoke");
        var edit = controls.OfType<TextBox>().Single(x => AutomationProperties.GetAutomationId(x) == "Music.Resing.Text");
        Assert.IsFalse(controls.OfType<CheckBox>().Any(x => Equals(x.Content, l.T("Music.Resing.Guidance"))));
        Assert.AreEqual(new MusicResingSpan(2, 8), range.Span);
        Assert.AreEqual(l.T("Music.Resing.Generate"), run.Content);
        karaoke.Select(10, 28);
        Assert.AreEqual(new MusicResingSpan(2, 60), range.Span);
        Assert.AreEqual(l.T("Music.Resing.FlashTail"), run.Content);
        StringAssert.Contains(hint.Text, l.T("Music.Resing.FlashTailHint"));
        Assert.IsNull(editor.Input().Guidance);
        Assert.AreEqual(new MusicFtwPrompt(source.Style, lyrics), editor.Input().Prompt);
        range.Set(new(2, 9));
        edit.Text = "New lyrics";
        Assert.AreEqual(l.T("Music.Resing.Generate"), run.Content);
        Assert.AreEqual(new MusicFtwPrompt("blues", "[Verse 1]\nNew lyrics\nLine three"), editor.Input().Prompt);
        range.Set(new(2, 9.01));
        Assert.AreEqual("[Verse 1]\nNew lyrics\nLine three", editor.Input().Lyrics);
        edit.Text = "Custom ending";
        range.Set(new(2, 9));
        Assert.AreEqual("New lyrics", edit.Text);
        range.Set(new(2, 9.01));
        Assert.AreEqual("Custom ending", edit.Text);
        Assert.AreEqual("[Verse 1]\nCustom ending", editor.Input().Lyrics);
        editor.SetBusy(true, false);
        Assert.IsFalse(run.IsEnabled);
        Assert.IsFalse(range.IsEnabled);
    }
}
