using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Tests;

[TestClass]
public sealed class LightProRevisionTests
{
    private static SongClipMontageAnalysis Grid() => new()
    {
        DurationSeconds = 16, AnalyzerRevision = Protocol.UpstreamRevision,
        Slots = [new(1, 0, 4), new(2, 4, 8), new(3, 8, 12), new(4, 12, 16)]
    };
    private static Board.Note Note(params SongClipScoreDelta[] changes) =>
        new("turn", "present", "live", 4, "The bird moves.")
            { Result = "The bird looks to the left.", Changes = changes, Then = [] };
    private static LightProduction Cut()
    {
        var grid = Grid();
        Board.Note[] notes = [Note(new SongClipScoreDelta("ref1", "position", "tree")), Note(),
            Note(new SongClipScoreDelta("ref1", "position", "roof")), Note()];
        return new()
        {
            Board = new(grid, new("test", "Gemma", "1", "director"),
                notes.Select((n, i) => new Board.Entry(i * 96, i + 1, n)).ToArray()),
            Beats = notes.Select((n, i) => new LightBeat($"b{i+1}", n, [1], "Bird moves", "Looks left", [])).ToArray()
        };
    }

    [TestMethod]
    public void NonLocalChangesCannotMasqueradeAsShotEdits()
    {
        Assert.AreEqual("requirements", LightRevisionPolicy.Scope("Изменить результат в требованиях на новый.", "shot"));
        Assert.AreEqual("requirements", LightRevisionPolicy.Scope("Привести описание результата в требованиях в соответствие.", "shot"));
        Assert.AreEqual("requirements", LightRevisionPolicy.Scope("Align the required event result with the story.", "shot"));
        Assert.AreEqual("structure", LightRevisionPolicy.Scope("Объединить кадры 38, 39 и 40 в один.", "shot"));
        Assert.AreEqual("structure", LightRevisionPolicy.Scope("Merge the last three shots.", "shot"));
        Assert.AreEqual("shot", LightRevisionPolicy.Scope("Объединить героев в кадре.", "shot"));
        Assert.AreEqual("shot", LightRevisionPolicy.Scope("Change the result so the bird flies away.", "shot"));
        foreach (var proposal in new[] { "Добавить промежуточный кадр между 55 и 56",
                 "Добавь между сценами 8 и 9 новый общий план", "Разделить сцену 7 на две",
                 "Объедини два соседних кадра", "Insert an intermediate shot between 7 and 8.",
                 "Split the scene in two.", "Merge adjacent shots.", "Изменить длительность кадра" })
            Assert.AreEqual("structure", LightRevisionPolicy.Scope(proposal, "shot"), proposal);
        foreach (var proposal in new[] { "Не добавлять промежуточный кадр. Показать ближе.",
                 "Добавить фонарь в кадр", "Сменить ракурс, показать перчатку крупнее", "Add a lamp to this shot.",
                 "Оставить табличку «Вставить кадр»", "Do not split the scene. Tilt down." })
            Assert.AreEqual("shot", LightRevisionPolicy.Scope(proposal, "shot"), proposal);
        Assert.IsFalse(LightRevisionPolicy.Changed("The bird flies.", "The   bird flies!"));
    }

    [TestMethod]
    public void ChangingOutcomeRevokesApprovalButKeepsAuthorDecisionsAndTiming()
    {
        var action = new LightEvent { Id = "event", Action = "Build the bird.", Result = "A red bird.", Start = 4, End = 8 };
        var draft = new LightProDraft
        {
            Intent = "A red bird.", Story = "She creates a red bird.", StoryChecked = true, ApprovedVersion = 2,
            Decisions = [new("meaning", "What changes?", "The bird comes alive.", false)],
            Production = Cut()
        };
        draft.Materials.Cards.Add(new() { Name = "Bird", Events = [action] });
        draft.Trust(true, true);
        Assert.IsFalse(draft.ChangeResults(new Dictionary<string, string> { ["event"] = action.Result }));
        Assert.IsTrue(draft.Automatic);
        Assert.IsTrue(draft.ChangeResults(new Dictionary<string, string> { ["event"] = "A blue bird." }));
        Assert.IsFalse(draft.Automatic || draft.StoryChecked);
        Assert.AreEqual(0, draft.ApprovedVersion);
        Assert.IsNull(draft.Production.Board);
        Assert.AreEqual("The bird comes alive.", draft.Decisions.Single().Answer);
        Assert.AreEqual("A blue bird.", action.Result);
        Assert.AreEqual(4d, action.Start);
        Assert.AreEqual(8d, action.End);
        Assert.IsTrue(draft.History.Any(x => x.Kind == "requirements.revised" && x.Text.Contains("A red bird.")));
    }

    [TestMethod]
    public void LocalOpeningPersistsAfterReloadAndStopsAtNextResult()
    {
        var draft = Cut();
        draft.Openings = [new(2, new("ref1", "position", "window"))];
        var state = JsonSerializer.Deserialize<LightProduction>(JsonSerializer.Serialize(draft))!;
        var board = state.Board!;
        var facts = board.Analysis.Slots.Select(s => LightDirector.WithOpeningChanges(state, s,
            SongClipScoreMemory.For(board, s)).State.SingleOrDefault()?.Value).ToArray();
        CollectionAssert.AreEqual(new string?[] { null, "window", "window", "roof" }, facts);
        Assert.AreEqual("tree", board.Entries[0].Note.Changes![0].Value);
    }

    [TestMethod]
    public void LocalRewordingKeepsTheOriginalSubjectAndIndependentState()
    {
        var original = Cut();
        var note = Note(new SongClipScoreDelta("ref1", "clothing", "blue coat"));
        var photo = SongClipDirectionReference.Create("attachments/p1.png", "A bird in a blue coat.",
            new() { Role = "leadVocal" });
        var replacement = new LightBeat("s0001", note, [], "Move", "Look left", ["event"]);
        var kept = LightDirector.PreserveContinuity(replacement, [1], [], original.Beats[0].Note.Changes!, [photo]);
        CollectionAssert.AreEqual(new[] { 1 }, kept.Photos);
        CollectionAssert.AreEquivalent(new[] { "tree", "blue coat" }, kept.Note.Changes!.Select(c => c.Value).ToArray());
        var changed = LightDirector.PreserveContinuity(replacement with { Note = Note(new SongClipScoreDelta("ref1", "position", "pond")) },
            [1], [], original.Beats[0].Note.Changes!, [photo]);
        Assert.AreEqual("pond", changed.Note.Changes!.Single().Value);
        Assert.AreEqual("tree", original.Beats[0].Note.Changes![0].Value);
    }

    [TestMethod]
    public async Task RejectedStoryRevisionPreservesTheExistingStoryAndShots()
    {
        var cut = Cut();
        var draft = new LightProDraft { Story = "A bird perches in a tree.", StoryChecked = true,
            Production = cut, Intent = "A bird by the window.", RevisionText = "Move the bird to the window." };
        draft.Trust(true, true);
        int calls = 0;
        var room = new LightRoom(new() { LightPro = draft }, Grid(), (_, input, _, _, thinking, _) =>
        {
            Assert.IsTrue(thinking);
            StringAssert.Contains(input, draft.RevisionText);
            StringAssert.Contains(input, draft.Intent);
            var text = ++calls == 1 ? """{"story":"A bird perches on a roof."}""" : """{"applied":false,"issues":[]}""";
            return Task.FromResult(new VideoStructuredAnswer(text, new("test", "Gemma", "1", "director")));
        }, false);
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            room.StoryAsync(draft.RevisionText, false, () => Assert.Fail(), default));
        Assert.AreEqual("LightPro.Director.NotApplied", error.Message);
        Assert.AreEqual(2, calls);
        Assert.AreSame(cut, draft.Production);
        Assert.AreEqual("A bird perches in a tree.", draft.Story);
        Assert.IsTrue(draft.StoryChecked);
        Assert.IsFalse(draft.Automatic);
    }

    [TestMethod]
    public async Task EditRoutesRejectOutOfScopeAndPlaceOpeningAtTheCorrectBoundary()
    {
        var state = Cut();
        state.Scenes = Grid().Slots.Select(s => new LightScene(s.Index, s.StartSeconds, s.EndSeconds,
            "", "", "bird", "fly", "land", "wide", "The bird is in the tree.", [])).ToArray();
        var draft = new LightProDraft { Production = state };
        int calls = 0;
        var director = new LightDirector(null!, null!, Grid(), draft, (_, input, _, _, _, _) =>
        {
            calls++;
            StringAssert.Contains(input, "tree");
            return Task.FromResult(new VideoStructuredAnswer(
                """{"scope":"opening","fact":1,"value":"window"}""", new("test", "Gemma", "1", "director")));
        }, () => Assert.Fail(), (_,_) => { }, key => key);
        foreach (var request in new[] { "Объединить сцены 2 и 3.", "Изменить результат в требованиях на новый." })
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => director.RevisedCutAsync(state, 2, request, default));
        Assert.AreEqual(0, calls);
        var (candidate, scope) = await director.RevisedCutAsync(state, 2, "Start the shot with the bird at the window.", default);
        Assert.AreEqual("opening", scope);
        Assert.AreEqual(1, calls);
        Assert.IsEmpty(state.Openings);
        Assert.AreSame(state.Board, candidate.Board);
        Assert.AreEqual("window", candidate.Openings.Single().Change.Value);
        Assert.AreEqual(2, candidate.Openings.Single().Index);
    }

    [TestMethod]
    public async Task CameraOnlyChangeCannotBeRecordedAsAChangedAction()
    {
        var state = Cut();
        state.Scenes = [new(1, 0, 4, "", "", "bird", "fly", "land", "wide", "Bird flies. Wide view.", [])];
        var draft = new LightProDraft { Production = state };
        int calls = 0;
        var director = new LightDirector(null!, null!, Grid(), draft, (_, input, _, _, _, _) =>
        {
            calls++;
            StringAssert.Contains(input, "Close view");
            StringAssert.Contains(input, "Wide view");
            return Task.FromResult(new VideoStructuredAnswer(
                """{"applied":false,"reason":"Only the camera changed."}""", new("test", "Gemma", "1", "director")));
        }, () => Assert.Fail(), (_,_) => { }, key => key);
        var candidate = state with { Scenes = [state.Scenes[0] with { Prompt = "Bird flies. Close view." }] };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            director.VerifyRevisionAsync(state, state, 1, "Bird should walk.", "shot", default));
        Assert.AreEqual(0, calls);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            director.VerifyRevisionAsync(state, candidate, 1, "Bird should walk.", "shot", default));
        Assert.AreEqual(1, calls);
        Assert.AreSame(state, draft.Production);
        Assert.IsEmpty(state.UserEdits);
        Assert.IsFalse(draft.History.Any(x => x.Kind == "scene.revised"));
    }

    [TestMethod]
    public async Task RereadUsesSourceCardsAnswersAndCommandsWithoutCombiningUnrelatedFixes()
    {
        var draft = new LightProDraft { Production = Cut(), Intent = "A blue bird.", Story = "The bird flies.",
            Decisions = [new("style", "How?", "Gradually", false)] };
        draft.Materials.Cards.Add(new() { Name = "Bird", Description = "A blue bird in a small coat." });
        var scenes = Grid().Slots.Select(s => new LightScene(s.Index, s.StartSeconds, s.EndSeconds,
            "", "", "bird", "fly", "land", "wide", "Actual picture command", [])).ToArray();
        int calls = 0;
        var director = new LightDirector(null!, null!, Grid(), draft, (_, input, _, _, thinking, _) =>
        {
            calls++;
            if (input.Contains("suggestedScope"))
            {
                var target = input.Contains("Show the tree in focus") ? "camera" : "shot";
                return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { scope = target, fact = 0, value = "" }),
                    new("test", "Gemma", "1", "director")));
            }
            Assert.IsTrue(thinking);
            StringAssert.Contains(input, "Gradually");
            StringAssert.Contains(input, "A blue bird in a small coat.");
            StringAssert.Contains(input, "Actual picture command");
            var text = """
                {"summary":"Two details need checking","issues":[
                  {"index":2,"earlier":1,"scope":"shot","problem":"Position changed","proposal":"Keep the tree"},
                  {"index":2,"earlier":1,"scope":"camera","problem":"Incorrect view","proposal":"Show the tree in focus"}]}
                """;
            return Task.FromResult(new VideoStructuredAnswer(text, new("test", "Gemma", "1", "director")));
        }, () => { }, (_,_) => { }, key => key);
        await director.ReviewAsync(draft.Production, scenes, default);
        await director.ReviewAsync(draft.Production, scenes, default);
        Assert.AreEqual(3, calls);
        Assert.IsTrue(draft.Production.Issues.All(i => LightRevisionPolicy.Ready(scenes[1], i)));
        CollectionAssert.AreEqual(new[] { "shot", "camera" }, draft.Production.Issues.Select(i => i.Scope).ToArray());
    }
}
