using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using Part = AIHub.Services.SongClip.SongClipInspectionDocument.Part;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipInspectionTests
{
    private static Func<string, string> Localize(string language = "ru")
    {
        var resources = new LocalizationService();
        resources.Load(language);
        return resources.T;
    }

    private static SongClipAttempt Attempt() => new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
        "song.wav", "", "Весна", "", "", SongClipProject.DefaultDenoSettings() with
        { Deno = SongClipUltra.Create("RV91", 3840, 2160), Prompt = "Корабль возвращается в порт." }, "", 1)
        { Model = H3MusicRunner.ModelId, LightPro = true };

    internal static SongClipMontagePlan Plan(int count) => new()
    {
        Shots = Enumerable.Range(1, count).Select(i => new SongClipMontageShot(i, (i - 1) * 2.25, 2.25,
            $"Shot {i}.", [$"Line {i}."], "cut", true, [1], "wide", "eye_level")).ToArray(),
        Assistants = [new("planner", "Test planner", "1.0", "song-to-clip semantic planning")]
    };

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void CreditsDistinguishLightProFromStandardUltraAndLegacy(string language)
    {
        var l = Localize(language);
        var attempt = Attempt();
        var regular = SongClipRunMode.From(attempt with { LightPro = false });
        var mode = SongClipRunMode.From(attempt);
        var facts = new OutputProvenance { SongClipMode = mode, GenerationSeconds = 61,
            Models = [new("M", "Film engine", "", "video decoder")] }.Json();
        var metadata = CreditMetadata.Create([], facts, null, l).Text;
        var label = "ULTRA LOPATA · " + l("SongClip.Ultra.DetailPlus");
        StringAssert.Contains(metadata.Video, l("SongClip.Credits.Mode") + "\nlightPRO · " + label);
        StringAssert.Contains(metadata.Video, "Film engine");
        StringAssert.Contains(metadata.Video, "00:01:01");
        Assert.IsFalse(metadata.EditableVideo.Contains("lightPRO"));
        var hidden = new SongClipCredits(Defaults: new(""));
        Assert.IsTrue(metadata.Apply(hidden, "a").Video.Contains("lightPRO"));
        var ordinary = CreditMetadata.Create([], null, null, l, runMode: regular).Text;
        Assert.AreEqual("", ordinary.Apply(hidden, "b").Video);
        Assert.IsFalse(ordinary.Video.Contains("lightPRO"));
        StringAssert.Contains(ordinary.Video, label);
        var edited = ordinary.Apply(new(Defaults: new("Edited.")), "b");
        StringAssert.Contains(edited.Video, "Edited.");
        var old = new SongClipResult("old", "old.mp4", H3MusicRunner.ModelId, 20, DateTimeOffset.UtcNow);
        Assert.IsNull(SongClipRunMode.From(old));
        Assert.AreEqual("Deno RTX", SongClipRunMode.Label(SongClipRunMode.From(old with { Mode = SongClipDeno.Mode }), l));
        Assert.AreEqual(label, SongClipRunMode.Label(SongClipRunMode.From(old with { UltraProfile = "RV91" }), l));
        StringAssert.Contains(CreditMetadata.Create([], null, null, l, hasResult: true).Text.Video, l("SongClip.Credits.ModeUnknown"));
        var planned = CreditMetadata.Create([], null, null, l, runMode: mode, planned: true);
        StringAssert.Contains(planned.Text.Video, l("SongClip.Credits.ModePlanned"));
    }

    [TestMethod]
    public async Task ScriptAndPlotSurviveResumeAndExportIndependently()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var plan = Plan(2);
        var analysis = new SongClipMontageAnalysis { Slots = [new(1, 0, 2.25), new(2, 2.25, 4.5)] };
        var attempt = Attempt() with
        {
            ApprovedScript = new(analysis, plan, "binding", []),
            InspectionNotes = new("Героиня остаётся дома.", new Dictionary<int, string> { [2] = "Оператор · Вид с воды. Ж1" })
        };
        store.EnsureAttemptSnapshot(attempt);
        var snapshot = store.Resolve(attempt.ProjectId, $"attempts/{attempt.Id}/snapshot.json");
        var saved = await File.ReadAllTextAsync(snapshot);
        var loaded = JsonSerializer.Deserialize<SongClipAttempt>(saved)!;
        store.EnsureAttemptSnapshot(loaded);
        var doc = new SongClipInspectionDocument(loaded, SongClipInspection.Initial(loaded), Localize());
        var script = doc.Markdown(Part.Script);
        StringAssert.Contains(script, "## 2 · 00:02.250–00:04.500");
        StringAssert.Contains(script, "Оператор · Вид с воды. Ж1");
        StringAssert.Contains(script, "Shot 2.");
        Assert.IsFalse(script.Contains("Героиня остаётся дома."));
        Assert.IsFalse(doc.Markdown(Part.Story).Contains("Shot 2."));
        var target = files.File("clip.md");
        await doc.SaveAsync(store, Part.Both, target, default);
        var text = await File.ReadAllTextAsync(target);
        StringAssert.Contains(text, "Героиня остаётся дома.");
        StringAssert.Contains(text, "Вид с воды");
        StringAssert.Contains(text, "lightPRO");
        StringAssert.Contains(text, "Test planner");
        Assert.IsFalse(text.Contains("Неполный документ"));
        await Assert.ThrowsAsync<OperationCanceledException>(() => doc.SaveAsync(store, Part.Story, target, new(true)));
        Assert.AreEqual(text, await File.ReadAllTextAsync(target));
        await Assert.ThrowsAsync<InvalidDataException>(() => doc.SaveAsync(store, Part.Both, snapshot, default));
        Assert.AreEqual(saved, await File.ReadAllTextAsync(snapshot));
    }

    [TestMethod]
    public async Task OnlyTheActiveAttemptCanPublishPartialAndFinalVersions()
    {
        var attempt = Attempt() with { LightPro = false, References = [new("private.png", "performer", "Singer 1")] };
        var l = Localize();
        var versions = new List<SongClipInspection>();
        using (var feed = new SongClipInspectionFeed(attempt, versions.Add))
        {
            Assert.IsNull(SongClipInspectionFeed.For(attempt with { Id = "other" }));
            Assert.IsNull(SongClipInspectionFeed.For(attempt with { ProjectId = "other" }));
            await Task.Run(() => SongClipInspectionFeed.For(attempt)!.Prefix(new[] { Plan(1) }));
            feed.Plan(Plan(5));
        }
        Assert.IsNull(SongClipInspectionFeed.For(attempt));
        var prefix = new SongClipInspectionDocument(attempt, versions[0], l).Markdown(Part.Both);
        StringAssert.Contains(prefix, "Неполный документ");
        StringAssert.Contains(prefix, "Singer 1");
        Assert.IsFalse(prefix.Contains("private.png") || prefix.Contains("Shot 5."));
        var final = new SongClipInspectionDocument(attempt, versions[1], l).Markdown(Part.Both);
        StringAssert.Contains(final, "Shot 5.");
        StringAssert.Contains(final, attempt.Settings.Prompt);
        StringAssert.Contains(final, l("SongClip.Inspect.NoStory"));
        Assert.IsFalse(final.Contains("Неполный документ"));
    }
}

public sealed partial class SongClipLayoutTests
{
    [TestMethod]
    [DataRow("ru", 1.0)]
    [DataRow("en", 1.25)]
    public Task InspectionReadsSelectedAndLiveFramesWithoutAffectingTheRender(string language, double scale) => OnUi(() =>
    {
        using var ui = new ObservationHost(language, scale);
        var story = Find<Button>(ui.Page, "Inspect.OpenStory");
        var script = Find<Button>(ui.Page, "Inspect.OpenScript");
        Assert.IsFalse(story.IsVisible || script.IsVisible);
        var send = ui.Begin();
        ui.Tick();
        AssertFullyVisible(story, ui.Page);
        AssertFullyVisible(script, ui.Page);
        using var feed = (SongClipInspectionFeed)ui.Call("ObserveInspection", ui.Attempt)!;
        feed.Plan(SongClipInspectionTests.Plan(12));
        SongClipPreviewFrame Frame(int scene) => new(SongClipLivePreviewTests.TinyFrame(), SongClipPreviewKind.Deno,
            scene, 1, 1, 3) { Slot = new(scene, scene, scene + 1) };
        send(Frame(4));
        send(Frame(7));
        ui.Tick();
        Click(Find<Button>(ui.Page, "Frame.0"));
        ui.Tick();
        Click(script);
        var window = ui.Field<SongClipInspectionWindow>("_inspectionWindow");
        FlushLayout(window);
        var reader = Find<RichTextBox>(window, "Inspect.Script.Text");
        Assert.IsTrue(reader.IsReadOnly && ui.Host.IsEnabled);
        StringAssert.Contains(new TextRange(reader.Document.ContentStart, reader.Document.ContentEnd).Text, "Shot 12.");
        var frames = Find<TextBlock>(window, "Inspect.Script.Frames");
        StringAssert.Contains(frames.Text, "4");
        StringAssert.Contains(frames.Text, "7");
        Click(Find<Button>(window, "Inspect.Script.Next"));
        FlushLayout(window);
        var offset = reader.VerticalOffset;
        send(Frame(8)); ui.Tick();
        FlushLayout(window);
        Assert.AreEqual(offset, reader.VerticalOffset, Tolerance);
        StringAssert.Contains(frames.Text, "8");
        StringAssert.Contains(Find<TextBlock>(ui.Page, "LivePreview.Caption").Text, "4");
        foreach (var width in new[] { 1280, 1920 })
        {
            ui.Host.Width = width;
            ui.Tick();
            AssertFullyVisible(story, ui.Page);
            AssertFullyVisible(script, ui.Page);
            AssertLeftOf(Bounds(Find<Button>(ui.Page, "Frames.Follow"), ui.Page), Bounds(story, ui.Page), "story");
            AssertLeftOf(Bounds(story, ui.Page), Bounds(script, ui.Page), "script");
        }
        Click(story);
        Assert.IsFalse(window.IsVisible);
        var plot = ui.Field<SongClipInspectionWindow>("_inspectionWindow");
        FlushLayout(plot);
        Assert.IsTrue(Find<RichTextBox>(plot, "Inspect.Story.Text").IsReadOnly);
        ui.ChangeProject();
        Assert.IsFalse(plot.IsVisible || story.IsVisible || script.IsVisible);
    });
}

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    public Task InspectionLocksArtworkForLightProResultOnly() => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        var normal = new SongClipResult("a", "a.mp4", H3MusicRunner.ModelId, 10, DateTimeOffset.UtcNow)
            { Mode = SongClipDeno.Mode, UltraProfile = "RV91" };
        project.Results.Add(normal);
        project.Results.Add(normal with { Id = "b", File = "b.mp4", LightPro = true });
        fixture.Store.Save(project);
        var page = fixture.Control(project);
        var intro = Find<CheckBox>(page, "Intro.Toggle");
        var credits = Find<CheckBox>(page, "Credits.Toggle");
        Assert.IsTrue(intro.IsChecked == true && credits.IsChecked == true);
        Assert.IsFalse(intro.IsEnabled || credits.IsEnabled);
        Find<ListBox>(page, "Results").SelectedIndex = 0;
        Assert.IsTrue(intro.IsEnabled && credits.IsEnabled);
        Assert.IsFalse(intro.IsChecked == true || credits.IsChecked == true);
        Assert.IsFalse(fixture.Store.Load(project.Id).HasArtwork);
    });
}
