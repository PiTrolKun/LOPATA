using System.IO;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipScoreRenderTests
{
    [TestMethod]
    public async Task FinalCutOverridesOldOutfitAndDoesNotInventAFaceOrASecondActor()
    {
        var lead = SongClipDirectionReference.Create("attachments/a.png", "Lead singer, red jacket.",
            new() { Role = "leadVocal", Traits = new(new Dictionary<string, string>
                { ["face"] = "strict", ["hair"] = "strict", ["clothing"] = "strict" }) });
        var attempt = new SongClipAttempt("a", "p", "song.wav", lead.File, "Song", "", "",
            SongClipProject.DefaultDenoSettings(), "", 1) { NewDirection = true, References = [lead] };
        var cut = new SongClipMontageAnalysis
        {
            DurationSeconds = 12, Slots = [new(1, 0, 4), new(2, 4, 8), new(3, 8, 12)]
        };
        var board = new Board.Prepared(cut, new("w", "writer", "1", "storyboard"), [
            new(0, 1, new("start", "present", "live", 4, "Switch jackets.")
                { Result = "A different jacket.", Changes = [new("ref1", "clothing", "blue")] }),
            new(96, 2, new("carry", "present", "live", 4, "Wait.") { Result = "Ready." })]);
        const string edited = "Seen from behind, <Subject 1> walks away wearing a green jacket.";
        var plan = new SongClipMontagePlan
        {
            ReferenceRoles = [new(1, lead.Kind, lead.Description)], Shots = [
                new(1, 0, 4, "The singer puts on a jacket.", [], "fresh", true, [1], "wide", "profile"),
                new(2, 4, 4, edited, [], "match", true, [1], "medium", "profile"),
                new(3, 8, 4, "A voice off screen as the road recedes.", [], "fresh", false, [], "wide", "eye_level")]
        };
        var checkpoint = plan with { ScoreChanges = [new(2, "reason", plan.Shots[1] with { Prompt = "Old text" },
            plan.Shots[1], "prior evidence", "group")] };
        JsonObject Request() => new() { ["newDirection"] = true, ["deno"] = new JsonObject { ["lipSync"] = "strict" } };
        var request = Request();
        var render = H3MontageRunner.PrepareRender(request, attempt, checkpoint, board, cut);
        Assert.IsNull(render.ScoreChanges);
        Assert.HasCount(1, checkpoint.ScoreChanges!);
        var rows = request["scoreRender"]!["shots"]!.AsArray();
        var hints = rows[1]!["hints"]!.GetValue<string>();
        StringAssert.Contains(hints, "hair");
        Assert.IsFalse(hints.Contains("face") || hints.Contains("outfit") || hints.Contains("blue"));
        Assert.AreEqual("soundtrack", rows[1]!["voice"]!.GetValue<string>());
        Assert.AreEqual("", rows[2]!["hints"]!.GetValue<string>());
        Assert.IsTrue(SongClipDirectionReference.H3(attempt, plan.Shots[1]).Contains("outfit"));

        using var files = new VideoPreparationTests.TestFiles();
        var timing = new SongClipLyricSource("", [], [new(9, "test") { EndSeconds = 10 }], []);
        var first = await H3MontageRunner.PrepareWorkerRequestAsync(files.Root, request, render, cut, false, false, default, timing);
        Assert.AreEqual(edited, first.Shots[1].Prompt);
        Assert.IsFalse(request.ContainsKey("vocalDirectionVersion"));
        var saved = File.ReadAllText(Path.Combine(files.Root, "request.json"));
        Assert.IsFalse(saved.Contains("scoreChanges") || saved.Contains("Old text"));
        File.WriteAllText(files.File("montage-state.json"), "{}");
        var retry = Request();
        var resumed = H3MontageRunner.PrepareRender(retry, attempt, plan, board, cut);
        await H3MontageRunner.PrepareWorkerRequestAsync(files.Root, retry, resumed, cut, false, false, default, timing);
        Assert.AreEqual(saved, File.ReadAllText(Path.Combine(files.Root, "request.json")));
        var wrong = plan with { Shots = [plan.Shots[0], plan.Shots[1], plan.Shots[2] with { Transition = "continue" }] };
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipScoreRender.Build(attempt, wrong, board, cut));
    }

    [TestMethod]
    public void ScoreVocalCueDoesNotPrescribeEyesAndLips()
    {
        var cue = SongClipVocalDirection.For(new("", [], [new(6, "line") { EndSeconds = 8 }], []), new(1, 0, 4));
        Assert.IsTrue(cue.Instrumental);
        Assert.IsFalse(cue.ScoreInstruction.Contains("lips") || cue.ScoreInstruction.Contains("eyes"));
        Assert.AreEqual("Seen from behind, the singer listens quietly.",
            cue.CheckScoreDraft(1, "Seen from behind, the singer sings the chorus.", true));
        foreach (var phrase in new[] { "The singer does not sing.", "A bird sings.", "A voice sings off-screen.",
                     "A sign reads “She sings the chorus.”", "A singing bird flies by.", "If he sings, she waves." })
            Assert.AreEqual(phrase, cue.CheckScoreDraft(1, phrase, true));
    }
}
