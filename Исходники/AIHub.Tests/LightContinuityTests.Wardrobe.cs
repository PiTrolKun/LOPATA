using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Tests;

public sealed partial class LightContinuityTests
{
    [TestMethod]
    public async Task OnlyAnEarlierMoveOfTheSameItemIsSupersededAndTheViewIsKept()
    {
        const string answer = "At the bridge the scarf slips down once.";
        const string instruction = "Use a low angle with a slipping scarf.";
        var card = new LightCard { Name = "Alex" };
        var draft = new LightProDraft { DetailMoments = [new(card.Id, answer, 4, "At the bridge.")] };
        draft.Materials.Cards.Add(card);
        var state = draft.Production;
        state.Wardrobe = [new(1, "scarf", "red scarf", "snug", true, 0,
            [new(144, "slips", "loose", true, "", answer)])];
        var earlier = new LightScene(1, 0, 4, "", "", "", "Stops.", "Stands.", "low", "", []);
        int first = 6, calls = 0;
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, _, _, _, _, _) =>
        {
            calls++;
            return Reply(new { answer = 1, first, last = 8 });
        }, () => { }, (_,_) => { }, x => x);
        async Task<string> Check(string line, LightScene? scene = null) =>
            await director.CurrentInstructionAsync(state, scene ?? earlier, line, default);
        Assert.AreEqual(instruction, await Check(instruction, earlier with { Start = 4, End = 8 }));
        Assert.AreEqual("Use a low angle.", await Check("Use a low angle."));
        Assert.AreEqual(0, calls);
        Assert.AreEqual("Use a low angle", await Check(instruction));
        var unrelated = instruction.Replace("scarf", "hat");
        Assert.AreEqual(unrelated, await Check(unrelated));
        first = 1;
        Assert.AreEqual(instruction, await Check(instruction));
        Assert.AreEqual(3, calls);
    }
    [TestMethod]
    public async Task TheSameLayerIsClarifiedOnceAndTranslatingALabelKeepsTheOriginalDecision()
    {
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new LightProDraft { Idea = "Она тянется за книгой. Плащ сдвигается и видна блузка." };
        draft.Materials.Cards.Add(new() { Name = "Лена" });
        var scans = 0;
        var offers = 0;
        var room = new LightRoom(project, Grid(), (_, input, _, _, _, _) =>
        {
            if (input.Contains("\"label\"")) return Reply(new { label = "блузка" });
            if (input.Contains("\"missing\""))
            {
                offers++;
                return Reply(new { kind = "garment", moment = "Блузка видна, когда героиня тянется за книгой.",
                    advice = "Светлая блузка из шёлка.", position = "Свободно сидит под плащом.",
                    boundary = "clear" });
            }
            scans++;
            return Reply(new
            {
                garments = new[]
                {
                    new { type = "shift", source = 2, card = 1, layer = 0, item = "плащ",
                        outer = "", evidence = "Плащ сдвигается", conflict = "", look = "", fit = "", limit = "" },
                    new { type = "revealOnShift", source = 2, card = 1, layer = 0, item = "blouse",
                        outer = "плащ", evidence = "видна блузка", conflict = "", look = "", fit = "", limit = "" }
                },
                objects = Array.Empty<int>()
            });
        }, true);
        Assert.IsTrue(await room.CheckDetailsAsync(7, default));
        Assert.AreEqual(1, scans);
        Assert.AreEqual(1, offers);
        var item = draft.DetailCheck!.Questions.Single();
        Assert.AreEqual("блузка", item.Item);
        StringAssert.Contains(item.Question, "насколько");
        StringAssert.Contains(item.Question, "Плащ сдвигается и видна блузка");
        Assert.IsFalse(item.Question.Contains("героиня тянется", StringComparison.Ordinal));
        draft.ResolveDetail("", true);
        room.CompleteDetails(7);
        var accepted = draft.Resolutions.Single();
        StringAssert.Contains(accepted.Answer, "«плащ» смещается");
        StringAssert.Contains(accepted.Answer, "двух пальцев");
        Assert.AreEqual("плащ", accepted.Outer);
        Assert.IsFalse(await room.CheckDetailsAsync(10, default));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task VisibleCuffsFollowTheRightOwnerAndOnlyTheRequiredEventCanDamageAnItem(bool restated)
    {
        var grid = Grid();
        var draft = new LightProDraft();
        var final = new LightEvent { Action = "The bag strap tears at the door.", Result = "One strap is broken." };
        var card = new LightCard { Name = "Alex", Description = "A blue shoulder bag over a coat.",
            Layers = [new() { Name = "shirt", Initial = "Only the cuffs are visible.", Fit = "loose" }],
            Events = [final] };
        draft.Materials.Cards.Add(card);
        var state = draft.Production;
        state.Placements = [new(final.Id, 3)];
        var director = new LightDirector(Attempt(), null!, grid, draft, (_, input, _, _, _, _) =>
        {
            if (input.Contains("\"wardrobe\"")) return Reply(new { additions = Array.Empty<object>() });
            if (input.Contains("\"timeline\"")) return Reply(new
            {
                changes = new[] { new { source = 1, quote = "The bag strap tears at the door", item = "bag", cell = 1, kind = "damage", part = "strap",
                    motion = "The bag strap tears.", after = "One strap is broken.", visible = true, newLook = restated ? "Blue bag with a torn strap." : "" } }
            });
            return Reply(new
            {
                pieces = new[]
                {
                    new { layer = 1, item = "shirt", identity = "A loose white shirt", fit = "cuffs showing", visibility = "partly" },
                    new { layer = 0, item = "bag", identity = "A blue shoulder bag", fit = "on shoulder", visibility = "shown" }
                }
            });
        }, () => { }, (_,_) => { }, x => x);
        await director.DressAsync(state, [new("b1", 0, 4, [], ""), new("b2", 4, 8, [], ""), new("b3", 8, 12, [], "")], default);
        var wardrobe = state.Wardrobe!;
        Assert.IsNotNull(wardrobe[0].During(0, 96));
        Assert.IsEmpty(wardrobe[0].Changes);
        Assert.AreEqual(192, wardrobe[1].Changes.Single().At);
        Assert.IsFalse(wardrobe[1].During(96,192)!.Instruction("Alex", 96).Contains("tear"));
        var last = wardrobe[1].During(192,288)!.Instruction("Alex", 192);
        StringAssert.Contains(last, restated ? "torn strap" : "One strap is broken.");
        StringAssert.Contains(wardrobe[1].During(288,384)!.Identity, restated ? "torn strap" : "One strap is broken.");
        StringAssert.Contains(wardrobe[1].During(288,384)!.Identity, "blue shoulder bag");
        Assert.IsFalse(JsonSerializer.Serialize(wardrobe[1].During(192,288)!.Direction()).Contains("at the door"));
    }

    [TestMethod]
    public void TheSettledPositionCarriesAMeasuredChangeButDoesNotRepeatItsVerb()
    {
        Assert.AreEqual("on the shoulder, offset by 1 cm", LightDirector.RetainOffset("on the shoulder.", "left strap shifts 1 cm"));
        Assert.AreEqual("one centimeter lower", LightDirector.RetainOffset("one centimeter lower", "slips 1 cm"));
        Assert.AreEqual("higher", LightDirector.RetainOffset("higher", "adjusted as she jumps 10 cm"));
    }

    [TestMethod]
    public async Task ExtraDriftHasToMatchExactWordsAndCannotSilentlyOverrideAManualChange()
    {
        var draft = new LightProDraft();
        var state = draft.Production;
        state.Wardrobe = [new(1, "hat", "blue wool hat", "snug", true, 0, [])];
        const string unwanted = "her hat slipping over her eyes";
        var note = new Board.Note("turn", "present", "live", 4, $"Ella turns, {unwanted}.")
            { Result = "She faces the door.", Changes = [], Then = [] };
        var beat = new LightBeat("b1", note, [], "She turns, her hat slipping.", "She faces the door.", []);
        int calls = 0;
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, _, _, _, _, _) =>
            Reply(new { verdict = "conflict", evidence = ++calls == 1 ? "coat falls" : unwanted,
                moment = "Ella turns.", result = "She faces the door.", actionSummary = "She turns.",
                resultSummary = "She faces the door." }), () => { }, (_,_) => { }, x => x);

        Assert.AreSame(beat, await director.CheckFitAsync(state, beat, 0, 4, false, default));
        var fixedBeat = await director.CheckFitAsync(state, beat, 0, 4, false, default);
        Assert.AreEqual("Ella turns.", fixedBeat.Note.Moment);
        Assert.AreEqual("She turns.", fixedBeat.Action);
        Assert.AreEqual(beat.Note.Result, fixedBeat.Note.Result);
        var failure = await Assert.ThrowsExactlyAsync<System.IO.InvalidDataException>(async () =>
            await director.CheckFitAsync(state, beat, 0, 4, true, default));
        Assert.AreEqual("LightPro.Detail.ConflictingFit", failure.Message);
        StringAssert.Contains(beat.Note.Moment, unwanted);
        var intentional = beat with { EventIds = ["explicit"] };
        Assert.AreSame(intentional, await director.CheckFitAsync(state, intentional, 0, 4, false, default));
        var still = beat with { Note = note with { Moment = "Ella is wearing a blue wool hat." } };
        Assert.AreSame(still, await director.CheckFitAsync(state, still, 0, 4, false, default));
        Assert.AreEqual(3, calls);
    }

    [TestMethod]
    public async Task EarlierGuessesCannotMoveTheCostumeAndAnActualCorrectionKeepsItsOwnTime()
    {
        const string rule = "The left strap slides one centimeter at the window. She tightens it again at the door.";
        var card = new LightCard { Name = "Alex", Description = "A blue work apron with a front pocket.",
            Layers = [new() { Name = "apron", Allowed = rule }] };
        var draft = new LightProDraft { Story = "The whole apron keeps falling." };
        draft.Materials.Cards.Add(card);
        var state = draft.Production;
        state.StoryClock = new("A rainy afternoon.", [
            new(1,1,0,"Alex enters the workshop."), new(2,2,96,"The strap moves at the window."),
            new(3,3,192,"Alex tightens the strap at the door.")]);
        string material = "";
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (system, input, _, _, _, _) =>
        {
            if (input.Contains("\"wardrobe\"")) return Reply(new { additions = Array.Empty<object>() });
            if (system.Contains("Find the exact story passage")) return Reply(new { a1 = 2, a2 = 3 });
            if (input.Contains("\"sources\""))
            {
                material = input;
                object Change(string quote, string motion, string after) =>
                    new { source = 1, quote, item = "apron", cell = 1, part = "left strap", kind = "adjust", motion, after, visible = true, newLook = "" };
                return Reply(new { changes = new[]
                {
                    Change("The whole apron keeps falling", "The whole apron slides down.", "Below the waist."),
                    Change("The left strap slides one centimeter at the window", "The strap slides one centimeter.", "One centimeter lower."),
                    Change("The left strap slides one centimeter at the window", "The strap slides again.", "Two centimeters lower."),
                    Change("She tightens it again at the door", "She tightens the strap.", "Tight on the shoulder.")
                } });
            }
            return Reply(new { pieces = new[] { new { layer = 1, item = "apron", identity = "Blue apron with a front pocket",
                fit = "both straps level", visibility = "shown" } } });
        }, () => { }, (_,_) => { }, x => x);
        await director.DressAsync(state, [new("b1", 0, 4, [], ""), new("b2", 4, 8, [], ""), new("b3", 8, 12, [], "")], default);
        StringAssert.Contains(material, rule);
        Assert.IsFalse(material.Contains(draft.Story));
        var garment = state.Wardrobe!.Single();
        CollectionAssert.AreEqual(new[] { 96, 192 }, garment.Changes.Select(m => m.At).ToArray());
        Assert.IsEmpty(garment.During(0, 96)!.Moves);
        StringAssert.Contains(garment.During(96, 192)!.Moves.Single().Motion, "left strap");
        Assert.AreEqual("left strap — One centimeter lower.", garment.During(192, 288)!.Fit);
        Assert.AreEqual("left strap — Tight on the shoulder.", garment.During(288, 312)!.Fit);
        StringAssert.Contains(garment.During(288, 312)!.Identity, "front pocket");
    }

    [TestMethod]
    public async Task ConstructionIsGroundedInThisWearersCardAndNeverAddsMovementOrAnUnseenItem()
    {
        var card = new LightCard { Name = "Alex", Description = "Blue jacket with red piping and brass buttons on the left cuff.",
            Layers = [new() { Name = "shirt", Initial = "Only the collar is visible." }] };
        var draft = new LightProDraft();
        draft.Materials.Cards.Add(card);
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, _, _, _, _, _) =>
            Reply(new { additions = new[]
            {
                new { item = "jacket", evidence = "red piping", detail = "red piping" },
                new { item = "jacket", evidence = "brass buttons on the left cuff", detail = "brass buttons on the left cuff" },
                new { item = "jacket", evidence = "red piping", detail = "red piping" },
                new { item = "jacket", evidence = "red piping", detail = "piping falls off" },
                new { item = "jacket", evidence = "gold chain", detail = "gold chain" },
                new { item = "coat", evidence = "red piping", detail = "red trim" }
            }}), () => { }, (_,_) => { }, x => x);
        LightWardrobe[] items = [new(1,"jacket","Blue jacket","fits closely",true,0,[]),
            new(1,"shirt","white shirt","behind collar",true,2,[])];
        var revised = await director.CompleteConstructionAsync(card, items, default);
        Assert.HasCount(2,revised);
        Assert.AreEqual("Blue jacket, red piping, brass buttons on the left cuff",revised[0].Identity);
        Assert.AreEqual(items[1],revised[1]);
        Assert.AreEqual("Blue jacket", items[0].Identity);
    }

    [TestMethod]
    public void LocalClothingEditPreservesRequiredActionAndCannotAddASentenceOrReplaceTheWrongWords()
    {
        const string text = "В финале она поправляет сползающее пальто, и шов рвётся.";
        const string ending = "шов рвётся";
        Assert.IsTrue(LightRoom.PositionAction(text));
        Assert.IsTrue(LightRoom.PositionAction("The scarf keeps slipping."));
        Assert.AreEqual("В финале она поправляет пальто, и шов рвётся.",
            LightRoom.CorrectPosition(text, "сползающее", "В финале она поправляет пальто, и шов рвётся.", ending));
        Assert.AreEqual(text, LightRoom.CorrectPosition(text, "шов рвётся", "В финале она поправляет пальто, и шов цел.", ending));
        Assert.AreEqual(text, LightRoom.CorrectPosition(text, "сползающее", "Пальто. Другое пальто, шов рвётся.", ending));
        Assert.AreEqual(text, LightRoom.CorrectPosition(text, "сползшее", "", ending));
        const string earlier = "She watches the slipping scarf.";
        const string corrected = "She watches the scarf.";
        Assert.AreEqual(corrected, LightRoom.CorrectPosition(earlier, "slipping", corrected, "the zip breaks"));
        Assert.AreEqual(corrected, LightRoom.CorrectPosition(earlier, "slipping", corrected, corrected));
        const string invented = "She watches the scarf when the zip breaks.";
        Assert.AreEqual(earlier, LightRoom.CorrectPosition(earlier, "slipping", invented, invented));
        Assert.AreEqual(earlier, LightRoom.CorrectPosition(earlier, "slipping",
            "She watches the scarf when the zip breaks.", "the zip breaks"));
        const string repeat = "She adjusts a scarf and the scarf falls.";
        Assert.AreEqual(repeat, LightRoom.CorrectPosition(repeat, "scarf", "coat", ""));
    }


    [TestMethod]
    public void AStationaryEdgeCanBePreservedWithoutAnUnwantedMotionOrLossOfAnEvent()
    {
        const string text = "Пальто сползает, открывая вышивку на шарфе под ним.";
        const string extra = "сползает, открывая вышивку на шарфе под ним";
        const string keep = "открывая вышивку на шарфе под ним";
        const string still = "Видно вышивку на шарфе под пальто.";
        Assert.AreEqual(still, LightRoom.CorrectPosition(text, extra, still, keep));
        Assert.AreEqual(text, LightRoom.CorrectPosition(text, extra, "Видно пальто.", keep));
        Assert.AreEqual(text, LightRoom.CorrectPosition(text, extra, "Она снимает пальто и показывает вышивку на шарфе.", keep));
        const string coat = "The coat slips, revealing the red collar underneath.";
        const string corrected = "We see the red collar above the coat.";
        Assert.AreEqual(corrected, LightRoom.CorrectPosition(coat, "slips, revealing the red collar underneath",
            corrected, "revealing the red collar underneath"));
        const string tear = "The coat slips and the seam tears.";
        Assert.AreEqual(tear, LightRoom.CorrectPosition(tear, "slips and the seam tears", "The seam is intact.", "the seam tears"));
        const string singles = "Her hat slips, revealing the red collar and the zip breaks.";
        Assert.AreEqual(singles, LightRoom.CorrectPosition(singles, "slips, revealing the red collar and the zip breaks",
            corrected, "revealing the red collar and the zip breaks"));
    }

    [TestMethod]
    public async Task OnlyTheAssignedBuckleCanMoveAndTheZipStillBreaksAtTheEnd()
    {
        const string answer = "At the bridge the buckle moves one inch.";
        const string story = "The bag is slipping. Max crosses the bridge. Max grabs the slipping bag and the zip breaks.";
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new LightProDraft();
        draft.Materials.Cards.Add(new LightCard { Name = "Max", Layers = [new() { Name = "satchel", Allowed = answer }] });
        var room = new LightRoom(project, Grid(), (system, body, _, _, _, _) =>
        {
            if (system.Contains("Locate each specific action"))
                return Reply(new { actions = new[] { new { source = 1, quote = answer, number = 2, anchor = "bridge" } } });
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("originalSentence", out var item))
                return Reply(new { extra = "slipping", preserve = "the zip breaks", sentence =
                    item.GetString()!.Contains("grabs") ? "Max grabs the bag and the zip breaks." : "The bag is still." });
            Assert.AreEqual("p2", json.RootElement.GetProperty("story").EnumerateArray().Single().GetProperty("key").GetString());
            return Reply(new { p2 = new { verdict = "repair", sentence = answer } });
        }, false);
        var (text, moments) = await room.AlignProseAsync(story, "", default);
        Assert.AreEqual("The bag is still. At the bridge the buckle moves one inch. Max grabs the bag and the zip breaks.", text);
        Assert.AreEqual(answer, moments!.Single().Passage);
    }

    [TestMethod]
    public async Task RewritingOneAnswerCannotLoseItsPlaceOrProduceASecondPermission()
    {
        const string answer = "At the bridge the buckle moves one inch. The satchel stays closed.";
        const string story = "A buckle moves. Max crosses the bridge. The bus arrives.";
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new LightProDraft();
        var card = new LightCard { Name = "Max", Layers = [new() { Name = "satchel", Allowed = answer }] };
        draft.Materials.Cards.Add(card);
        var room = new LightRoom(project, Grid(), (system, body, _, _, _, _) =>
        {
            if (system.Contains("Locate each specific action"))
                return Reply(new { actions = new[]
                {
                    new { source = 1, quote = "the buckle moves one inch", number = 2, anchor = "bridge" },
                    new { source = 1, quote = "opens the bag", number = 1, anchor = "buckle" },
                    new { source = 1, quote = "stays closed", number = 3, anchor = "wrong" }
                } });
            using var json = JsonDocument.Parse(body);
            var here = json.RootElement.GetProperty("story")[1].GetProperty("performHere");
            Assert.AreEqual("At the bridge the buckle moves one inch.", here[0].GetString());
            return Reply(new
            {
                p1 = new { verdict = "repair", sentence = "The buckle glints." },
                p2 = new { verdict = "repair", sentence = "At the bridge the buckle moves one inch." },
                p3 = new { verdict = "keep", sentence = "" }
            });
        }, false);
        var (text, moments) = await room.AlignProseAsync(story, "", default);
        draft.ChangeStory(text, "");
        draft.DetailMoments = moments;
        var copy = JsonSerializer.Deserialize<LightProDraft>(JsonSerializer.Serialize(draft))!;
        var chosen = copy.DetailMoments!.Single();
        var passage = new LightPassage(2, 4, 192, chosen.Passage);
        Assert.AreEqual(passage, LightDetailMoment.Bound(copy.DetailMoments, card.Id, answer, "buckle moves", [passage]));
        Assert.IsNull(LightDetailMoment.Bound(copy.DetailMoments, "other", answer, "buckle moves", [passage]));
        Assert.IsNull(LightDetailMoment.Bound(copy.DetailMoments, card.Id, answer, "buckle moves",
            [passage with { Text = "A different event." }]));
        Assert.IsNull(LightDetailMoment.Bound(copy.DetailMoments, card.Id, answer, "stays closed", [passage]));
        copy.ChangeStory("A new story.", "Another ending");
        Assert.IsNull(copy.DetailMoments);
    }

    [TestMethod]
    public async Task VerifiedGestureCanBeRestoredOnlyInItsOwnIntervalAndWithoutReplayingTheClothingChange()
    {
        const string answer = "When Sam jumps the clasp drops an inch. It stays there.";
        const string passage = "Sam jumps under the archway.";
        var note = new Board.Note("turn", "present", "live", 4, "Sam runs under the archway.")
            { Result = "The clasp is one inch lower.", Changes = [], Then = [] };
        var beat = new LightBeat("b2", note, [], "Sam runs forward.", note.Result!, []);
        var draft = new LightProDraft();
        var card = new LightCard { Name = "Sam", Layers = [new() { Name = "coat", Allowed = answer }] };
        draft.Materials.Cards.Add(card);
        draft.DetailMoments = [new(card.Id, "When Sam jumps the clasp drops an inch.", 2, passage)];
        var state = draft.Production;
        state.StoryClock = new("A chase", [new(2, 2, 96, passage)]);
        state.Wardrobe = [new(1, "coat", "gray coat", "clasp at shoulder", true, 0,
            [new(96, "clasp drops an inch", "one inch lower", true, "", answer)])];
        int calls = 0;
        var evidence = "Sam jumps";
        var gesture = "Sam jumps.";
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, input, _, _, _, _) =>
        {
            calls++;
            StringAssert.Contains(input, "When Sam jumps");
            Assert.IsFalse(input.Contains("It stays there."));
            return Reply(new { verdict = "missing", evidence, gesture, actionSummary = "Sam runs and jumps." });
        }, () => { }, (_,_) => { }, x => x);

        async Task<LightBeat> Check(double from, bool edit = false, LightBeat? source = null) =>
            await director.CheckTriggerAsync(state, source ?? beat, from, from + 4, edit, default);
        Assert.AreEqual(beat, await Check(0));
        Assert.AreEqual(beat, await Check(8));
        Assert.AreEqual(0, calls);
        var revised = await Check(4);
        Assert.AreEqual("Sam runs under the archway. Sam jumps.", revised.Note.Moment);
        Assert.AreEqual(note.Result, revised.Note.Result);
        Assert.AreEqual("Sam runs and jumps.", revised.Action);
        Assert.AreEqual(revised, await Check(4, source: revised));
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await Check(4, true));
        Assert.AreEqual("LightPro.Detail.ConflictingGesture", error.Message);
        evidence = "he opens the door";
        Assert.AreEqual(beat, await Check(4));
        evidence = "Sam jumps";
        gesture = "His coat slips down again.";
        Assert.AreEqual(beat, await Check(4));
        int before = calls;
        state.StoryClock = new("A chase", [new(2, 2, 96, "The author chose a different action.")]);
        Assert.AreEqual(beat, await Check(4));
        Assert.AreEqual(before, calls);
    }

    [TestMethod]
    public async Task AReviewerCopyingAnOffendingClauseVerbatimGetsOneLocalCorrection()
    {
        const string extra = "her sleeve riding up her wrist";
        var note = new Board.Note("turn", "present", "live", 4, $"Ella turns, {extra}.")
            { Result = "She faces the door.", Changes = [], Then = [] };
        var beat = new LightBeat("b1", note, [], "Ella turns.", "She faces the door.", []);
        var draft = new LightProDraft();
        draft.Production.Wardrobe = [new(1, "shirt", "wool shirt", "sleeves at the wrists", true, 0, [])];
        int calls = 0;
        var director = new LightDirector(Attempt(), null!, Grid(), draft, (_, input, _, _, _, _) =>
        {
            if (++calls == 1) return Reply(new { verdict = "conflict", evidence = extra,
                moment = note.Moment, result = note.Result, actionSummary = "She turns.", resultSummary = "She faces the door." });
            StringAssert.Contains(input, "\"remove\"");
            return Reply(new { moment = "Ella turns.", result = "This change was not requested." });
        }, () => { }, (_,_) => { }, x => x);
        var fixedBeat = await director.CheckFitAsync(draft.Production, beat, 0, 4, false, default);
        Assert.AreEqual("Ella turns.", fixedBeat.Note.Moment);
        Assert.AreEqual(note.Result, fixedBeat.Note.Result);
        Assert.AreEqual(2, calls);
    }
}
