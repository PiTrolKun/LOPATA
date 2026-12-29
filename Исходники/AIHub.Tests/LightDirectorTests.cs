using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Tests;

[TestClass]
public sealed class LightDirectorTests
{
    [TestMethod]
    public void InternalStateKeysAreNotVisualDescriptions()
    {
        Assert.IsFalse(LightDirector.EnglishText("ref3 closes his fist over the brass key ref2."));
        Assert.IsFalse(LightDirector.EnglishText("The woman in Reference #2 turns away."));
        Assert.IsTrue(LightDirector.EnglishText("The man in the ochre coat holds the brass key."));
    }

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
    private static Board.Note Note(string action = "The gate begins to swing.") =>
        new("carry", "present", "live", 9, action)
        { Result = "The gate is open.", Changes = [new("gate", "state", "open")], Then = [] };

    [TestMethod]
    public void SplitVoicesAtOverlapAndUseLocalSecondsForOnlyThePicturedPerformers()
    {
        var duo = new LightProMaterials
        {
            Cards = [new() { Parts = ["М1"], Files = [Picture(2).File] }, new() { Parts = ["Ж1"], Files = [Picture(1).File] }],
            Spans = [
                new() { Start = 1, End = 6, Parts = ["М1"], Confirmed = true },
                new() { Start = 5, End = 8, Parts = ["Ж1"], Confirmed = true },
                new() { Start = 8, End = 12, Parts = ["М1"], Confirmed = false }]
        };
        var parts = LightDirector.Slice(duo, 4, 10);
        Assert.HasCount(4, parts);
        CollectionAssert.AreEquivalent(new[] { "М1", "Ж1" }, parts[1].Parts);
        var both = LightDirector.VoiceText(duo, [Picture(1), Picture(2)], [1, 2], parts);
        StringAssert.Contains(both, "0.0000 to 1.0000 seconds for <Subject 2>");
        StringAssert.Contains(both, "1.0000 to 2.0000 seconds for <Subject 1> and <Subject 2>");
        StringAssert.Contains(both, "2.0000 to 4.0000 seconds for <Subject 1>");
        Assert.IsFalse(both.Contains("4.0000 to"));
        Assert.AreEqual("directed", LightDirector.VoiceMode(both));
        var listener = LightDirector.VoiceText(duo, [Picture(1), Picture(2)], [1], parts[..1]);
        Assert.AreEqual("soundtrack", LightDirector.VoiceMode(listener));
        duo.Instrumental = true;
        var silent = LightDirector.VoiceText(duo, [Picture(1)], [1], LightDirector.Slice(duo, 4, 8));
        Assert.AreEqual("silent", LightDirector.VoiceMode(silent));
        Assert.AreEqual("", LightDirector.VoiceText(duo, [Picture(1)], [], parts));
    }

    [TestMethod]
    public void TextOnlySingerDoesNotBorrowASecondPerformersFace()
    {
        var cast = new LightProMaterials { Cards = [new() { Name = "Narrator", Parts = ["М1"] }] };
        var roles = new[] { new SongClipReferenceRole(1, "performer", "A different singer in a red coat.") };
        var directions = LightDirector.VoiceText(cast, [Picture(1)], [],
            [new() { Start = 1, End = 3, Parts = ["М1"], Confirmed = true }], [new(1, "the older man")]);
        StringAssert.Contains(directions, "seconds for the older man");
        Assert.IsFalse(directions.Contains("<Subject 1>"));
        var shot = new SongClipMontageShot(1, 0, 4, LightDirector.DescribedCast + "An older man. " + directions,
            [], "fresh", true, [], "wide", "profile");
        Protocol.ValidateReferences(shot, roles, true, lightPro: true);
        Assert.ThrowsExactly<InvalidDataException>(() => Protocol.ValidateReferences(shot, roles, true));
        Assert.ThrowsExactly<InvalidDataException>(() => Protocol.ValidateReferences(shot with { Prompt = directions },
            roles, true, lightPro: true));
    }

    [TestMethod]
    public void EarlierFreeEventReservesTimeForTheNextAuthorsCue()
    {
        var late = new LightEvent { Start = 4, End = 8, Order = 2 };
        var early = new LightEvent { Order = 1 };
        var materials = new LightProMaterials { Cards = [new() { Events = [late] }, new() { Events = [early] }] };
        var cells = Board.Cells(Grid(), new("", [], [], []));
        var windows = LightDirector.Windows(materials, cells);
        CollectionAssert.AreEqual(new[] { 1, 2 }, windows[0]);
        CollectionAssert.AreEqual(new[] { 2 }, windows[1]);
        early.Start = 8;
        early.End = 12;
        Assert.ThrowsExactly<InvalidDataException>(() => LightDirector.Windows(materials, cells));
    }

    [TestMethod]
    public void StateFollowsTheSamePersonAcrossNewPhotographsWithoutLeakingIntoCutaways()
    {
        var portrait = Picture(1);
        var otherView = portrait with { File = "attachments/other.png" };
        var context = new SongClipScoreContext([new("ref1", "clothing", "blue coat", 1, 4)],
            [new(0, "The woman waves.", "The crowd waves back.", 2, false, true)]);
        Assert.IsEmpty(LightDirector.Carry(context, [portrait, otherView], []).ToArray());
        var fact = LightDirector.Carry(context, [portrait, otherView], [2]).Single();
        StringAssert.Contains(fact, "<Subject 2>");
        StringAssert.Contains(fact, "blue coat");
        Assert.IsEmpty(LightDirector.Carry(context, [portrait, Picture(2)], [2]).ToArray());
        var materials = new LightProMaterials { Cards = [new() { Parts = ["М1"], Files = [portrait.File, otherView.File] }] };
        var voice = LightDirector.VoiceText(materials, [portrait, otherView], [1, 2],
            [new() { Start = 0, End = 1, Parts = ["М1"], Confirmed = true }]);
        StringAssert.Contains(voice, "<Subject 1>");
        Assert.IsFalse(voice.Contains("<Subject 2>"));
    }

    [TestMethod]
    public void LargeCastDoesNotRelaxTheNinePictureBudgetIncludingTheAnchor()
    {
        var refs = Enumerable.Range(1, 11).Select(Picture).ToArray();
        SongClipReferences.ValidateNewAttempt(Attempt(refs));
        var roles = refs.Select((r, i) => new SongClipReferenceRole(i + 1, r.Kind, r.Description)).ToArray();
        var shot = new SongClipMontageShot(2, 4, 4, "The performers stand at the door.", [],
            "match", true, Enumerable.Range(3, 9).ToArray(), "medium", "eye_level");
        Assert.ThrowsExactly<InvalidDataException>(() => Protocol.ValidateReferences(shot, roles, true));
        Assert.AreEqual("fresh", LightDirector.Transition(shot with { Index = 1 }, shot));
        Protocol.ValidateReferences(shot with { Transition = "fresh" }, roles, true);
        var close = shot with { ReferenceIndices = [11], Transition = "continue" };
        Assert.AreEqual("match", LightDirector.Transition(close with { Index = 1, ShotSize = "wide" }, close));
        Assert.AreEqual("fresh", LightDirector.Transition(close with { Index = 1, ReferenceIndices = [2] }, close));
    }

    [TestMethod]
    public void LockPhotoAndEventCutsInTheNativeSchedule()
    {
        var source = new SongClipLyricSource("", [], [], []);
        var grid = Grid();
        var cells = Board.Cells(grid, source);
        var plan = Board.ScheduleClock(Attempt(), grid, source, cells, [Note(), Note(), Note()],
            new("test", "Gemma", "1", "director"), default, [false, true, true]);
        plan.Validate(grid);
        Assert.IsTrue(plan.Analysis.Slots.Any(s => s.StartSeconds == 4));
        Assert.IsTrue(plan.Analysis.Slots.Any(s => s.StartSeconds == 8));
        Assert.IsFalse(LightDirector.Fits(4, 8, 0, 4));
        Assert.IsTrue(LightDirector.Fits(4, 8, 4, 8));
        Assert.IsFalse(LightDirector.Fits(4, 8, 8, 12));
    }

    [TestMethod]
    public async Task ResumeFromTheScoreRunsOnlyTheOperatorAndKeepsTheBoundEvent()
    {
        var draft = new LightProDraft { Intent = "A quiet scene.", Story = "The gate opens." };
        draft.Materials.Instrumental = true;
        draft.Materials.Cards.Add(new() { Name = "Gate", Category = "object",
            Events = [new() { Id = "event", Action = "The gate opens.", Start = 4, End = 8 }] });
        var request = Attempt();
        var source = SongClipVisualProtocol.Source(request);
        var invocations = new List<string>();
        bool interrupt = true;
        Task<VideoStructuredAnswer> Generate(string system, string user, object schema, int tokens, bool think, CancellationToken token)
        {
            var keys = JsonSerializer.SerializeToElement(schema).GetProperty("required")
                .EnumerateArray().Select(x => x.GetString()!).ToArray();
            string key = keys[0];
            invocations.Add(key);
            Assert.AreEqual(key[0] is 'b' or 'e', think);
            object answer;
            if (key == "style") answer = new { style = "A quiet film in the soft dawn light." };
            else if (key == "e1") answer = new { e1 = 2 };
            else if (key[0] == 'b')
            {
                answer = keys.ToDictionary(id => id, id => new
                {
                    link = "turn", plane = "present", medium = "live", pace = 4,
                    moment = id == "b002" ? "The gate slowly opens." : id == "b001"
                        ? "A bird sits near the closed gate." : "A bird leaves through the gate.",
                    result = "The bird looks up.", changes = Array.Empty<int>(), photos = Array.Empty<int>(),
                    actionSummary = "Movement", resultSummary = "Result", actors = Array.Empty<int>()
                });
            }
            else
            {
                if (interrupt) throw new OperationCanceledException();
                answer = keys.ToDictionary(id => id, _ => new
                {
                    transition = "match", shotSize = "wide", cameraAngle = "profile", motion = "The camera moves slowly.",
                    focus = "The sharp gate fills the frame.", summary = "A clear view."
                });
            }
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(answer), new("test", "Gemma", "1", "director")));
        }
        var director = new LightDirector(request, null!, Grid(), draft, Generate, () => { }, (_, _) => { }, x => x);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => director.PrepareCutAsync(draft.Production, source, default));
        Assert.IsNotNull(draft.Production.Board);
        draft.Production = JsonSerializer.Deserialize<LightProduction>(JsonSerializer.Serialize(draft.Production))!;
        interrupt = false;
        invocations.Clear();
        await director.PrepareCutAsync(draft.Production, source, default);
        CollectionAssert.AreEqual(new[] { "s0001" }, invocations);
        var plan = director.Plan(draft.Production, source);
        Assert.AreEqual("event", draft.Production.Beats[1].EventIds.Single());
        StringAssert.Contains(plan.Shots[1].Prompt, "The gate slowly opens.");
        Assert.AreEqual("fresh", plan.Shots[0].Transition);
        Assert.IsNull(plan.ReferenceRoles);
    }

    [TestMethod]
    public void PatchInsideAnActionPreservesOtherPromptsAndDoesNotAdvanceTheOldOutcome()
    {
        var grid = Grid();
        var attempt = Attempt();
        var director = new LightDirector(attempt, null!, grid, new LightProDraft(),
            (_, _, _, _, _, _) => throw new AssertFailedException("No model"), () => { }, (_, _) => { }, x => x);
        var state = new LightProduction
        {
            Board = new(grid, new("test", "Gemma", "1", "director"), [new(0, 1, Note())]),
            Style = "A live performance at the castle.",
            Beats = [new("b001", Note(), [], "Gate", "Open", ["event"])],
            Cameras = grid.Slots.Select(_ => new LightCamera("fresh", "wide", "profile",
                "The camera moves slowly.", "The sharp gate fills the frame.", "Look")).ToArray()
        };
        var song = SongClipVisualProtocol.Source(attempt);
        var original = director.Plan(state, song);
        var copy = JsonSerializer.Deserialize<LightProduction>(JsonSerializer.Serialize(state))!;
        var change = Note("Wind brushes the grass.") with { Result = "The grass bends.", Changes = [] };
        LightDirector.Replace(copy, grid.Slots[1], new("s002", change, [], "Wind", "Grass", ["event"]));
        var revised = director.Plan(copy, song);
        var valid = Protocol.Validate(revised, attempt, grid, allowEditedPrompts: true, englishPrompts: true);
        var request = new JsonObject();
        var render = H3MontageRunner.PrepareRender(request, attempt, valid, copy.Board, grid);
        Assert.IsNotNull(request["scoreRender"]);
        Assert.AreEqual(original.Shots[0].Prompt, render.Shots[0].Prompt);
        Assert.AreNotEqual(original.Shots[1].Prompt, render.Shots[1].Prompt);
        Assert.AreEqual(original.Shots[2].Prompt, render.Shots[2].Prompt);
        Assert.IsEmpty(SongClipScoreMemory.For(copy.Board!, grid.Slots[2]).State);
        Assert.HasCount(1, state.Board.Entries);
        Assert.HasCount(3, copy.Board!.Entries);
        Assert.AreEqual("event", copy.Beats[1].EventIds.Single());
    }
}
