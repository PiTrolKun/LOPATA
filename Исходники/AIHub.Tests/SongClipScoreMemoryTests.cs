using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipScoreMemoryTests
{
    private static readonly OutputModelUse Model = new("writer", "Writer", "1", "storyboard");
    private static readonly Board.Note Turn = new("carry", "present", "live", 4, "She reaches toward the shelf.")
    {
        Result = "Her left hand touches the rose.",
        Changes = [new("ref1", "left_hand", "touching a rose"), new("ref2", "left_hand", "empty")],
        Then = [new(50, "She lifts the rose.", "She holds the rose.",
            [new("ref1", "left_hand", "holding a rose"), new("rose", "location", "above the shelf")])]
    };

    private static readonly Board.Note Detail = new("turn", "detail", "live", 4, "Dust drifts in the light.")
    {
        Result = "Dust settles.", Changes = [], Then = []
    };

    private static SongClipMontageAnalysis Analysis(int count) => new()
    {
        DurationSeconds = count * 4, AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
        Slots = Enumerable.Range(1, count).Select(i => new SongClipMontageSlot(i, (i - 1) * 4, i * 4)).ToArray()
    };

    private static Board.Prepared Score() => new(Analysis(3), Model, [
        new(0, 1, Turn), new(96, 2, Detail), new(192, 3, Detail with
        {
            Moment = "She releases the rose.", Result = "It floats on the water.",
            Changes = [new("ref1", "left_hand", "empty"), new("rose", "location", "on the water")]
        })
    ]);

    [TestMethod]
    public void MovedCutCarriesUnfinishedMoveWithoutLeakingOrReplayingItsResult()
    {
        var board = Score();
        board.Validate(board.Analysis);
        Assert.IsTrue(SongClipScoreMemory.Enabled(board));
        var before = SongClipScoreMemory.For(board, new(1, 0, 3));
        Assert.IsEmpty(before.State);
        Assert.IsNull(before.Prior);
        CollectionAssert.AreEqual(new[] { 0, 48 }, before.Phases.Select(x => x.Frame).ToArray());
        Assert.AreEqual(Turn.Result, before.Phases[0].Result);
        Assert.IsFalse(before.Phases[1].Completes);
        Assert.IsEmpty(before.Phases[1].Changes);
        Assert.IsEmpty(before.Phases[1].Result);
        var after = SongClipScoreMemory.For(board, new(2, 3, 8));
        Assert.AreEqual(new SongClipScoreOutcome(Turn.Result!, 1, 48), after.Prior);
        Assert.AreEqual("touching a rose", after.State.Single(f => f.Entity == "ref1").Value);
        Assert.IsTrue(after.Phases[0].Continuation);
        Assert.IsTrue(after.Phases[0].Completes);
        Assert.AreEqual(0, after.Phases[0].Frame);
        Assert.AreEqual(Turn.Then![0].Action, after.Phases[0].Action);
        Assert.AreEqual(24, after.Phases[1].Frame);
        Assert.DoesNotContain("water", JsonSerializer.Serialize(after));
        Assert.DoesNotContain(Turn.Moment, board.Hints([new(2, 3, 8)]));
    }

    [TestMethod]
    public void CutawayKeepsDistinctSubjectsAndPropUntilAnActualChange()
    {
        var board = Score();
        var scene = SongClipScoreMemory.For(board, new(2, 8, 12));
        Assert.HasCount(3, scene.State);
        CollectionAssert.Contains(scene.State, new SongClipScoreFact("ref2", "left_hand", "empty", 1, 48) { Outcome = Turn.Result! });
        CollectionAssert.Contains(scene.State, new SongClipScoreFact("ref1", "left_hand", "holding a rose", 1, 96) { Outcome = Turn.Then![0].Result });
        CollectionAssert.Contains(scene.State, new SongClipScoreFact("rose", "location", "above the shelf", 1, 96) { Outcome = Turn.Then![0].Result });
        Assert.AreEqual(2, scene.Prior!.Source);
        Assert.AreEqual("on the water", scene.Phases.Single().Changes.Single(c => c.Entity == "rose").Value);
        var merged = SongClipScoreMemory.For(board, new(1, 0, 12));
        CollectionAssert.AreEqual(new[] { 0, 48, 96, 192 }, merged.Phases.Select(p => p.Frame).ToArray());
        Assert.IsTrue(merged.Phases.All(p => p.Completes && !p.Continuation));
    }

    [TestMethod]
    public void LegacyShapeStaysUnchangedAndBrokenScoresAreRejected()
    {
        var legacy = new Board.Note("carry", "detail", "live", 4, "A still lake.");
        var board = new Board.Prepared(Analysis(1), Model, [new(0, 1, legacy)]);
        board.Validate(board.Analysis);
        Assert.IsFalse(SongClipScoreMemory.Enabled(board));
        Assert.AreEqual(5, JsonSerializer.SerializeToElement(legacy).EnumerateObject().Count());
        foreach (var invalid in new[]
        {
            Turn with { Result = null }, Turn with { Changes = null },
            Turn with { Changes = [new("rose", "color", "blue"), new("ROSE", "Color", "red")] },
            Turn with { Then = [Turn.Then![0], Turn.Then[0]] },
            Turn with { Then = [Turn.Then![0] with { Percent = 100 }] }
        })
        {
            var broken = board with { Entries = [new(0, 1, invalid)] };
            Assert.Throws<InvalidDataException>(() => broken.Validate(board.Analysis));
        }
    }

    [TestMethod]
    public async Task RealSchemaAndResumedPageUseChangesOlderThanLastTwoNotes()
    {
        var attempt = new SongClipAttempt("", "", "", "", "Title", "A song", "", SongClipProject.DefaultDenoSettings(), "", 1)
        {
            Model = H3MusicRunner.ModelId, PlanningVersion = 1, NewDirection = true
        };
        var analysis = Analysis(6);
        Board.Partial? first = null;
        using var pause = new CancellationTokenSource();
        Task<VideoStructuredAnswer> Generate(string _, string input, object schema, int budget, CancellationToken token)
        {
            using var request = JsonDocument.Parse(input);
            var keys = request.RootElement.GetProperty("slots").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToArray();
            if (keys.Length > 3) throw new VideoStructuredContextException(3900, budget, 4096);
            var fields = JsonSerializer.SerializeToElement(schema).GetProperty("json_schema").GetProperty("schema")
                .GetProperty("properties").GetProperty(keys[0]).GetProperty("required").EnumerateArray().Select(p => p.GetString()).ToArray();
            CollectionAssert.IsSubsetOf(new[] { "changes", "result", "then" }, fields);
            if (first is not null)
            {
                Assert.AreEqual("b004", keys[0]);
                Assert.Contains("holding a rose", request.RootElement.GetProperty("state").GetRawText());
                Assert.DoesNotContain("holding a rose", request.RootElement.GetProperty("prior").GetRawText());
            }
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(
                keys.ToDictionary(key => key, key => key == "b001" ? Turn : Detail), JsonSerializerOptions.Web), Model));
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() => Board.CreateAsync(attempt, analysis, "A flower.", "",
            Generate, pause.Token, checkpoint: page => { first = page; pause.Cancel(); }, requireScore: true));
        var checkpoint = JsonSerializer.Deserialize<Board.Partial>(JsonSerializer.Serialize(first))!;
        var result = await Board.CreateAsync(attempt, analysis, "A flower.", "", Generate, CancellationToken.None, checkpoint,
            requireScore: true);
        Assert.AreEqual("holding a rose", SongClipScoreMemory.For(result, new(4, 12, 16)).State.Single(f => f.Entity == "ref1").Value);

        var oldPage = checkpoint with { Notes = checkpoint.Notes.Select(n =>
            n with { Changes = null, Then = null, Result = null }).ToArray() };
        var mixed = await Board.CreateAsync(attempt, analysis, "A flower.", "", (_, _, _, _, _) =>
            Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { b004 = Turn, b005 = Detail, b006 = Detail },
                JsonSerializerOptions.Web), Model)), CancellationToken.None, oldPage, requireScore: true);
        Assert.IsNull(mixed.Entries[0].Note.Changes);
        Assert.AreEqual(Turn.Result, mixed.Entries[3].Note.Result);
        Assert.IsEmpty(SongClipScoreMemory.For(mixed, new(4, 12, 16)).State);

        const string oldAnswer = """{"b001":{"link":"turn","plane":"detail","medium":"live","pace":4,"moment":"A lake."}}""";
        await Assert.ThrowsAsync<InvalidDataException>(() => Board.CreateAsync(attempt, Analysis(1), "A flower.", "",
            (_, _, _, _, _) => Task.FromResult(new VideoStructuredAnswer(oldAnswer, Model)), CancellationToken.None,
            checkpoint: _ => Assert.Fail("Unscored model output reached a new checkpoint."), requireScore: true));
    }
}
