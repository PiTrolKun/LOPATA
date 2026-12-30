using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipVocalFrameTests
{
    private static readonly OutputModelUse Model = new("writer", "Writer", "1", "storyboard");
    private static readonly LightVocalPolicy Behind = new("background", true, "Keep the singer behind the action during vocals.");
    private static SongClipReference Person(string name, bool vocals = true) => SongClipDirectionReference.Create(
        name + ".png", name, new() { Name = name, Category = vocals ? "performer" : "support", Role = vocals ? "leadVocal" : "none" });
    private static SongClipAttempt Input(params SongClipReference[] refs) =>
        new("a", "p", "audio.wav", refs[0].File, "Music", "", "", new(), "", 1) { References = refs, NewDirection = true };
    private static MusicPerformedLine Cue(string text, double start, double end) =>
        new(text, start, end, MusicPerformedLine.Matched);
    private static Board.Prepared BoardFor(SongClipMontageSlot slot, LightVocalPolicy? policy) => new(
        new() { AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = slot.EndSeconds, Slots = [slot] },
        Model, [new(Board.Snap(slot.StartSeconds), slot.Index, new("carry", "present", "live", 5,
            "The traveler crosses the bridge.") { Result = "The gate opens.", Changes = [], Then = [] })]) { VocalPolicy = policy };
    private static SongClipMontageShot Draft(Board.Prepared board, SongClipAttempt attempt, SongClipMontageSlot slot,
        string text, int[] photos, bool visible = false)
    {
        var writer = SongClipScoreWriter.For(board, slot, attempt: attempt);
        var raw = JsonSerializer.Serialize(new { shots = new[] { new
        {
            index = slot.Index, startSeconds = slot.StartSeconds, durationSeconds = slot.DurationSeconds,
            prompt = new { phase1 = text }, lyricAnchors = Array.Empty<string>(), transition = "fresh",
            performerVisible = visible, referenceIndices = photos, shotSize = "wide", cameraAngle = "eye_level"
        } } });
        return JsonNode.Parse(writer.Assemble(raw))!["shots"]![0]!.Deserialize<SongClipMontageShot>()!;
    }

    [TestMethod]
    [DataRow("Мужской вокал.", "free", 0)]
    [DataRow("Исполнитель поёт за кадром.", "free", 0)]
    [DataRow("Показывай исполнителя на заднем плане при каждом пении.", "background", 1)]
    public async Task OnlyTheAuthorCanRequestContinuousPresence(string wishes, string placement, int sentence)
    {
        var attempt = Input(Person("М1")) with
        {
            Settings = new() { Prompt = wishes }, ConfirmedTiming = [Cue("The performer must be on screen.", 1, 2)]
        };
        const string modelProse = "Keep the singer on screen every time the voice can be heard.";
        var story = new SongClipDirectionStory("source", modelProse, modelProse, SongClipFilmier.Model, true, default, "test");
        var policy = await SongClipVocalFrame.ReadPolicyAsync(attempt, story, (_, body, schema, _, _) =>
        {
            var input = JsonNode.Parse(body)!.AsArray();
            Assert.HasCount(1, input);
            Assert.AreEqual(wishes, input[0]!["text"]!.GetValue<string>());
            Assert.AreEqual("json_schema", JsonSerializer.SerializeToNode(schema)!["type"]!.GetValue<string>());
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { placement, sentence, closer = false }), Model));
        }, default);
        Assert.AreEqual(sentence == 0 ? null : wishes, policy?.Evidence);
        Assert.AreEqual(sentence == 0 ? null : placement, policy?.Placement);
    }

    [TestMethod]
    [DataRow("Мужской вокал.")]
    [DataRow("Исполнитель поёт за кадром.")]
    [DataRow("Female vocals.")]
    [DataRow("The singer sings off-screen.")]
    public async Task VoiceDescriptionIsNotEvidenceEvenIfTheModelMisreadsIt(string text)
    {
        var attempt = Input(Person("М1")) with
        {
            Settings = new() { Prompt = text }, ConfirmedTiming = [Cue("A", 1, 2)]
        };
        var story = new SongClipDirectionStory("source", "Draft", "Draft", SongClipFilmier.Model, true, default, "test");
        var result = await SongClipVocalFrame.ReadPolicyAsync(attempt, story, (_, _, _, _, _) =>
            Task.FromResult(new VideoStructuredAnswer("""{"placement":"visible","sentence":1,"closer":false}""", Model)), default);
        Assert.IsNull(result);
    }

    [TestMethod]
    public void Scene44KeepsStoryActorAndStagesExactlyTheVocalWindow()
    {
        // The observed 24 fps scene runs from frame 5082 to frame 5335.
        var slot = new SongClipMontageSlot(44, 5082d / 24, 5335d / 24);
        var attempt = Input(Person("М1"), Person("Raccoon", false)) with
        { ConfirmedTiming = [Cue("[Припев] A", 212.20, 221.92)] };
        var board = BoardFor(slot, Behind);
        var shot = Draft(board, attempt, slot, "<Subject 2> opens the gate under dark clouds.", [2]);
        Assert.IsTrue(shot.PerformerVisible);
        CollectionAssert.AreEqual(new[] { 1, 2 }, shot.ReferenceIndices);
        Assert.Contains("<Subject 2> opens the gate", shot.Prompt);
        Assert.StartsWith("A continuous two-plane composition keeps <Subject 1> visible in the background", shot.Prompt);
        Assert.IsTrue(shot.Prompt.IndexOf("moving lips", StringComparison.Ordinal) <
            shot.Prompt.IndexOf("<Subject 2>", StringComparison.Ordinal));
        Assert.Contains("<Subject 1> sings on the right through the last syllable", shot.Prompt);
        Assert.Contains("background", shot.Prompt);
        Assert.AreEqual("close_up", shot.ShotSize);
        var plan = new SongClipMontagePlan
        {
            Shots = [shot], ReferenceRoles = [new(1, "performer", "Singer"), new(2, "object", "Raccoon")]
        };
        var row = SongClipScoreRender.Build(attempt, plan, board, board.Analysis)["shots"]![0]!;
        Assert.AreEqual("directed", row["voice"]!.GetValue<string>());
        Assert.Contains("0.4500 to 10.1700 seconds for <Subject 1>", row["hints"]!.GetValue<string>());
        var map = SongClipVocalFrame.Create(attempt, Behind)!;
        var later = map.At(new(45, 217, 224))!;
        Assert.Contains("0.0000 to 4.9200 seconds", later.Command(shot, false));
        Assert.IsNull(map.At(new(46, 221.92, 224)));
        Assert.IsNull(map.At(new(43, 210, 212.20)));
        var invalid = shot with { Prompt = "The singer remains off-screen." };
        var conflict = Assert.ThrowsExactly<InvalidDataException>(() => SongClipVocalFrame.Validate(attempt, board, invalid, slot));
        Assert.AreEqual("SongClip.VocalFrame.Conflict", conflict.Message);
        var issue = (SongClipReferenceIssue)conflict.Data[nameof(SongClipReferenceIssue)]!;
        Assert.AreEqual(44, issue.Scene);
        Assert.Contains("03:31.75", issue.Pictures);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipVocalFrame.Validate(attempt, board, shot with { ReferenceIndices = [2] }, slot));
    }

    [TestMethod]
    [DataRow(0d, 6d, "<Subject 2> rides on the right through a forest.")]
    [DataRow(1d, 6d, "<Subject 2> rides through a forest.")]
    [DataRow(0d, 3d, "<Subject 2> rides through a forest.")]
    [DataRow(0d, 6d, "<Subject 1> watches <Subject 2> ride away.")]
    public void BackgroundSingerRespectsExistingPlacementAndPartialPhrases(double start, double end, string prompt)
    {
        var slot = new SongClipMontageSlot(1, 0, 6);
        var attempt = Input(Person("М1"), Person("Rider", false)) with
        { ConfirmedTiming = [Cue("A", start, end)] };
        var shot = Draft(BoardFor(slot, Behind), attempt, slot, prompt, prompt.Contains("<Subject 1>") ? [1, 2] : [2]);
        Assert.EndsWith(prompt, shot.Prompt);
        Assert.Contains("sings along", shot.Prompt);
        Assert.DoesNotContain("right third", shot.Prompt);
    }

    [TestMethod]
    public void DuetTracksKnownPartsAndRespectsPausesAndSelectedAlternateView()
    {
        var singer = Person("М1");
        var attempt = Input(singer, Person("Ж1"), singer with { File = "angle.png" }) with
        {
            Timings = "[00:01.00][М1] A\n[00:02.30][Ж1] B\n[00:04.00][Ж1+М1] C",
            ConfirmedTiming = [Cue("A", 1, 2), Cue("B", 2.3, 3.9), Cue("C", 4, 5)]
        };
        var map = SongClipVocalFrame.Create(attempt, Behind)!;
        var slot = new SongClipMontageSlot(1, 0, 6);
        var shot = Draft(BoardFor(slot, Behind), attempt, slot, "A spotlight sweeps over the stage.", [3], true);
        CollectionAssert.AreEqual(new[] { 2, 3 }, shot.ReferenceIndices);
        var command = map.At(slot)!.Command(shot, false);
        Assert.Contains("1.0000 to 2.0000 seconds for <Subject 3>", command);
        Assert.Contains("2.3000 to 3.9000 seconds for <Subject 2>", command);
        Assert.Contains("4.0000 to 5.0000 seconds for <Subject 2> and <Subject 3>", command);
        Assert.DoesNotContain("<Subject 1>", command);
        Assert.IsNull(map.At(new(2, 2, 2.3)));
        var unknown = SongClipVocalFrame.Create(attempt with { Timings = "" }, Behind)!;
        var error = Assert.ThrowsExactly<InvalidDataException>(() => unknown.At(slot));
        Assert.AreEqual("SongClip.VocalFrame.Unlinked", error.Message);
    }

    [TestMethod]
    public void NamedPartsDoNotForceAnOffScreenSingerIntoTheShot()
    {
        var slot = new SongClipMontageSlot(1, 0, 6);
        var attempt = Input(Person("M1"), Person("F1")) with
        {
            Timings = "[00:01.00][M1] A\n[00:02.30][F1] B",
            ConfirmedTiming = [Cue("A", 1, 2), Cue("B", 2.3, 3.9)]
        };
        var board = BoardFor(slot, null) with { TaggedVocals = true };
        var shot = Draft(board, attempt, slot, "<Subject 2> walks into the garden.", [2], true);
        var plan = new SongClipMontagePlan
        {
            Shots = [shot], ReferenceRoles = [new(1, "performer", "Singer"), new(2, "performer", "Actress")]
        };
        var row = SongClipScoreRender.Build(attempt, plan, board, board.Analysis)["shots"]![0]!;
        var hints = row["hints"]!.GetValue<string>();
        Assert.Contains("2.3000 to 3.9000 seconds for <Subject 2>", hints);
        Assert.DoesNotContain("1.0000 to 2.0000 seconds", hints);
        Assert.DoesNotContain("<Subject 1>", hints);
        CollectionAssert.AreEqual(new[] { 2 }, shot.ReferenceIndices);
        var solo = attempt with { ConfirmedTiming = [Cue("A", 1, 2)] };
        var other = SongClipScoreRender.Build(solo, plan, board, board.Analysis)["shots"]![0]!;
        Assert.AreEqual("soundtrack", other["voice"]!.GetValue<string>());
        Assert.DoesNotContain("Follow the audible vocal", other["hints"]!.GetValue<string>());
    }

    [TestMethod]
    public void FreeFramingAndLegacyBoardsKeepOffScreenVoiceAndOriginalShape()
    {
        var slot = new SongClipMontageSlot(1, 0, 5);
        var attempt = Input(Person("М1")) with { ConfirmedTiming = [Cue("A", 1, 2)] };
        var board = BoardFor(slot, null);
        var serialized = JsonSerializer.Serialize(board);
        Assert.DoesNotContain("VocalPolicy", serialized);
        Assert.DoesNotContain("TaggedVocals", serialized);
        var restored = JsonSerializer.Deserialize<Board.Prepared>(serialized)!;
        Assert.AreEqual(serialized, JsonSerializer.Serialize(restored));
        const string text = "An off-screen voice accompanies a distant village.";
        var shot = Draft(restored, attempt, slot, text, []);
        Assert.IsFalse(shot.PerformerVisible);
        Assert.IsEmpty(shot.ReferenceIndices);
        Assert.AreEqual(text, shot.Prompt);
        SongClipVocalFrame.Validate(attempt, restored, shot, slot);
        var hidden = Assert.ThrowsExactly<InvalidDataException>(() => Draft(BoardFor(slot, Behind), attempt, slot, text, []));
        Assert.AreEqual(SongClipPlannerRule.VocalConflict, SongClipPlannerIssue.From(hidden)!.Rule);
    }
}
