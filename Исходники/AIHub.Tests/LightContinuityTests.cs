using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Tests;

[TestClass]
public sealed partial class LightContinuityTests
{
    [TestMethod]
    public async Task ATranslatedActionReceivesTheSpellingFromTheOriginalPerformerCard()
    {
        var draft = new LightProDraft();
        draft.Materials.Cards.Add(new() { Category = "performer", Name = "Эйна." });
        draft.Materials.Cards.Add(new() { Category = "location", Name = "Перрон" });
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (system, input, _, _, _, _) =>
        {
            using var json = JsonDocument.Parse(input);
            var names = json.RootElement.GetProperty("characterNames");
            Assert.AreEqual(1, names.GetArrayLength());
            Assert.AreEqual("Эйна", names[0].GetString());
            Assert.IsFalse(system.Contains("Эйна"));
            Assert.AreEqual("Aina waves.", json.RootElement.GetProperty("lines").GetProperty("line0").GetString());
            return Reply(new { line0 = "Эйна машет рукой." });
        }, () => { }, (_,_) => { }, _ => "Russian");
        var translated = await director.ExplainAsync(["Aina waves."], default);
        Assert.AreEqual("Эйна машет рукой.", translated.Single());
    }

    [TestMethod]
    public async Task OnlyAnExplicitUnfinishedGestureCanBeCompletedInTheSameBeat()
    {
        const string line = "У двери Анна останавливается и чуть не роняет чашку.";
        var draft = new LightProDraft();
        var state = draft.Production;
        state.Cues = [new(5, 6, "At the door", line)];
        var beat = new LightBeat("b2", new Board.Note("turn", "present", "live", 4, "Anna stops at the door.")
            { Result = "The cup is still in her hand.", Changes = [], Then = [] }, [], "Anna stops.", "She holds it.", []);
        int count = 0;
        var evidence = "чуть не роняет чашку";
        var action = "She almost drops the cup.";
        string observed = "";
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, input, _, _, _, _) =>
        {
            count++;
            return Reply(new { verdict = "missing", evidence, observed, action });
        }, () => { }, (_,_) => { }, x => x);

        async Task<LightBeat> Check(LightBeat source, double from = 4) =>
            await director.CompleteNearMissAsync(state, source, from, from + 4, default);
        Assert.AreEqual(beat, await Check(beat, 0));
        Assert.AreEqual(beat, await Check(beat, 5.5));
        Assert.AreEqual(0, count);
        var revised = await Check(beat);
        Assert.AreEqual("Anna stops at the door. She almost drops the cup.", revised.Note.Moment);
        Assert.AreEqual(revised.Note.Moment, revised.Action);
        Assert.AreEqual(beat.Note.Result, revised.Note.Result);
        Assert.AreEqual(revised, await Check(revised));
        Assert.AreEqual(1, count);
        observed = "Anna stops at the door.";
        Assert.AreEqual(beat, await Check(beat));
        observed = "";
        action = "She drops the cup.";
        Assert.AreEqual(beat, await Check(beat));
        action = "She almost drops the cup. She drops it.";
        Assert.AreEqual(beat, await Check(beat));
        action = "She nearly drops a plate.";
        evidence = "чуть не роняет тарелку";
        Assert.AreEqual(beat, await Check(beat));
        state.Cues = [new(5, 6, "At the door", "She reaches out and nearly drops the cup.")];
        evidence = "nearly drops the cup";
        action = "She nearly drops the cup.";
        Assert.AreEqual(beat.Note.Moment + " " + action, (await Check(beat)).Action);
        state.Cues = [new(5, 6, "At the door", "She almost falls on the doorstep.")];
        evidence = "almost falls on the doorstep";
        action = "She almost falls on the doorstep.";
        Assert.AreEqual(beat.Note.Moment + " " + action, (await Check(beat)).Action);
        action = "She almost tears her coat.";
        Assert.AreEqual(beat, await Check(beat));
    }

    [TestMethod]
    public async Task OnlyAnUnambiguousTargetCanGainTheFeatureQuotedByTheAuthor()
    {
        const string answer = "Use the second case without a lock, by the door.";
        var note = new Board.Note("turn", "present", "live", 4, "Alex points at the dark case.")
            { Result = "The key stays on the table.", Changes = [], Then = [] };
        var beat = new LightBeat("b2", note, [], "Alex points.", note.Result!, []);
        var draft = new LightProDraft();
        var state = draft.Production;
        state.Cues = [new(5, 6, "A moment passes", answer)];
        int calls = 0;
        var evidence = "without a lock";
        var original = "the dark case";
        var specific = "the dark case without a lock";
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, input, _, _, _, _) =>
        {
            calls++;
            StringAssert.Contains(input, answer);
            return Reply(new { verdict = "specify", evidence, original, specific });
        }, () => { }, (_,_) => { }, x => x);

        async Task<LightBeat> Check(LightBeat source, double from = 4) =>
            await director.ClarifyTargetAsync(state, source, from, from + 4, default);
        Assert.AreEqual(beat, await Check(beat, 0));
        Assert.AreEqual(beat, await Check(beat, 8));
        Assert.AreEqual(0, calls);
        var revised = await Check(beat);
        Assert.AreEqual("Alex points at the dark case without a lock.", revised.Note.Moment);
        Assert.AreEqual(note.Result, revised.Note.Result);
        Assert.AreEqual(revised.Note.Moment, revised.Action);
        Assert.AreEqual(revised.Note.Result, revised.Result);
        original = "case";
        specific = "dark case without a lock";
        var partial = await Check(beat);
        Assert.AreEqual(revised.Note.Moment, partial.Note.Moment);
        Assert.AreEqual(partial, await Check(partial));
        var existingSuffix = beat with { Note = note with { Moment = "Alex points at the case without a lock." } };
        Assert.AreEqual(revised.Note.Moment, (await Check(existingSuffix)).Note.Moment);
        var both = beat with { Note = note with { Moment = "Alex points at the dark case without a lock cover." } };
        Assert.AreEqual(both, await Check(both));
        original = "the dark case";
        specific = "the dark case without a lock";
        var ambiguous = beat with { Note = note with { Result = "Someone opens the dark case." } };
        Assert.AreEqual(ambiguous, await Check(ambiguous));
        evidence = "without straps";
        Assert.AreEqual(beat, await Check(beat));
        evidence = "without a lock";
        specific = "the open umbrella";
        Assert.AreEqual(beat, await Check(beat));
        specific = "the dark case with slipping straps";
        Assert.AreEqual(beat, await Check(beat));
        state.Wardrobe = [new(1, "winter coat", "winter coat", "closed", true, 0, [])];
        specific = "the dark case with a white dress";
        Assert.AreEqual(beat, await Check(beat));
        specific = "the dark case without a lock. Alex leaves.";
        Assert.AreEqual(beat, await Check(beat));
    }

    [TestMethod]
    public void TheResultOfAnEarlierGestureNeverLooksLikeTheEndOfAnUnfinishedOne()
    {
        var note = new Board.Note("turn", "present", "live", 3, "A person walks.");
        LightBeat[] beats = [new("b1", note, [], "Sam stands up.", "He stands.", []),
            new("b2", note, [], "Sam sits down.", "He sits.", [])];
        SongClipScorePhase[] phases = [new(0, "", "", 1, true, true), new(48, "", "", 2, false, false)];
        var legacy = LightDirector.DescribeActions(beats, phases, "Continues.", true);
        Assert.AreEqual("… Sam stands up. Sam sits down.", legacy.Action);
        Assert.AreEqual("He stands.", legacy.Result);
        var updated = LightDirector.DescribeActions(beats, phases, "Continues.", false);
        Assert.AreEqual("… Sam stands up. → He stands.\nSam sits down.", updated.Action);
        Assert.AreEqual("Continues.", updated.Result);
        phases[1] = phases[1] with { Completes = true };
        Assert.AreEqual("He sits.", LightDirector.DescribeActions(beats, phases, "Continues.", false).Result);
    }

    [TestMethod]
    public void OnlyTheCellWithAnExplicitActionIsProtectedFromInternalCuts()
    {
        var grid = Grid();
        Board.Cell[] cells = [new("b1", 0, 2, [], "instrumental"), new("b2", 2, 10, [], "cue"),
            new("b3", 10, 12, [], "cue")];
        var state = new LightProduction();
        Assert.IsEmpty(LightDirector.WholeCells(state, cells));
        state.Wardrobe = [new(1, "coat", "winter coat", "closed", true, 0,
            [new(65, "clasp opens", "open", true, "", "At the bridge")])];
        var starts = LightDirector.WholeCells(state, cells);
        CollectionAssert.AreEqual(new[] { 48 }, starts.ToArray());
        var notes = cells.Select(_ => new Board.Note("turn", "present", "live", 2, "The camera tracks Sam.")
            { Result = "Sam stands by the tree.", Changes = [], Then = [] }).ToArray();
        var board = Board.ScheduleClock(Attempt(), grid, new("", [], [], []), cells, notes,
            new("test", "Gemma", "1", "director"), default, null, starts);
        CollectionAssert.AreEqual(new[] { 0d, 2d, 10d }, board.Analysis.Slots.Select(s => s.StartSeconds).ToArray());
        Assert.AreEqual(12d, board.Analysis.Slots[^1].EndSeconds);
        Assert.AreEqual(1, board.Analysis.Slots.Count(s => s.StartSeconds < 10 && s.EndSeconds > 2));
        state.Cues = [new(11, 12, "Home", "Find the brass key.")];
        CollectionAssert.AreEqual(new[] { 48, 240 }, LightDirector.WholeCells(state, cells).Order().ToArray());
    }

    [TestMethod]
    public void TheFirstAvailableFrameMustRespectAnExplicitFinalWindowWithoutMovingTheMusicCut()
    {
        var e = new LightEvent { Action = "На последних 10 секундах клипа ремешок рвётся." };
        var cue = LightTimeWindow.From(e, 369.96);
        Assert.IsNotNull(cue);
        Assert.AreEqual(359.96, cue.Start, 1e-6);
        Assert.AreEqual(369.96, cue.End, 1e-6);
        Board.Cell[] cells = [new("a", 0, 8627d/24, [], ""), new("b", 8627d/24, 369.96, [], "")];
        var material = new LightProMaterials();
        material.Cards.Add(new() { Name = "Alex", Events = [e] });
        CollectionAssert.AreEqual(new[] { 2 }, LightDirector.Windows(material, cells).Single());
        Assert.AreEqual(8640, LightDirector.FirstChangeFrame(cells[1], cue.Start));
        Assert.AreEqual(8627, LightDirector.FirstChangeFrame(cells[1], null));
        e.Start = 240;
        e.End = 245;
        Assert.IsNull(LightTimeWindow.From(e, 369.96));
        CollectionAssert.AreEqual(new[] { 1 }, LightDirector.Windows(material, cells).Single());
        Assert.AreEqual(new LightTimeWindow(0, 2.5), LightTimeWindow.From(new() { Action =
            "During the first 2.5 seconds of the song, she waves." }, 150));
        Assert.IsNull(LightTimeWindow.From(new() { Action = "Не в последние 10 секунд песни." }, 150));
        Assert.IsNull(LightTimeWindow.From(new() { Action = "В первые 20 секунд разговора он сидит." }, 150));
        Assert.IsNull(LightTimeWindow.From(new() { Action = "In the last 5 seconds of the rehearsal, stop." }, 150));
    }

    [TestMethod]
    public void ACarryAcrossTheCutDoesNotChangeTheOutcomeOfTheNextLyric()
    {
        var note = new Board.Note("turn", "present", "live", 4, "An actor turns.");
        var state = new LightProduction
        {
            Board = new(Grid(), new("test", "Gemma", "1", "director"), [
                new(0, 1, note), new(108, 2, note), new(192, 3, note)]),
            Beats = [new("a", note, [], "Falls", "Misses", []), new("b", note, [], "Stands", "Smiles", []),
                     new("c", note, [], "Leaves", "Away", [])]
        };
        var scene = new LightScene(2, 4, 8, "answer", "", "", "… Falls. Stands.", "Misses.", "low", "", []);
        var cue = new LightCue(4.49, 6, "answer", "Show her smile.");
        var current = LightCue.ForPhrase(state, scene, [cue]);
        Assert.AreEqual("Smiles", current.Single().Result);
        Assert.AreEqual("Misses", LightCue.ForPhrase(state, scene, [cue with { Start = 4, End = 4.5 }]).Single().Result);
        Assert.HasCount(2, LightCue.ForPhrase(state, scene, [cue with { Start = 4.1 }]));
    }

    [TestMethod]
    public void StoryClockUsesOnlyTheAssignedMomentAndKeepsTheOriginalSongOrder()
    {
        CollectionAssert.AreEqual(new[] { 1, 4, 7, 8, 10, 12, 12 },
            LightStoryClock.Distribute(12, [0, 0, 7, 0, 0, 12, 0]));
        var clock = new LightStoryClock("winter", [new(1, 1, 0, "bench"), new(2, 2, 96, "wave"),
            new(3, 3, 192, "torn clasp")]);
        var atStart = JsonSerializer.Serialize(clock.ForCell(0, 4));
        StringAssert.Contains(atStart, "bench");
        Assert.IsFalse(atStart.Contains("wave") || atStart.Contains("torn"));
        var next = JsonSerializer.Serialize(clock.ForCell(4, 8));
        StringAssert.Contains(next, "wave");
        Assert.IsFalse(next.Contains("bench") || next.Contains("torn"));
        var end = JsonSerializer.Serialize(clock.ForCell(8, 10));
        Assert.IsFalse(end.Contains("bench") || end.Contains("wave"));
        StringAssert.Contains(end, "torn");
        CollectionAssert.AreEqual(new[] { 2, 3, 5, 6, 6 }, LightStoryClock.Distribute(6, [2,0,5,0,0]));
        Assert.ThrowsExactly<InvalidDataException>(() => LightStoryClock.Distribute(6, [2,8]));
    }

    [TestMethod]
    public void EditingASecondOccurrencePreservesTheFirstAndAllUnrelatedParagraphs()
    {
        const string story = "Письмо лежит в сумке. Начинается дождь.\n\nПисьмо лежит в сумке. Она открывает зонт.";
        var edits = JsonSerializer.SerializeToElement(new { edits = new[]
        {
            new { number = 3, sentence = "Письмо видно через окошко сумки." },
            new { number = 4, sentence = "Оборванная фраза" }
        }});
        Assert.AreEqual("Письмо лежит в сумке. Начинается дождь.\n\nПисьмо видно через окошко сумки. Она открывает зонт.",
            LightRoom.ApplyEditorialChanges(story, edits));
    }

    [TestMethod]
    public void LiteralSpeechIsAlreadyTimedAndDoesNotBelongInThePhysicalAction()
    {
        string[] words = ["Погоди, пожалуйста!"];
        Assert.AreEqual("Alex performs and turns around.",
            LightDirector.StageAction("Alex says \"Погоди пожалуйста!\" and turns around.", words));
        Assert.AreEqual("Alex touches the sign «Погоди».", LightDirector.StageAction("Alex touches the sign «Погоди».", words));
        Assert.AreEqual("Alex says «Goodbye».", LightDirector.StageAction("Alex says «Goodbye».", words));
    }

    [TestMethod]
    public void InterruptedStyleKeepsOnlyFinishedEnglishSentences()
    {
        const string style = "Cinematic neon-noir with a dreamlike, hazy quality.";
        const string palette = " The palette features deep midnight blues and vibrant electric cyan, contrasted by warm amber highlights.";
        Assert.AreEqual("Use the following visual style. " + style + palette,
            LightDirector.VisualTreatment(style + palette + " The"));
        Assert.AreEqual("Use the following visual style. " + style,
            LightDirector.VisualTreatment(style + " " + new string('x', 126)));
        Assert.ThrowsExactly<InvalidDataException>(() => LightDirector.VisualTreatment("The scene with"));
        Assert.ThrowsExactly<InvalidDataException>(() => LightDirector.VisualTreatment(new string('f', 160)));
        Assert.ThrowsExactly<InvalidDataException>(() => LightDirector.VisualTreatment("Слабый рассеянный свет в тумане."));
    }

    [TestMethod]
    public void ExplanationsDoNotMixCameraJargonWithInterfaceLanguage()
    {
        Assert.IsFalse(LightRules.InterfaceNote("Камера поднимается выше (low angle shot/POV ветки).", true));
        Assert.IsFalse(LightRules.InterfaceNote(new string('б', 280) + " во время встречи с ", true));
        Assert.IsFalse(LightRules.InterfaceNote("Use a lower angle (вид снизу).", false));
        Assert.IsFalse(LightRules.InterfaceNote("В поле result указано, что она стоит.", true));
        Assert.IsFalse(LightRules.InterfaceNote("Изменить Opening state на «looking down».", true));
        Assert.IsTrue(LightRules.InterfaceNote("В начале кадра героиня смотрит вниз.", true));
        Assert.IsFalse(LightRules.InterfaceNote("Показать сползающие бре텔", true));
        Assert.IsTrue(LightRules.InterfaceNote("В строке «Where are you now?» камера поднимается к лицу.", true));
        Assert.IsTrue(LightRules.InterfaceNote("During “Я здесь” the camera moves closer to Иван.", false));
    }

    [TestMethod]
    public void ARepeatedActionCanBeComparedWithoutMatchingTheCameraOrClothing()
    {
        Assert.IsTrue(LightDirector.SharedMotion(["Sam opens a heavy red chest and lifts the bag."],
            ["Closer now. Sam opens the heavy red chest and lifts a bag."]));
        Assert.IsFalse(LightDirector.SharedMotion(["Sam unlocks the heavy chest."], ["Sam closes it."]));
    }

    [TestMethod]
    public void TheMusicClockRejectsMovingABoundInteractionButAllowsIndependentFixes()
    {
        Assert.IsTrue(LightRevisionPolicy.MovesTimedShot(9, 0, "Переставить кадры 9 и 10 местами.", [10]));
        Assert.IsTrue(LightRevisionPolicy.MovesTimedShot(9, 8, "Swap shots 8 and 9.", [9]));
        Assert.IsTrue(LightRevisionPolicy.MovesTimedShot(9, 7, "Переместить кадр 8 перед кадрами 4 и 7.", [8]));
        Assert.IsTrue(LightRevisionPolicy.MovesTimedShot(10, 7, "Перенесите взаимодействие с героем в кадр перед встречей.", [7]));
        Assert.IsTrue(LightRevisionPolicy.MovesTimedShot(7, 0, "Move the gesture into the previous shot.", [7]));
        Assert.IsTrue(LightRevisionPolicy.MovesTimedShot(9, 8, "Move the interaction with the blue door to an earlier shot before the red door.", [8]));
        Assert.IsFalse(LightRevisionPolicy.MovesTimedShot(7, 2, "Сместите действие в кадре ближе к левому краю.", [7]));
        Assert.IsFalse(LightRevisionPolicy.MovesTimedShot(3, 1, "Move the camera to reveal the previous shot on her phone.", [3]));
        Assert.IsFalse(LightRevisionPolicy.MovesTimedShot(3, 2, "Не переносить кадр 2, только показать ключ крупнее.", [2]));
        Assert.IsFalse(LightRevisionPolicy.MovesTimedShot(9, 8, "Переставить в кадре 9 две чашки.", [9]));
        Assert.IsFalse(LightRevisionPolicy.MovesTimedShot(9, 8, "Поменять местами сцены 8 и 9.", [19]));
        Assert.IsFalse(LightRevisionPolicy.MovesTimedShot(9, 8, "Do not swap shots 8 and 9. Tilt up.", [9]));
        Assert.AreEqual("structure", LightRevisionPolicy.Scope("Поменять местами сцены 8 и 9.", "shot"));
        Assert.AreEqual("structure", LightRevisionPolicy.Scope("Swap shots 8 and 9.", "camera"));
        Assert.AreEqual("structure", LightRevisionPolicy.Scope("Сместить текущие кадры 4–5 дальше, добавив пропущенную сцену.", "shot"));
    }

    [TestMethod]
    public async Task OnlyContradictorySentencesAreRewrittenBeforeTheAuthorReadsTheStory()
    {
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new LightProDraft();
        const string prose = "Elle opens a door. The scarf falls.\n\nElle catches the train.";
        draft.Materials.Cards.Add(new LightCard { Name = "Elle",
            Layers = [new() { Name = "scarf", Allowed = "The scarf stays tied." }] });
        var room = new LightRoom(project, Grid(), (system, _, _, _, _, _) =>
            system.Contains("Locate each specific action") ? Reply(new { actions = Array.Empty<object>() }) : Reply(new
        {
            p1 = new { verdict = "keep", sentence = "An unrelated rewrite." },
            p2 = new { verdict = "repair", sentence = "The scarf stays tied." },
            p3 = new { verdict = "other", sentence = "" }
        }), false);
        var (value, _) = await room.AlignProseAsync(prose, "", default);
        Assert.AreEqual("Elle opens a door. The scarf stays tied.\n\nElle catches the train.", value);
        Assert.AreEqual("", draft.Story);
    }

    [TestMethod]
    public async Task CameraExplanationsAndChangedClothesAreCheckedWithoutLosingAProperName()
    {
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new LightProDraft();
        const string prose = "Перрон South Square пуст. Камера ждёт у двери (low angle shot). Шарф сползает.";
        draft.Materials.Cards.Add(new LightCard { Name = "Элла", Layers = [
            new() { Name = "шарф", Allowed = "Шарф завязан, не сдвигается." }] });
        var room = new LightRoom(project, Grid(), (system, input, _, _, _, _) =>
        {
            if (system.Contains("Locate each specific action")) return Reply(new { actions = Array.Empty<object>() });
            using var body = JsonDocument.Parse(input);
            var original = body.RootElement.GetProperty("story");
            Assert.IsFalse(original[0].GetProperty("needsTranslation").GetBoolean());
            Assert.IsTrue(original[1].GetProperty("needsTranslation").GetBoolean());
            return Reply(new
            {
                p1 = new { verdict = "other", sentence = "" },
                p2 = new { verdict = "repair", sentence = "Камера смотрит на дверь снизу." },
                p3 = new { verdict = "repair", sentence = "Шарф остаётся завязанным." }
            });
        }, true);
        var (value, _) = await room.AlignProseAsync(prose, "", default);
        Assert.AreEqual("Перрон South Square пуст. Камера смотрит на дверь снизу. Шарф остаётся завязанным.", value);
    }

    [TestMethod]
    public async Task TheQuestionAndAnswersCannotBecomeAConfirmedMidWordFragment()
    {
        Assert.IsFalse(LightRoom.CompleteOption(new string('а', 155), 155));
        Assert.IsFalse(LightRoom.CompleteOption("Выберем между,", 250));
        Assert.IsTrue(LightRoom.CompleteOption("Rain", 155));
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new LightProDraft { Topics = ["development"] };
        int calls = 0;
        var room = new LightRoom(project, Grid(), (_, _, _, _, _, _) => Reply(new
        {
            question = ++calls == 1 ? new string('а', 299) + "," : "Что происходит у окна?",
            advice = "",
            choices = new[]
            {
                new { answer = new string('б', 220), effect = "Листва качается." },
                new { answer = "Гаснет свет", effect = "Видно ночное небо." },
                new { answer = "Окно открывается", effect = "В комнату летят листья." }
            }
        }), true);
        await room.QuestionAsync("Что происходит у окна?", false, default);
        Assert.AreEqual(2, calls);
        Assert.AreEqual("Что происходит у окна?", draft.Current!.Question);
        Assert.HasCount(2, draft.Current.Options);
        Assert.HasCount(1, draft.Asked);
        draft.Decide(draft.Current.Options[0].Answer, false);
        Assert.AreEqual("Гаснет свет", draft.Decisions.Single().Answer);
    }

    private static Task<VideoStructuredAnswer> Reply(object value) =>
        Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(value), new("test", "Gemma", "1", "director")));

    private static SongClipReference Picture(int i) => SongClipDirectionReference.Create($"attachments/p{i}.png",
        $"The performer in picture number {i}.", new() { Role = "leadVocal" });

    private static SongClipAttempt Attempt(params SongClipReference[] refs) =>
        new("a", "p", "song.wav", refs.FirstOrDefault()?.File ?? "", "Song", "", "",
            SongClipProject.DefaultDenoSettings(), "", 1)
        {
            Model = "h3_music_context", NewDirection = true, References = refs, LightPro = true, PlanningVersion = 1
        };
    private static SongClipMontageAnalysis Grid() => new()
    {
        DurationSeconds = 12, AnalyzerRevision = Protocol.UpstreamRevision,
        Slots = [new(1, 0, 4), new(2, 4, 8), new(3, 8, 12)]
    };

    [TestMethod]
    [DataRow(true, "camera")]
    [DataRow(false, "structure")]
    public async Task MistimedClaimDoesNotHideAnUnrelatedIssueAndOnlyAPossibleLocalRepairIsOffered(bool local, string finalScope)
    {
        var grid = Grid();
        var draft = new LightProDraft { Story = "She pulls the blue lever before the alarm. The clock stops." };
        var state = draft.Production;
        state.Cues = [new(4.5, 6, "exit", "She pulls the blue lever.")];
        var note = new Board.Note("turn", "present", "live", 4, "A machine turns.")
            { Result = "A lever moves.", Changes = [], Then = [] };
        state.Board = new(grid, new("test", "Gemma", "1", "director"), grid.Slots.Select(s =>
            new Board.Entry(Board.Snap(s.StartSeconds), s.Index, note)).ToArray());
        state.Beats = grid.Slots.Select(s => new LightBeat($"b{s.Index}", note, [], "Move", "Stop", [])).ToArray();
        state.Scenes = grid.Slots.Select(s => new LightScene(s.Index, s.StartSeconds, s.EndSeconds,
            s.Index == 2 ? "exit" : "", "", "clock", "move", "stop", "wide",
            s.Index == 2 ? "She pulls the blue lever." : "She stands by a clock.", [])).ToArray();
        const string impossible = "Insert an intermediate shot of the clock.";
        const string possible = "Tilt up to the clock at the end of this shot.";
        int audits = 0, fixes = 0;
        var director = new LightDirector(Attempt(), null!, grid, draft, (system, input, _, _, _, _) =>
        {
            if (system.Contains("Independently reread"))
                return Reply(new { summary = "An object is missing.", issues = new[]
                {
                    new { index = 3, earlier = 0, problem = "The blue lever was missed.", proposal = "Add another shot of the blue lever.", scope = "shot" },
                    new { index = 3, earlier = 1, problem = "The clock is out of frame.", proposal = impossible, scope = "shot" }
                } });
            if (system.Contains("Verify ONE explicit instruction"))
            {
                audits++;
                StringAssert.Contains(input, "She pulls the blue lever.");
                return Reply(new { aspect = "action", required = "blue lever", observed = "blue lever",
                    staging = "fulfilled", render = "fulfilled", explanation = "" });
            }
            if (system.Contains("Match each claim")) return Reply(new { claim1 = 1, claim2 = 0 });
            if (system.Contains("Audit the supplied targets"))
            {
                Assert.IsFalse(input.Contains("The blue lever was missed."));
                StringAssert.Contains(input, "The clock is out of frame.");
                return Reply(new { s0003 = new { verdict = "conflict", issues = new[]
                {
                    new { earlier = 1, scope = "shot", problem = "The clock is out of frame.", proposal = impossible }
                } } });
            }
            if (system.Contains("Can you fix the specific conflict"))
            {
                fixes++;
                return Reply(new { possible = local, proposal = local ? possible : "No local fix.", scope = "camera" });
            }
            if (system.Contains("Identify the target"))
            {
                StringAssert.Contains(input, possible);
                return Reply(new { scope = "camera", fact = 0, value = "" });
            }
            throw new InvalidDataException(system);
        }, () => { }, (_, _) => { }, x => x);
        await director.ReviewAsync(state, state.Scenes, default);
        var found = state.Issues.Single();
        Assert.AreEqual(1, audits);
        Assert.AreEqual(1, fixes);
        Assert.AreEqual(3, found.Index);
        Assert.AreEqual(local ? possible : impossible, found.Proposal);
        Assert.AreEqual(finalScope, found.Scope);
        Assert.AreEqual(local, LightRevisionPolicy.Ready(state.Scenes[2], found));
    }

    [TestMethod]
    public async Task EarlierMatchingObjectDoesNotHideTheWrongOneAtTheLineOrForceARepeatLater()
    {
        var grid = Grid();
        const string lyric = "blue lever";
        var draft = new LightProDraft { Story = "She pulls the blue lever before the alarm.",
            Decisions = [new("development", "Which?", "blue lever under the clock", false)] };
        SongClipLyricSource song = new("", [lyric], [new(4.5, lyric) { EndSeconds = 6 }], []);
        var state = draft.Production;
        var note = new Board.Note("turn", "present", "live", 4, "A machine turns.")
            { Result = "A lever moves.", Changes = [], Then = [] };
        state.Board = new(grid, new("test", "Gemma", "1", "director"), grid.Slots.Select(s =>
            new Board.Entry(Board.Snap(s.StartSeconds), s.Index, note)).ToArray());
        state.Beats = grid.Slots.Select(s => new LightBeat($"b{s.Index}", note, [], "Move", "Stop", [])).ToArray();
        state.Scenes = grid.Slots.Select(s => new LightScene(s.Index, s.StartSeconds, s.EndSeconds,
            s.Index == 2 ? lyric : "", "", "clock", "move", "stop", "wide",
            s.Index == 2 ? "She reaches for the red lever." : "She stands by a clock.", [])).ToArray();
        int classifications = 0;
        var director = new LightDirector(Attempt(), null!, grid, draft, (system, input, _, _, _, _) =>
        {
            if (system.Contains("Locate explicit decisions"))
                return Reply(new { bindings = new[] { new { line = 1, source = 1, each = false } } });
            if (system.Contains("Verify ONE explicit instruction"))
            {
                StringAssert.Contains(input, "She reaches for the red lever.");
                StringAssert.Contains(input, "blue lever under the clock");
                return Reply(new { aspect = "action", required = "blue lever", observed = "red lever",
                    staging = "missing", render = "wrong", explanation = "Wrong lever." });
            }
            if (system.Contains("Identify the target"))
            {
                classifications++;
                return Reply(new { scope = "shot", fact = 0, value = "" });
            }
            return Reply(new { summary = "The sequence appears complete.", issues = Array.Empty<int>() });
        }, () => { }, (_, _) => { }, x => x);
        await director.BindCuesAsync(state, song, default);
        Assert.IsEmpty(LightCue.During(state, 0, 4.5));
        Assert.HasCount(1, LightCue.During(state, 4, 8));
        Assert.IsEmpty(LightCue.During(state, 6, 8));
        await director.ReviewAsync(state, state.Scenes, default);
        var issue = state.Issues.Single();
        Assert.AreEqual(2, issue.Index);
        Assert.IsTrue(LightRevisionPolicy.Ready(state.Scenes[1], issue));
        Assert.IsFalse(LightRevisionPolicy.Ready(state.Scenes[1] with { Prompt = "Now fixed." }, issue));
        Assert.IsFalse(LightRevisionPolicy.Ready(state.Scenes[1], issue with { Proposal = "Split the scene in two." }));
        Assert.IsFalse(LightRevisionPolicy.Ready(state.Scenes[1], issue with { Repair = null }));
        Assert.AreEqual(1, classifications);
        StringAssert.Contains(issue.Proposal, "blue lever under the clock");
        Assert.IsNotNull(issue.Decision);
        var saved = JsonSerializer.Deserialize<LightProduction>(JsonSerializer.Serialize(state))!;
        Assert.IsTrue(LightRevisionPolicy.Ready(saved.Scenes[1], saved.Issues.Single()));
        var current = saved.Scenes[1];
        Assert.IsTrue(LightRevisionPolicy.RestoresDecision(saved, current, issue.Proposal));
        Assert.IsFalse(LightRevisionPolicy.RestoresDecision(saved, current, ""));
        Assert.IsFalse(LightRevisionPolicy.RestoresDecision(saved, current, issue.Proposal + " Use the left lever."));
        Assert.IsFalse(LightRevisionPolicy.RestoresDecision(saved, current with { Prompt = "Now fixed." }, issue.Proposal));
        Assert.IsFalse(LightRevisionPolicy.RestoresDecision(saved, saved.Scenes[2], issue.Proposal));
        Assert.IsFalse(LightRevisionPolicy.RestoresDecision(saved with { Issues = [issue with { Accepted = true }] },
            current, issue.Proposal));
        Assert.IsFalse(LightRevisionPolicy.RestoresDecision(saved with { Cues = [] }, current, issue.Proposal));
        Assert.IsFalse(LightRevisionPolicy.RestoresDecision(saved with
            { Cues = [saved.Cues!.Single() with { Evidence = "The red lever." }] }, current, issue.Proposal));
    }
}
