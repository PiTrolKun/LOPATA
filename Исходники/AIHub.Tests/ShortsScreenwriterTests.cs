using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.Shorts;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class ShortsScreenwriterTests
{
    private static ShortsScriptText Text(string text) => ShortsScriptText.Parse(new(text, [], ShortsTiming.Automatic, false));

    private static ShortsBeat Line(string key, string actor = "S1", double rate = 1) =>
        new("The speaker turns.", "", key, actor, rate, "", "", 0);

    private static ShortsScript Parse(ShortsScriptText src, params ShortsBeat[] beats) =>
        ShortsScript.Read(src, JsonSerializer.Serialize(new { intervals = beats }));

    private static ShortsPassPlan Plan(ShortsScriptText src, ShortsScript script, bool large = false, int? seconds = null) =>
        ShortsPassPlan.Build(src, script, new("one", "scene", "", 15, 123456, [], [], [], "extend"), seconds, large, 39);

    [TestMethod]
    public void LiteralChannelsPreservePunctuationAndIndependentOccurrences()
    {
        var src = Text("""Он показывает (Кафе «Весна»). "Утро?" (S2) <d>[Russian] Уже утро!</d> „Утро?“""");
        CollectionAssert.AreEqual(new[] { "T1", "Q2", "L3", "Q4" }, src.Fragments.Keys.ToArray());
        var first = Line("Q2") with { MotionSeconds = 1, Surface = "on the wall", TextId = "T1" };
        var script = Parse(src, first, first with { MotionSeconds = 0 }, Line("L3", "S2"), Line("Q4"));
        var result = Plan(src, script).Items.Single().Prompt;
        Assert.Contains("Visible lettering on the wall: \"Кафе «Весна»\"", result);
        Assert.AreEqual(2, Regex.Matches(result, Regex.Escape("(S1) <d>[Russian] Утро?</d>")).Count);
        Assert.Contains("(S2) <d>[Russian] Уже утро!</d>", result);
        Assert.DoesNotContain("Кафе", string.Join(" ", Regex.Matches(result, "<d>.*?</d>").Select(m => m.Value)));
        Assert.DoesNotContain("T1", result);
    }

    [TestMethod]
    [DataRow("Дверь (Выход")]
    [DataRow("Ещё одна «фраза")]
    [DataRow("Он говорит \"\"")]
    [DataRow("Табличка ( )")]
    [DataRow("Она <d>Здесь")]
    public void RejectBrokenMarkersBeforeLoadingTheModel(string text) =>
        Assert.ThrowsExactly<InvalidDataException>(() => Text(text));

    [TestMethod]
    public void RejectWrongSpeakerMisroutedSignsDuplicatesAndLostLines()
    {
        var text = Text("(S2) <d>[Russian] Дважды</d> (Дважды)");
        var line = Line("L1", "S2") with { TextId = "T2", Surface = "on the sign" };
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(text, line with { Speaker = "S1" }));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(text, line with { TextId = "L1", LineId = "T2" }));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(text, line, line));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(text, line with { TextId = "", Surface = "" }));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(text, line with { Action = "He says <d>extra</d>" }));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(text, line with { Action = "He says Q2" }));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(text, line with { Rate = 0 }));
    }

    [TestMethod]
    public void MovementAndSpeechShareTimeOnlyWhenConcurrent()
    {
        var source = Text("Он идёт. «Уже утро?»");
        var action = new ShortsBeat("A man walks.", "", "", "", 0, "", "", 5);
        var spoken = Line("Q1");
        Assert.AreEqual(5, Plan(source, Parse(source, spoken with { MotionSeconds = 5 })).Seconds);
        Assert.AreEqual(6, Plan(source, Parse(source, action, spoken)).Seconds);
        Assert.AreEqual(15, Plan(source, Parse(source, action, spoken), seconds: 15).Seconds);
        var phrase = Text("«Длинная фраза, для которой одной секунды явно мало.»");
        var slow = Plan(phrase, Parse(phrase, spoken with { Rate = .65 }));
        var fast = Plan(phrase, Parse(phrase, spoken with { Rate = 1.6 }));
        Assert.IsTrue(slow.Seconds > fast.Seconds);
        Assert.ThrowsExactly<InvalidDataException>(() => Plan(phrase, Parse(phrase, spoken), seconds: 1));
        Assert.ThrowsExactly<InvalidDataException>(() => Plan(Text("Кот"), Parse(Text("Кот"), action with { MotionSeconds = 180 })));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LongLineAndFinalActionSurviveEveryPass(bool large)
    {
        var words = string.Join(' ', Enumerable.Range(1, 34).Select(i => "слово" + i));
        var text = Text($"Камера отъезжает. «{words}» Потом падает.");
        var start = new ShortsBeat("Dolly out.", "", "", "", 0, "", "", 2.5);
        var script = Parse(text, start, Line("Q1"), start with { Action = "The camera falls lens up.", Sound = "Thud", MotionSeconds = 7 });
        var plan = Plan(text, script, large);
        Assert.AreEqual(22, plan.Seconds);
        Assert.AreEqual(large ? 2 : 6, plan.Items.Length);
        Assert.AreEqual(plan.Seconds * 24, plan.Items.Sum(x => (int)Math.Round(x.Seconds * 24)));
        var got = plan.Items.SelectMany(i => Regex.Matches(i.Prompt, @"<d>\[Russian\] (.*?)</d>").Select(m => m.Groups[1].Value));
        Assert.AreEqual(words, string.Join(" ", got));
        Assert.AreEqual(1, plan.Items.Count(i => i.Prompt.Contains("Sound: Thud")));
        Assert.Contains("lens up", plan.Items[^1].Prompt);
        Assert.Contains("Sound: Thud", plan.Items[^1].Prompt);
        Assert.AreEqual(plan.Items.Length, plan.Items.Select(i => i.Id).Distinct().Count());
        foreach (var item in plan.Items)
        {
            Assert.AreEqual(123456L, item.Seed);
            Assert.AreEqual("extend", item.Operation);
            Assert.IsTrue(item.Seconds * 24 <= VideoH3WorkspaceState.RawFrames(plan.ClipSeconds) - (item.Id == "one" ? 0 : 39) + .001);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LongFinalActionGetsOnlyAmbientSoundAndKeepsItsOwnEffect(bool large)
    {
        var words = string.Join(' ', Enumerable.Range(1, 35).Select(i => "слово" + i));
        var text = Text($"Поворот. «{words}» Камера падает.");
        var start = new ShortsBeat("Dolly out.", "", "", "", 0, "", "", 2.5);
        var fall = start with { Action = "The camera drops.", MotionSeconds = 6.5, Sound = "Thud" };
        var plan = Plan(text, Parse(text, start, Line("Q1"), fall), large);
        var tail = Array.FindIndex(plan.Items, i => i.Window?.AudioContextFrames == 1);
        Assert.IsTrue(tail > 0);
        Assert.AreEqual(1, plan.Items.Count(i => i.Window?.AudioContextFrames == 1));
        Assert.IsTrue(plan.Items.Take(tail).All(i => !i.Prompt.Contains("camera drops")));
        Assert.Contains("The voice stops here", plan.Items[tail - 1].Prompt);
        Assert.IsTrue(plan.Items.Skip(tail).All(i => !i.Prompt.Contains("<d>") && i.Prompt.Contains("Everyone remains silent")));
        Assert.IsTrue(plan.Items.All(i => !i.Prompt.Contains("continues without restarting")));
        Assert.Contains("Sound: Thud", plan.Items[^1].Prompt);
        Assert.AreEqual(22 * 24, plan.Items.Sum(i => (int)Math.Round(i.Seconds * 24)));
        for (var n = 0; n < plan.Items.Length; n++)
        {
            var item = plan.Items[n];
            var seconds = item.Window?.ClipSeconds ?? plan.ClipSeconds;
            Assert.IsTrue(seconds >= 5 && seconds <= plan.ClipSeconds);
            Assert.IsTrue(item.Seconds * 24 <= VideoH3WorkspaceState.RawFrames(seconds) - (n > 0 ? 39 : 0) + .001);
        }
        var copy = JsonSerializer.Deserialize<VideoH3Item[]>(JsonSerializer.Serialize(plan.Items))!;
        Assert.AreEqual(plan.Items[tail].Window, copy[tail].Window);
        Assert.DoesNotContain("Window", JsonSerializer.Serialize(plan.Items[0] with { Window = null }));
    }

    [TestMethod]
    public void ABriefMemeStaysInOneTakeAndDoesNotLoseTheSecondSpeaker()
    {
        var text = Text("«Привет!» «Привет!» Хлопок.");
        var close = new ShortsBeat("They clap.", "Clap", "", "", 0, "", "", 1);
        var item = Plan(text, Parse(text, Line("Q1"), Line("Q2", "S2"), close)).Items.Single();
        Assert.IsNull(item.Window);
        Assert.IsTrue(item.Prompt.IndexOf("(S2)", StringComparison.Ordinal) < item.Prompt.IndexOf("The voice stops", StringComparison.Ordinal));
        Assert.Contains("Sound: Clap", item.Prompt);
    }

    [TestMethod]
    public void LastWordStaysWithTheLineWhenTheNextPassIsForAction()
    {
        var words = string.Join(' ', Enumerable.Repeat("слово", 35));
        var text = Text($"Камера отъезжает. «{words}» Потом падает.");
        var start = new ShortsBeat("Dolly out.", "", "", "", 0, "", "", 2.5);
        var script = Parse(text, start, Line("Q1"), start with { Action = "The camera drops.", MotionSeconds = 6.5 });
        var plan = Plan(text, script);
        Assert.AreEqual(6, plan.Items.Length);
        Assert.Contains("</d>", plan.Items[3].Prompt);
        Assert.IsTrue(plan.Items.Skip(4).All(item => !item.Prompt.Contains("<d>")));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void IsolateQuietActionBetweenLongRepliesAndKeepSpeakerOrder(bool large)
    {
        var line = string.Join(' ', Enumerable.Repeat("Сегодня мы идём домой. А завтра вернёмся!", 9));
        var text = Text($"«{line}» (Выходной) «{line}»");
        var pause = new ShortsBeat("The man shows a clock.", "Tick", "", "", 0, "T2", "on the clock", 8.5);
        var end = new ShortsBeat("The drawer closes.", "Knock", "", "", 0, "", "", 6);
        var plan = Plan(text, Parse(text, Line("Q1"), pause, Line("Q3", "S2", .85), end), large);
        var stops = plan.Items.Select((item, index) => (item, index))
            .Where(x => x.item.Window?.AudioContextFrames == 1).Select(x => x.index).ToArray();
        Assert.AreEqual(2, stops.Length);
        Assert.IsTrue(stops.All(i => !plan.Items[i].Prompt.Contains("<d>") && plan.Items[i - 1].Prompt.Contains("</d>")));
        var silent = plan.Items.Skip(stops[0]).TakeWhile(i => !i.Prompt.Contains("<d>")).ToArray();
        Assert.IsTrue(silent.All(i => i.Prompt.Contains("Everyone remains silent")));
        Assert.IsTrue(silent.Any(i => i.Prompt.Contains("Выходной")));
        Assert.AreEqual(1, silent.Count(i => i.Prompt.Contains("Sound: Tick")));
        Assert.Contains("Sound: Knock", plan.Items[^1].Prompt);
        var speakers = plan.Items.SelectMany(i => Regex.Matches(i.Prompt, @"\((S\d+)\) <d>\[Russian\] (.*?)</d>")).ToArray();
        foreach (var actor in new[] { "S1", "S2" })
            Assert.AreEqual(line, string.Join(' ', speakers.Where(m => m.Groups[1].Value == actor).Select(m => m.Groups[2].Value)));
        Assert.IsTrue(speakers.SkipWhile(m => m.Groups[1].Value == "S1").All(m => m.Groups[1].Value == "S2"));
        Assert.AreEqual(plan.Seconds * 24, plan.Items.Sum(i => (int)Math.Round(i.Seconds * 24)));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public void OneWordBeforeOrDuringALongMovementIsSpokenOnce(bool large, bool concurrent)
    {
        var text = Text("«Стой!»");
        var motion = new ShortsBeat("She walks.", "Steps", "", "", 0, "", "", 14);
        var spoken = Line("Q1") with { Action = "The woman calls out." };
        var script = concurrent
            ? Parse(text, spoken with { Action = "She walks and calls out.", MotionSeconds = 14, Sound = "Steps" })
            : Parse(text, spoken, motion);
        var plan = Plan(text, script, large);
        Assert.AreEqual(1, plan.Items.Count(i => i.Prompt.Contains("Стой!")));
        Assert.AreEqual(1, plan.Items.Count(i => i.Window?.AudioContextFrames == 1));
        Assert.AreEqual(1, plan.Items.Count(i => i.Prompt.Contains("Sound: Steps")));
        Assert.Contains("The voice stops here", plan.Items[0].Prompt);
        Assert.IsTrue(plan.Items.Skip(1).All(i => !i.Prompt.Contains("calls out") && !i.Prompt.Contains("<d>")));
        Assert.AreEqual(concurrent ? 14 : 15, plan.Seconds);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void LongSlowLineSurvivesVariableSilenceAndRepeatedWords(bool large)
    {
        var phrase = string.Join(' ', Enumerable.Repeat("Я жду. Я жду. Подожди ещё немного, пожалуйста!", 10));
        var text = Text($"«{phrase}» «Да!»");
        foreach (var rate in new[] { .65, 1, 1.6 })
        foreach (var gap in new[] { .2, 1, 3.5, 3.6, 5, 8, 14, 21.5 })
        {
            var pause = new ShortsBeat("She checks the time.", "Tick", "", "", 0, "", "", gap);
            var script = Parse(text, Line("Q1", rate: rate), pause, Line("Q2", "S2"), pause);
            var plan = Plan(text, script, large);
            var spoken = plan.Items.SelectMany(i => Regex.Matches(i.Prompt, @"<d>\[Russian\] (.*?)</d>").Select(m => m.Groups[1].Value));
            Assert.AreEqual(phrase + " Да!", string.Join(' ', spoken));
            Assert.AreEqual(2, plan.Items.Sum(i => Regex.Matches(i.Prompt, "Sound: Tick").Count));
            Assert.AreEqual(plan.Seconds * 24, plan.Items.Sum(i => (int)Math.Round(i.Seconds * 24)));
            for (var n = 0; n < plan.Items.Length; n++)
            {
                var item = plan.Items[n];
                var clip = item.Window?.ClipSeconds ?? plan.ClipSeconds;
                Assert.IsTrue(item.Seconds * 24 >= 2 && item.Seconds * 24 <=
                    VideoH3WorkspaceState.RawFrames(clip) - (n > 0 ? 39 : 0) + .001);
                if (item.Window?.AudioContextFrames == 1) Assert.DoesNotContain("<d>", item.Prompt);
            }
        }
    }

    [TestMethod]
    [DataRow(125)]
    [DataRow(210)]
    [DataRow(295)]
    [DataRow(380)]
    public void OneFrameOverTheGridDoesNotOrphanTheLastWord(int frames)
    {
        var words = string.Join(' ', Enumerable.Repeat("слово", 30));
        var text = Text($"«{words}» Потом стук.");
        var rate = text.Fragments["Q1"].ReadingSeconds(1) * 24 / frames;
        var script = Parse(text, Line("Q1", rate: rate), new ShortsBeat("The door closes.", "Knock", "", "", 0, "", "", 5));
        Assert.AreEqual(frames, (int)Math.Round(script.Beats[0].SpeechSeconds * 24));
        var plan = Plan(text, script);
        var voice = plan.Items.TakeWhile(i => i.Window?.AudioContextFrames != 1).ToArray();
        Assert.IsTrue(voice.All(i => i.Seconds * 24 >= 42 && i.Prompt.Contains("<d>")));
        Assert.AreEqual(words, string.Join(' ', voice.Select(i => Regex.Match(i.Prompt, @"<d>\[Russian\] (.*?)</d>").Groups[1].Value)));
        Assert.Contains("Sound: Knock", plan.Items[^1].Prompt);
    }

    [TestMethod]
    public Task LegacyDraftCanOptInWithoutRetypingItsPrompt() => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var old = JsonSerializer.Deserialize<ShortsDraft>("""{"Seconds":30,"Prompt":"(S1) <d>[Russian] Привет!</d>"}""")!;
        Assert.AreEqual(ShortsTiming.Legacy, old.Timing);
        var page = new ShortsControl(key => key, old, store);
        var duration = ScenarioNavigationTests.LogicalDescendants(page).OfType<ComboBox>()
            .Single(x => AutomationProperties.GetAutomationId(x) == "Shorts.Duration");
        Assert.AreEqual(30, ((ComboBoxItem)duration.SelectedItem).Tag);
        duration.SelectedIndex = 0;
        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.AreEqual(ShortsTiming.Automatic, store.LoadDraft().Timing);
        Assert.AreEqual(old.Prompt, store.LoadDraft().Prompt);
    });

    [TestMethod]
    public void EachDurationFitsTheWorkerGrid()
    {
        var source = Text("A dog runs.");
        foreach (var large in new[] { false, true })
        for (var n = 1; n <= 179; n++)
        {
            var plan = Plan(source, Parse(source, new ShortsBeat("A dog runs.", "", "", "", 0, "", "", n)), large);
            Assert.AreEqual(n * 24, plan.Items.Sum(i => (int)Math.Round(i.Seconds * 24)));
            Assert.IsTrue(plan.Items.All(i => i.Seconds * 24 >= 2 && i.Seconds * 24 <=
                VideoH3WorkspaceState.RawFrames(plan.ClipSeconds) - (i.Id == "one" ? 0 : 39) + .001));
            Assert.IsTrue(plan.Items.All(i => !i.Prompt.Contains("<d>")));
        }
    }

    [TestMethod]
    public void PauseInstructionsApplyOnlyToTwoOrMoreAuthoredLines()
    {
        var single = ShortsScreenwriter.Instructions();
        Assert.DoesNotContain("[[", single);
        Assert.AreEqual(single, ShortsScreenwriter.Instructions(Text("Сменить (А) на (Б).")));
        Assert.AreEqual(single, ShortsScreenwriter.Instructions(Text("«" + new string('я', 220) + "» (Пауза)")));
        var repeated = ShortsScreenwriter.Instructions(Text("«Да». (Тишина) «Да»."));
        Assert.Contains("В ПАУЗЕ", repeated);
        Assert.DoesNotContain("[[", repeated);
        Assert.AreEqual(repeated, ShortsScreenwriter.Instructions(Text("(S2) <d>[Russian] Вот.</d> «И всё?»")));
    }

    [TestMethod]
    public async Task AutomaticEndingKeepsOnlyRenderedFramesOfTheClosingAction()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var words = string.Join(' ', Enumerable.Repeat("слово", 72));
        var draft = new ShortsDraft(Prompt: $"«{words}» Потом хлопок.", OutputPath: files.File("result.mp4"))
            { Timing = ShortsTiming.Automatic };
        var job = await ShortsJob.SpinAsync(draft, files.Root, 2, default, roll: 121661, videoBytes: 24L << 30);
        var src = Text(draft.Prompt);
        var rate = src.Fragments["Q1"].ReadingSeconds(1) * 24 / 685;
        var script = Parse(src, Line("Q1", rate: rate), new ShortsBeat("The book closes.", "Thud", "", "", 0, "", "", 4.45));
        job = job.WithScript(src, script, new("gemma", "Gemma", "test", "shorts screenwriter"));
        var request = job.Description!;
        var last = request.Items[^1];
        Assert.AreEqual(1, last.Window?.AudioContextFrames);
        Assert.AreEqual(792, job.OutputFrames);
        var run = request.Run;
        run.Takes.Add(new("end", last.Id, last.SceneId, "last.mp4", 1, 119d / 24, ""));
        run.Results.Add(new("film", "whole", "film", 33.5, DateTimeOffset.UtcNow, []));
        Assert.IsNull(job.WithActionEnding().AutomaticFrames);
        run.Complete = true;
        var ready = job.WithActionEnding();
        Assert.AreEqual(804, ready.OutputFrames);
        ready.Save();
        Assert.AreEqual(33.5, ShortsJob.Load(job.Id).OutputSeconds);
        Assert.AreEqual(792, (job with { Script = job.Script! with { Timing = ShortsTiming.Fixed } }).WithActionEnding().OutputFrames);
        Assert.AreEqual(792, (job with { Script = null }).WithActionEnding().OutputFrames);
        Assert.AreEqual(511, (ready with { FromSong = true, ExcerptFrames = 511 }).WithActionEnding().OutputFrames);
        Assert.IsNull((job with { SourceSha256 = "saved" }).WithActionEnding().AutomaticFrames);
        Assert.IsTrue(ShortsJob.Load(job.Id).AllowActionTail);
        Assert.IsNull((job with { AllowActionTail = false }).WithActionEnding().AutomaticFrames);
        run.Results[0] = run.Results[0] with { Seconds = 33.25 };
        Assert.IsNull(job.WithActionEnding().AutomaticFrames);
        run.Results[0] = run.Results[0] with { Seconds = 179.5 };
        Assert.IsNull((job with { Seconds = 179 }).WithActionEnding().AutomaticFrames);
        run.Results[0] = run.Results[0] with { Seconds = 34.0 };
        run.Takes[0] = run.Takes[0] with { Seconds = last.Seconds + 1 };
        Assert.IsNull(job.WithActionEnding().AutomaticFrames);
    }

    [TestMethod]
    public void PreserveOnlyTheScoredClosingActionWhenItSharesTheLastPassWithWords()
    {
        var src = Text("«Привет!» Затем она закрывает ящик.");
        var speak = Line("Q1");
        var action = new ShortsBeat("The drawer closes.", "Thud", "", "", 0, "", "", 3);
        var script = Parse(src, speak, action);
        var auto = Plan(src, script, true);
        Assert.Contains("Привет!", auto.Items.Single().Prompt);
        Assert.Contains("Sound: Thud", auto.Items.Single().Prompt);
        Assert.IsTrue(auto.AllowActionTail);
        Assert.IsFalse(Plan(src, script, true, 5).AllowActionTail);
        Assert.IsFalse(Plan(src, Parse(src, speak, action with { Sound = "" }), true).AllowActionTail);
        Assert.IsFalse(Plan(src, Parse(src, action, speak), true).AllowActionTail);
        Assert.IsFalse(Plan(src, Parse(src, speak with { Sound = "Click" }), true).AllowActionTail);
        var quiet = Text("Закрывается ящик.");
        Assert.IsFalse(Plan(quiet, Parse(quiet, action), true).AllowActionTail);
    }

    [TestMethod]
    public async Task ScriptPersistsBeforeSamplingAndIsNotReplannedOnResume()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var draft = new ShortsDraft(Prompt: "«Уже утро?»", OutputPath: files.File("result.mp4")) { Timing = ShortsTiming.Automatic };
        var job = await ShortsJob.SpinAsync(draft, files.Root, 2, default, roll: 121661);
        Assert.IsTrue(job.NeedsScript);
        Assert.IsTrue(ShortsGenerationProfile.FromJob(job).Gemma);
        Assert.IsTrue(ShortsGenerationProfile.FromJob(job).Cards(files.Root).Any(c => c.ModelArtifactId == ManagedModelCatalog.LetItOutArtifactId));
        Assert.IsNull(job.PendingDirections);
        Assert.IsTrue(ShortsScreenwriter.Instructions().Contains("Говор", StringComparison.OrdinalIgnoreCase));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => ShortsScreenwriter.PrepareAsync(job, _ => { }, cancel.Token));
        Assert.IsTrue(ShortsJob.Load(job.Id).NeedsScript);
        var src = Text(draft.Prompt);
        var ready = job.WithScript(src, Parse(src, Line("Q1")), new("gemma", "Gemma", "test", "shorts screenwriter"));
        ready.Save();
        var copy = await ShortsScreenwriter.PrepareAsync(ShortsJob.Load(job.Id), _ => throw new InvalidOperationException("Unexpected restart"), default);
        Assert.AreEqual(1, copy.Seconds);
        Assert.AreEqual(24, copy.OutputFrames);
        Assert.AreEqual(121661, copy.Roll);
        Assert.AreEqual(draft.Prompt, copy.Script!.Prompt);
        Assert.AreNotEqual(job.Description!.Run.InputHash, copy.Description!.Run.InputHash);
        Assert.AreEqual(ready.Description!.Run.InputHash, copy.Description.Run.InputHash);
        Assert.IsFalse(ShortsGenerationProfile.FromJob(copy).Gemma);
        Assert.IsFalse(ShortsGenerationProfile.FromDraft(draft with { FromSong = true }).Gemma);
        Assert.IsFalse(File.Exists(copy.Output));
    }

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task TimingAndHelperStayInDescriptionMode(string language) => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var localization = new LocalizationService();
        localization.Load(language);
        var page = new ShortsControl(localization.T, projects: store);
        T Find<T>(string id) where T : FrameworkElement => ScenarioNavigationTests.LogicalDescendants(page)
            .OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == "Shorts." + id);
        var duration = Find<ComboBox>("Duration");
        var mode = Find<ComboBox>("Mode");
        int Selected() => (int)((ComboBoxItem)duration.SelectedItem).Tag;
        Assert.AreEqual(0, Selected());
        mode.SelectedIndex = 1;
        Assert.AreEqual(15, Selected());
        Assert.IsFalse(duration.Items.OfType<ComboBoxItem>().Any(item => (int)item.Tag == 0));
        mode.SelectedIndex = 0;
        Assert.AreEqual(0, Selected());
        duration.SelectedIndex = 1;
        Assert.AreEqual(5, Selected());
        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.AreEqual(ShortsTiming.Fixed, store.LoadDraft().Timing);
        duration.SelectedIndex = 0;
        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.AreEqual(ShortsTiming.Automatic, store.LoadDraft().Timing);
    });
}
