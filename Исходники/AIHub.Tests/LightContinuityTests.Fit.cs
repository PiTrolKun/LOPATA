using AIHub.Services.SongClip;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

public sealed partial class LightContinuityTests
{
    [TestMethod]
    public void MomentaryActionsStayInTheShotWithoutOverwritingDurableOutcomes()
    {
        static bool Temporary(string key, string value) =>
            LightDirector.MomentaryState(new("ref1", key, value));
        Assert.IsTrue(Temporary("gesture", "reaching out"));
        Assert.IsTrue(Temporary("current_movement", "crossing the courtyard"));
        Assert.IsTrue(Temporary("stumbles through snowdrifts, constantly tripping",
            "Elphiera stumbles through snowdrifts, constantly tripping"));
        Assert.IsTrue(Temporary("waves at a ship", "Ada waves at a ship."));
        Assert.IsTrue(Temporary("slowly walking away", "slowly walking away"));
        Assert.IsFalse(Temporary("damage", "a broken handle"));
        Assert.IsFalse(Temporary("location", "near the gate"));
        Assert.IsFalse(Temporary("turns blue", "the car turns blue"));
        Assert.IsFalse(Temporary("ring colour", "ring colour"));
        Assert.IsFalse(Temporary("state", "open"));
        Assert.IsFalse(Temporary("movement of the clock", "broken"));
        Assert.IsFalse(Temporary("light", "amber"));
    }

    [TestMethod]
    public void LegacyCaptionOnlyShortensAnIncompleteMixedWord()
    {
        var prefix = string.Concat(Enumerable.Repeat("Камера следует за птицей. ", 5));
        var legacy = prefix + "Показать ветви, глядя сквозь дере\uD154";
        Assert.AreEqual(prefix + "Показать ветви…", LightRules.DecisionExcerpt(legacy));
        foreach (var text in new[] { prefix + "Снять слева", prefix + "Имя героя — 한글",
            prefix + "Снять в стиле POV", prefix + "В кадре герой 김", "Все деревья" })
            Assert.AreEqual(text, LightRules.DecisionExcerpt(text));
    }

    [TestMethod]
    public async Task OnlyTheSameUndatedCameraRequestMayUseASingleLocalCorrection()
    {
        var draft = new LightProDraft { Correction = "Камера должна показать отражение в окне." };
        var first = new LightIssue(1,0,"Камера не показывает отражение в окне.", "Наклонить камеру к окну.");
        var local = new LightIssue(2,0,"Камера должна показать отражение в окне.", "Камера фокусируется на отражении.");
        var gate = new LightIssue(2,0,"Ворота закрыты.", "Открыть ворота.");
        LightReading[] pages = [new("section","",[local,gate]),new("summary","",[first])];
        var state = draft.Production;
        LightScene[] views = [new(1,0,3,"","","","A bird flies.","","","",[]),
            new(2,3,6,"","","","The bird lands.","","","",[])];
        string correction = draft.Correction, count = "one";
        int calls = 0, instruction = 1;
        var director = new LightDirector(Attempt(),null!,Grid(),draft,(_,input,_,_,_,_) =>
        {
            calls++;
            StringAssert.Contains(input, first.Problem);
            return Reply(new { count, instruction });
        },()=>{},(_,_)=>{},x=>x);
        async Task<LightIssue[]> Run(LightIssue overview, LightIssue detail)
        {
            LightIssue Ready(LightIssue x) => x with
            {
                Repair=new(x.Scope,0,"",LightRevisionPolicy.Stamp(views[x.Index-1], x))
            };
            var issues = new List<LightIssue> { Ready(overview), Ready(detail), gate };
            await director.ResolveCameraOverlapAsync(state,views,pages,[1],issues,default);
            return issues.ToArray();
        }
        var result=await Run(first,local);
        Assert.HasCount(2,result);
        Assert.AreEqual(local with { Scope="camera" },result[0] with { Repair=null });
        Assert.IsTrue(LightRevisionPolicy.Ready(views[1],result[0]));
        Assert.AreEqual(gate,result[1]);
        Assert.HasCount(3,await Run(first,local with { Proposal="Добавить промежуточный кадр между 1 и 2." }));
        count="both";
        Assert.HasCount(3,await Run(first,local));
        count="one";
        instruction=2;
        Assert.HasCount(3,await Run(first,local));
        draft.Correction=correction+" Другую сцену снять сверху.";
        Assert.HasCount(3,await Run(first,local));
        instruction=1;
        Assert.AreEqual(4,calls);
        Assert.HasCount(3,await Run(first,local with { Decision="timed" }));
        Assert.HasCount(3,await Run(first with { Earlier = 1 },local));
        Assert.HasCount(3,await Run(first,local with { Problem="Камера пропустила птичье гнездо." }));
        draft.Correction="В обоих кадрах камера должна показать отражение в окне.";
        Assert.HasCount(3,await Run(first,local));
        draft.Correction=correction;
        views[0]=views[0] with { EventIds=["mandatory"] };
        Assert.HasCount(3,await Run(first,local));
        Assert.AreEqual(4,calls);
        Assert.IsTrue(LightDirector.SharedRequest("Camera tilts to show the gate",
            "The camera missed the gate. Tilt to show the gate.", "Camera needs to show the gate."));
        Assert.IsFalse(LightDirector.SharedRequest("A new shot","A new shot","A new shot"));
    }

    [TestMethod]
    public void TransientPostureAndTheOperatorsChoiceOfGloveRespectTheCurrentShot()
    {
        Assert.IsTrue(LightDirector.MomentaryPosture("posture"));
        Assert.IsTrue(LightDirector.MomentaryPosture("Body_Posture"));
        Assert.IsFalse(LightDirector.MomentaryPosture("location"));
        Assert.IsFalse(LightDirector.MomentaryPosture("posture chart"));
        var camera = new LightCamera("continue", "medium", "eye_level",
            "The camera follows a blue mitten.", "Alex waves both blue mittens.", "В фокусе варежки.");
        const string gloves = "Alex: blue fingerless gloves";
        Assert.AreSame(camera, LightDirector.MatchHandwear(camera, []));
        Assert.AreSame(camera, LightDirector.MatchHandwear(camera, [gloves, "Blair: mittens"]));
        var fixedView = LightDirector.MatchHandwear(camera, [gloves]);
        Assert.AreEqual("The camera follows a blue fingerless glove.", fixedView.Motion);
        Assert.AreEqual("Alex waves both blue fingerless gloves.", fixedView.Focus);
        Assert.IsFalse(fixedView.Summary.Contains("варежки"));
        Assert.AreSame(fixedView, LightDirector.MatchHandwear(fixedView, [gloves]));
    }

    [TestMethod]
    public async Task RequiredReactionFollowsOnlyTheCorrespondingChangeAndAnExactOutcomeQuote()
    {
        var draft = new LightProDraft();
        var action = new LightEvent { Action = "The bag strap breaks.", Result = "Alex catches the bag with one hand." };
        draft.Materials.Cards.Add(new() { Name = "Alex", Events = [action] });
        var state = draft.Production;
        state.Wardrobe = [new(1, "bag", "blue satchel", "over one shoulder", true, 0,
            [new(48,"strap breaks","broken strap",true,"broken strap", action.Action + " " + action.Result)])];
        var note = new Board.Note("turn", "present", "live", 4, "Alex stops at the door.")
            { Result = "The door opens.", Changes = [], Then = [] };
        var beat = new LightBeat("b2",note,[],"Alex stops.",note.Result!,[action.Id]) { VisibleOwners = [1] };
        string evidence = action.Result, reaction = action.Result;
        var calls = 0;
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, input, _, _, _, _) =>
        {
            calls++;
            StringAssert.Contains(input, action.Result);
            return Reply(new { verdict = "missing", evidence, reaction });
        }, () => { }, (_,_) => { }, x => x);

        async Task<LightBeat> Check(LightBeat b, double start=2) =>
            await director.CheckReactionAsync(state, b, start, start + 2, default);
        Assert.AreSame(beat, await Check(beat, 0));
        Assert.AreSame(beat, await Check(beat, 4));
        var hidden = beat with { VisibleOwners = [] };
        Assert.AreSame(hidden, await Check(hidden));
        var unrelated = beat with { EventIds = ["different"] };
        Assert.AreSame(unrelated, await Check(unrelated));
        Assert.AreEqual(0, calls);
        var changed = await Check(beat);
        Assert.AreEqual("The door opens. Alex catches the bag with one hand.", changed.Note.Result);
        Assert.AreEqual(note.Moment, changed.Note.Moment);
        Assert.AreEqual(changed.Note.Result, changed.Result);
        Assert.AreSame(changed, await Check(changed));
        evidence = "He flies away.";
        Assert.AreSame(beat, await Check(beat));
        evidence = action.Result;
        reaction = "The bag strap slides down his arm.";
        Assert.AreSame(beat, await Check(beat));
        reaction = "Она ловит сумку рукой.";
        Assert.AreSame(beat, await Check(beat));
    }

    [TestMethod]
    public void PreserveTheCutAndLocationWhileReducingDuplicateTrimDescriptions()
    {
        var glove = new LightWardrobe(1, "fingerless gloves", "blue knitted gloves",
            "covering hands from wrists to fingertips", true, 0, []);
        var open = glove.Consolidate();
        StringAssert.Contains(open.Fit, "fingertips uncovered");
        Assert.AreSame(open, open.Consolidate());
        var closed = glove with { Item = "winter gloves" };
        Assert.AreSame(closed, closed.Consolidate());
        const string shape = "coat, lacing on the left cuff, lacing on the right cuff, lacing with green cord on the left cuff";
        var coat = new LightWardrobe(1,"coat",shape,"loose",true,0,[]);
        var clarified = coat.Consolidate();
        Assert.AreEqual("coat, lacing on the right cuff, lacing with green cord on the left cuff",clarified.Identity);
        Assert.AreSame(clarified, clarified.Consolidate());
    }

    [TestMethod]
    public void TheToneOfAStyleExampleSurvivesButItsEventCannotRepeatOnEveryPage()
    {
        const string example = "Сдержанная комедия: она поправляет сползающий платок.";
        var clock = new LightStoryClock(example + " Светлая кухня.", [new(1,1,0,example)]);
        Assert.AreEqual("Сдержанная комедия Светлая кухня.", clock.Reminder);
        Assert.AreEqual(example, clock.Passages.Single().Text);
        var other = new LightStoryClock("Use steady wide shots. Her sleeve rides up.", []);
        Assert.AreEqual("Use steady wide shots.",other.Reminder);
        Assert.AreEqual("",new LightStoryClock("She shifts the strap.",[]).Reminder);
    }

    [TestMethod]
    public async Task APositionChangeAndItsConsequenceAreTwoIndependentQuotations()
    {
        var draft = new LightProDraft();
        var state = draft.Production;
        state.Wardrobe = [new(1,"cap","green cap","above the eyes",true,0,[])];
        var note = new Board.Note("turn","present","live",4,"Sam waves, the cap slipping down.")
            { Result = "The cap sits lower and Sam smiles.", Changes = [], Then = [] };
        var beat = new LightBeat("b1",note,[],"Sam waves.","Sam smiles.",[]);
        int calls = 0;
        var check = new LightDirector(Attempt(),null!,Grid(),draft,(_,_,_,_,_,_) =>
        {
            var quote = ++calls == 1 ? "cap slipping down" : "a movement never in the request";
            return Reply(new { verdict="conflict", evidence=quote, resultEvidence="cap sits lower",
                moment="Sam waves.", result="Sam smiles.", actionSummary="Sam waves.", resultSummary="Sam smiles." });
        }, () => {}, (_,_) => {}, x => x);
        var both = await check.CheckFitAsync(state,beat,0,4,false,default);
        Assert.AreEqual("Sam waves.",both.Note.Moment);
        Assert.AreEqual("Sam smiles.",both.Note.Result);
        var attempt = beat with { Note = beat.Note with { Moment="Sam touches the cap." }};
        var justResult = await check.CheckFitAsync(state,attempt,0,4,false,default);
        Assert.AreEqual(attempt.Note.Moment,justResult.Note.Moment);
        Assert.AreEqual("Sam smiles.",justResult.Note.Result);
        Assert.AreEqual(2,calls);
    }

    [TestMethod]
    [DataRow("", false)]
    [DataRow("cap slides over both eyes", false)]
    [DataRow("cloth bunches up at the waist", true)]
    public async Task ABlankFindingNeedsAnIndependentLiteralSourceBeforeRepair(string quote, bool change)
    {
        var draft = new LightProDraft();
        var state = draft.Production;
        state.Wardrobe = [new(1,"coat","green coat","below the belt",true,0,[])];
        var note = new Board.Note("turn","present","live",4,"Sam pulls on the coat.")
            { Result = "The cloth bunches up at the waist as Sam laughs.", Changes = [], Then = [] };
        var beat = new LightBeat("b1",note,[],note.Moment,note.Result,[]);
        int calls = 0;
        var check = new LightDirector(Attempt(),null!,Grid(),draft,(_,_,_,_,_,_) =>
        {
            if (++calls == 1) return Reply(new { verdict="conflict", evidence="", resultEvidence="",
                moment="Sam walks.", result="Sam laughs.", actionSummary="Walk.", resultSummary="Sam laughs." });
            return Reply(new { evidence="", resultEvidence=quote });
        }, () => {}, (_,_) => {}, x => x);
        var repaired = await check.CheckFitAsync(state,beat,0,4,false,default);
        Assert.AreEqual(note.Moment,repaired.Note.Moment);
        Assert.AreEqual(change ? "Sam laughs." : note.Result,repaired.Note.Result);
        Assert.AreEqual(2,calls);
    }
}
