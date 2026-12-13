using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    [DataRow("ru", true)]
    [DataRow("en", false)]
    public Task ChineseScenesAndCaptionsSwitchWithoutChangingGenerationInput(string language, bool russian) => OnUi(async () =>
    {
        using var fixture = new Fixture(language);
        const string lyric = "天边有一道光";
        const string original = "镜头缓缓向山谷推进。";
        const string english = "The camera moves slowly into the valley.";
        const string translated = "Камера медленно движется вглубь долины.";
        var caption = russian ? "На горизонте виден свет" : "A light is visible on the horizon";
        var attempt = fixture.Control(fixture.Project()).SelectStartAttempt() with
        { Lyrics = lyric, Timings = $"[00:00.50]{lyric}", ConfirmedTiming = null };
        var analysis = new SongClipMontageAnalysis { Slots = [new(1, 0, 3)] };
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        version.AcceptPrefix(new SongClipMontagePlan
        {
            Assistants = [new("executor", "Executor", "test-pin", "script planning")],
            Shots = [new(1, 0, 3, english, [lyric], "fresh", false, [], "wide", "eye_level")]
        });
        var scene = version.Scenes[0];
        scene.Revisions[0] = scene.Current with { ChineseText = original, RussianText = translated };
        var script = new SongClipScreenwriter(attempt, fixture.Store);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(SongClipScreenwriter).GetProperty(nameof(SongClipScreenwriter.State), flags)!
            .SetValue(script, new SongClipScreenwriterState { Analysis = analysis, SourceBinding = "test-binding", Versions = [version] });
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => throw new InvalidOperationException("Cached translation must not start a model."),
            _ => Task.CompletedTask, () => russian);
        var cache = (Dictionary<string, string>)editor.GetType().GetField(russian ? "_chineseToRussian" : "_chineseToEnglish", flags)!
            .GetValue(editor)!;
        cache[lyric] = caption;
        var host = Host(editor, dark: russian, 1340, 820);
        try
        {
            host.Show();
            Flush(host);
            var button = Find<Button>(editor, "Screenwriter.Language");
            Assert.AreEqual(Visibility.Visible, button.Visibility);
            Assert.AreEqual(russian ? "中文/RU" : "中文/EN", button.Content);
            var description = Find<TextBox>(editor, "Screenwriter.Scene.1");
            var line = Find<TextBlock>(editor, "Screenwriter.TimingLyrics.1");
            Assert.AreEqual(original, description.Text);
            Assert.AreEqual(lyric, line.Text);
            var toggle = editor.GetType().GetMethod("SwitchLanguageAsync", flags)!;
            await (Task)toggle.Invoke(editor, null)!;
            Assert.AreEqual(russian ? translated : english, description.Text);
            Assert.AreEqual(caption, line.Text);
            Assert.IsFalse(description.IsReadOnly);
            await (Task)toggle.Invoke(editor, null)!;
            Assert.AreEqual(original, description.Text);
            Assert.AreEqual(lyric, line.Text);
            Assert.AreEqual(english, version.CurrentPlan().Shots.Single().Prompt);
            Assert.AreEqual(lyric, version.CurrentPlan().Shots.Single().LyricAnchors.Single());
            Assert.AreEqual(.5, script.Lyrics.Timings.Single().StartSeconds);
            Assert.IsFalse(editor.HasUncommittedInput);
            var format = russian ? SongClipScriptLanguage.Russian : SongClipScriptLanguage.English;
            var markdown = SongClipScreenwriterMarkdown.Export(attempt, script.State!, version, format);
            var imported = SongClipScreenwriterMarkdown.Read(markdown.Replace(russian ? translated : english, original),
                attempt, script.State!, version);
            Assert.AreEqual(original, SongClipScreenwriterMarkdown.EditsToApply(imported, attempt, script.State!, version).Single().Text);
            Assert.ThrowsExactly<SongClipMarkdownException>(() =>
                SongClipScreenwriterMarkdown.ValidateEdit(version, 1, original, SongClipScriptLanguage.English));
        }
        finally { host.Close(); }
    });
}

public sealed partial class SongClipMontagePlanTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ChineseDescriptionPreservesTheOriginalAndRequestsTheTargetLanguage(bool russian)
    {
        const string source = "<Subject 1> 站在河边。";
        const string en = "<Subject 1> stands by the river.";
        const string ru = "<Subject 1> стоит у реки.";
        var instructions = "";
        var result = await SongClipScreenwriterTranslation.TranslateAsync(source, russian, (system, _, _, _, _) =>
        {
            instructions = system;
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { text = russian ? ru : en }), Assistant));
        }, default);
        Assert.Contains("Chinese", instructions);
        Assert.Contains(russian ? "Russian" : "English", instructions);
        Assert.AreEqual(source, result.ChineseText);
        Assert.AreEqual(russian ? source : en, result.Text);
        Assert.AreEqual(russian ? ru : null, result.RussianText);
        foreach (var invalid in new[] { "<Subject 1> кадр 站在河边", russian ? ru.Replace("1", "2") : en.Replace("1", "2") })
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                SongClipScreenwriterTranslation.TranslateAsync(source, russian, (_, _, _, _, _) =>
                    Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { text = invalid }), Assistant)), default));
    }
}
