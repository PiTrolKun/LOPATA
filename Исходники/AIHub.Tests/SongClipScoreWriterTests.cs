using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipScoreWriterTests
{
    private static readonly OutputModelUse Model = new("writer", "Writer", "1", "storyboard");
    private static readonly SongClipMontageAnalysis Analysis = new()
    {
        AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = 15,
        Slots = [new(1, 0, 5), new(2, 5, 10), new(3, 10, 15)]
    };

    private static readonly Board.Note Exit = new("carry", "present", "live", 5, "A traveler approaches the door.")
    {
        Result = "A hand grips the handle.", Changes = [],
        Then = [new(50, "He locks it.", "The door is closed.", [new("door", "state", "closed")])]
    };
    private static readonly Board.Note Wait = new("carry", "present", "live", 5, "The traveler waits by the closed door.")
        { Result = "He pockets his keys.", Changes = [], Then = [] };
    private static readonly Board.Prepared BoardData = new(Analysis, Model, [new(0, 1, Exit), new(120, 2, Wait), new(240, 3, Wait)]);

    private static SongClipAttempt Input(string root) =>
        new("", "", "song.wav", "", "Keys", "The curtain opens", "", SongClipProject.DefaultDenoSettings(), root, 1)
        {
            Model = H3MusicRunner.ModelId, PlanningVersion = 1, NewDirection = true,
            ConfirmedTiming = [new("The curtain opens", 1, 3, "matched")]
        };

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ResumedScriptKeepsTimedPhasesGroupedChangesAndOriginals(bool manual)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var attempt = Input(files.Root);
        const string story = "A traveler closes a door and waits by it for the rain to stop.";
        var direction = new SongClipDirectionProduction(
            new("source", story, story, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "test"), BoardData);
        var calls = new List<int>();
        var pause = true;
        var version = new SongClipScriptVersion { Model = "writer" };
        Task<VideoStructuredAnswer> Generate(string system, string body, object format, CancellationToken token)
        {
            var root = JsonNode.Parse(body)!;
            int index = root["slots"]![0]!["index"]!.GetValue<int>();
            if (pause && index == 3) throw new OperationCanceledException();
            calls.Add(index);
            var prompt = JsonSerializer.SerializeToNode(format)!["json_schema"]!["schema"]!["properties"]!["shots"]!["items"]!["properties"]!["prompt"]!;
            Assert.AreEqual(index == 1 ? 2 : 1, prompt["required"]!.AsArray().Count);
            Assert.AreEqual(960, prompt["properties"]!["phase1"]!["maxLength"]!.GetValue<int>());
            Assert.AreEqual(index == 1 ? 0 : 1, root["score"]!["state"]!.AsArray().Count);
            if (index > 1) Assert.AreEqual("closed", root["score"]!["state"]![0]!["value"]!.GetValue<string>());
            Assert.IsTrue(system.Contains(SongClipScoreWriter.Rules));
            var phases = new JsonObject { ["phase1"] = index == 1 ? "A traveler takes hold of the handle."
                : $"The traveler sings the chorus by the open door, holding key number {index}." };
            if (index == 1) phases["phase2"] = "The traveler turns the key and closes the door.";
            var shot = new { index, startSeconds = (index - 1) * 5, durationSeconds = 5, prompt = phases, lyricAnchors = Array.Empty<string>(),
                transition = "fresh", performerVisible = true, referenceIndices = Array.Empty<int>(), shotSize = "wide", cameraAngle = "eye_level" };
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new
                { globalStyle = "Golden bokeh in a dark blue courtyard.", shots = new[] { shot } }), Model));
        }
        Task<SongClipMontagePlan> Run() => SongClipMontagePlanning.EnsureCoreAsync(attempt, files.Root, Analysis,
            new string('b', 64), Generate, (_, _) => { }, default, englishPrompts: manual,
            acceptedPrefix: manual ? version.AcceptPrefix : null, direction: direction);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => Run());
        pause = false;
        var plan = await Run();
        Assert.Contains("At 2.500 seconds", plan.Shots[0].Prompt);
        Assert.Contains("listens quietly", plan.Shots[1].Prompt);
        Assert.Contains("closed door", plan.Shots[2].Prompt);
        Assert.HasCount(4, plan.ScoreChanges!);
        Assert.AreEqual(2, plan.ScoreChanges!.Select(c => c.Group).Distinct().Count());
        var cached = await Run();
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, calls);
        Assert.AreEqual(SongClipMontageProtocol.Hash(plan.ScoreChanges), SongClipMontageProtocol.Hash(cached.ScoreChanges));
        if (manual)
        {
            Assert.HasCount(4, version.ScoreChanges);
            Assert.IsNull(version.BasePlan!.ScoreChanges);
        }
    }

    [TestMethod]
    public void AmbiguityIsReportedAndAnIntentionalChangeIsAllowed()
    {
        var slot = Analysis.Slots[1];
        var context = SongClipScoreMemory.For(BoardData, slot);
        var plan = new SongClipMontagePlan { Shots = [new(2, 5, 5, "The traveler approaches another open door.",
            [], "fresh", true, [], "wide", "eye_level")] };
        var review = SongClipScoreReview.Apply(plan, context, Input(""), slot);
        Assert.AreEqual(plan.Shots[0].Prompt, review.Shots[0].Prompt);
        Assert.IsFalse(review.ScoreChanges!.Single().Corrected());
        var next = context with { Phases = [context.Phases[0] with { Changes = [new("door", "state", "open")] }] };
        Assert.IsNull(SongClipScoreReview.Apply(plan, next, Input(""), slot).ScoreChanges);
    }

    [TestMethod]
    public void RewrittenSceneReplacesOldFactsAndKeepsTheOriginalAlphabet()
    {
        var writer = SongClipScoreWriter.For(BoardData, Analysis.Slots[1],
            [new(1, 0, 5, "Instead of closing the door, the traveler leaves it ajar.", [], "fresh", true, [], "wide", "profile")]);
        var body = writer.Input("{\"songTitle\":\"Песня о ключе\"}");
        Assert.Contains("Песня о ключе", body);
        Assert.Contains("leaves it ajar", body);
        Assert.IsNull(writer.Score.Prior);
        Assert.IsEmpty(writer.Score.State);
    }

    [TestMethod]
    public void DistantPerformerInRetryStartsAFreshShotAfterAnEmptyLandscape()
    {
        var card = new SongClipDirectionCard { EntityId = Guid.NewGuid().ToString("N"), Views = 1, Subjects = 1 };
        var attempt = Input("") with { Reference = "artist.png", References = [new("artist.png", "performer", "A singer wearing a blue jacket.") { Direction = card }] };
        var previous = new SongClipMontageShot(2, 5, 5, "A still lake at dawn.", [], "fresh", false, [], "wide", "eye_level");
        var end = new SongClipMontageShot(3, 10, 5, "Beyond the lake <Subject 1> is barely visible by the cabin.",
            [], "continue", false, [1], "wide", "eye_level");
        var raw = JsonSerializer.Serialize(new { globalStyle = "Golden sunlight through the trees.", shots = new[] { end } });
        SongClipMontagePlan Parse(bool repair, bool scored) =>
            SongClipMontageProtocol.Parse(raw, attempt, Analysis, [Analysis.Slots[2]], Model, [new(1, "performer", "A singer wearing a blue jacket.")],
                previous, supplyTimedAnchors: true, repairingReply: repair, scoreReview: scored);
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(false, true));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(true, false));
        var accepted = Parse(true, true).Shots.Single();
        Assert.AreEqual("fresh", accepted.Transition);
        Assert.IsTrue(accepted.PerformerVisible);
        CollectionAssert.AreEqual(new[] { 1 }, accepted.ReferenceIndices);
        Assert.AreEqual(end.Prompt, accepted.Prompt);
    }

    [TestMethod]
    public void VisibilityRepairRequiresAnExplicitSightingAndTheMatchingPerformerPhoto()
    {
        var roles = new SongClipReferenceRole[] { new(1, "performer", "A singer."), new(2, "object", "A piano.") };
        var shot = new SongClipMontageShot(3, 10, 5, "Far away, <Subject 1> appears only as a tiny, barely visible figure in a field.",
            [], "continue", false, [1], "wide", "eye_level");
        var resolved = SongClipScoreReview.ResolveVisibility(shot, roles);
        Assert.IsTrue(resolved.PerformerVisible);
        Assert.AreEqual(shot.Prompt, resolved.Prompt);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipMontageProtocol.ValidateEditedShot(shot, roles));
        SongClipMontageProtocol.ValidateEditedShot(resolved, roles);
        foreach (var other in new[] {
            shot with { ReferenceIndices = [] }, shot with { ReferenceIndices = [2] },
            shot with { Prompt = "The empty shoes of <Subject 1> stand by the road." },
            shot with { Prompt = "<Subject 1> is not visible in this shot." },
            shot with { Prompt = "<Subject 1> is visible only in an old photo." },
            shot with { Prompt = "In the background <Subject 1.1> appears as a distant figure." },
            shot with { Prompt = "A voice-over of <Subject 1> accompanies the sunrise." } })
            Assert.AreSame(other, SongClipScoreReview.ResolveVisibility(other, roles));
    }

    [TestMethod]
    public void LocalVocalCuesMustBeKnownAndOrderedWithinTheirPhase()
    {
        var slot = new SongClipMontageSlot(3, 289 / 24d, 359 / 24d);
        var vocals = SongClipVocalDirection.For(new("", [], [new(12.4, "line") { EndSeconds = 14.68 }], []), slot);
        var writer = SongClipScoreWriter.For(BoardData, slot);
        string Reply(string cue) => JsonSerializer.Serialize(new { shots = new[] { new { index = 3, prompt = new
            { phase1 = $"The traveler looks up. {cue}the camera follows his eyes." } } } });
        const string entry = "At 0.358 seconds into this shot, ";
        const string exit = "At 2.638 seconds into this shot, ";
        Assert.Contains(entry, writer.Assemble(Reply(entry), vocals: vocals));
        Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(Reply(entry)));
        foreach (var invalid in new[] { "At 0.359 seconds into this shot, ", exit + entry, entry + entry, entry + "ref1 " })
            Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(Reply(invalid), vocals: vocals));
        var split = SongClipScoreWriter.For(BoardData, Analysis.Slots[0]);
        string Edit(string first, string second) => JsonSerializer.Serialize(new { index = 1, prompt = new
            { phase1 = first + "The traveler approaches the door.", phase2 = second + "The traveler turns the key." } });
        Assert.ThrowsExactly<InvalidDataException>(() => split.Assemble(Edit(exit, ""), true, vocals));
        Assert.ThrowsExactly<InvalidDataException>(() => split.Assemble(Edit("", entry), true, vocals));
        const string boundary = "At 2.500 seconds into this shot, ";
        var merged = split.Assemble(Edit(entry, boundary + "He turns. " + exit), true, vocals);
        Assert.AreEqual(2, merged.Split(boundary).Length);
        Assert.Contains(exit, merged);
    }

    [TestMethod]
    public void ContextDoesNotTeachTheWriterToCopyPhaseOffsets()
    {
        const string prompt = "At 2.500 seconds into this shot, the traveler turns the key.";
        var shot = new { prompt };
        var body = JsonSerializer.Serialize(new { target = shot, context = new[] { shot },
            acceptedPreviousShots = new[] { shot }, brief = prompt });
        var writer = SongClipScoreWriter.For(BoardData, Analysis.Slots[1],
            [new(1, 0, 5, prompt, [], "fresh", true, [], "wide", "profile")]);
        var sent = JsonNode.Parse(writer.Input(body))!;
        Assert.AreEqual(prompt, sent["brief"]!.GetValue<string>());
        const string sequence = "Then, the traveler turns the key.";
        Assert.AreEqual(sequence, sent["target"]!["prompt"]!.GetValue<string>());
        foreach (var key in new[] { "context", "acceptedPreviousShots", "revisedScenes" })
            Assert.AreEqual(sequence, sent[key]![0]!["prompt"]!.GetValue<string>());
    }

    [TestMethod]
    public void EditedSceneRequiresEveryPhaseAndUsesLocalFrameTime()
    {
        var score = SongClipScoreMemory.For(BoardData, new(1, 0, 5));
        var writer = new SongClipScoreWriter(score);
        var answer = new JsonObject { ["index"] = 1, ["prompt"] = new JsonObject { ["phase1"] = "The hand reaches the lock." } };
        Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(answer.ToJsonString(), true));
        answer["prompt"]!["phase2"] = "The key turns at 1.0 seconds.";
        Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(answer.ToJsonString(), true));
        answer["prompt"]!["phase2"] = "The hand turns the key.";
        var prompt = JsonNode.Parse(writer.Assemble(answer.ToJsonString(), true))!["prompt"]!.GetValue<string>();
        Assert.AreEqual("The hand reaches the lock. At 2.500 seconds into this shot, The hand turns the key.", prompt);
    }
}
