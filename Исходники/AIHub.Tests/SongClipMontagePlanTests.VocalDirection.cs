using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

public sealed partial class SongClipMontagePlanTests
{
    [TestMethod]
    public void InstrumentalDraftPreservesSilentActingAndSubjects()
    {
        var silent = SongClipVocalDirection.For(new("", [], [new(19.6, "line") { EndSeconds = 22.04 }], []), new(1, 0, 4.7));
        const string quiet = "A singer plays guitar without singing. <Subject 1> does not sing. Singing birds pass by.";
        Assert.AreEqual(quiet, silent.CheckDraft(1, quiet, retry: false));
        const string conflict = "The bard <Subject 1> stands in a valley, singing directly to camera, her mouth clearly visible.";
        Assert.AreEqual("The bard <Subject 1> stands in a valley, looking directly to camera, her eyes clearly visible.",
            silent.CheckDraft(1, conflict, retry: true));
        Assert.AreEqual("The bard listens quietly in close framing, camera drifting toward her eyes.",
            silent.CheckDraft(3, "The bard performs the verse in close framing, camera drifting toward her lips.", retry: true));
    }

    [TestMethod]
    public void AnUnmarkedOrFullySungShotDoesNotGainMouthCommandsAtRender()
    {
        var shot = new SongClipMontageShot(1, 0, 5, "A singer turns to the light.", [], "fresh", true, [], "medium", "eye_level");
        SongClipLyricSource unmarked = new("", ["line"], [], []);
        Assert.AreSame(shot, SongClipVocalDirection.ForRender(unmarked, shot));
        var singing = unmarked with { Timings = [new(0, "line") { EndSeconds = 5 }] };
        Assert.AreSame(shot, SongClipVocalDirection.ForRender(singing, shot));
        var cutaway = shot with { PerformerVisible = false, StartSeconds = 10, Prompt = "A river in the moonlight." };
        Assert.AreSame(cutaway, SongClipVocalDirection.ForRender(singing, cutaway));
    }

    [TestMethod]
    public async Task DenoWriterUnderstandsInstrumentalBeforeWritingAndRepairsContradiction()
    {
        using var fixture = new Fixture(15, references: true);
        var attempt = fixture.Attempt with
        {
            Settings = new() { Motion = new() { Mode = SongClipDeno.Mode }, Deno = new(1920, 1080) { LipSync = SongClipLipSync.Gentle } },
            ConfirmedTiming = [new("A held note", 6.25, 11, "matched")]
        };
        var calls = 0;
        var plan = await fixture.Run((system, body, _, _) =>
        {
            var slots = JsonNode.Parse(body)!["slots"];
            if (slots is null) return Task.FromResult(ReferenceReply());
            Assert.Contains("performer can be silent", system);
            Assert.Contains("Instrumental throughout", slots[0]!["vocalDirection"]!.ToString());
            Assert.Contains("1.25-5s", slots[1]!["vocalDirection"]!.ToString());
            Assert.Contains("0-1s", slots[2]!["vocalDirection"]!.ToString());
            Assert.AreEqual(0, slots[2]!["lyricAnchors"]!.AsArray().Count);
            if (++calls == 2) Assert.Contains("Shot 1 is instrumental", system);
            var reply = Reply(body, references: true);
            var json = JsonNode.Parse(reply.Text)!;
            json["shots"]![0]!["prompt"] = calls == 1
                ? "<Subject 1> sings directly to camera in the warm workshop."
                : "<Subject 1> watches the window in silence, lips gently closed.";
            return Task.FromResult(reply with { Text = json.ToJsonString() });
        }, attempt: attempt);
        Assert.AreEqual(2, calls);
        Assert.IsTrue(plan.Shots[0].PerformerVisible);
        Assert.Contains("lips gently closed", plan.Shots[0].Prompt);
        Assert.IsFalse(plan.Shots[1].PerformerVisible);
    }

    [TestMethod]
    public void VocalWindowsIncludeWordlessEventsAndContinuationButNeverInferAnEndFromLrc()
    {
        SongClipLyricSource source = new("", [], [
            new(4, "line") { EndSeconds = 6 },
            new(7.5, "ah") { EndSeconds = 9, IsVocalEvent = true },
            new(9, "held") { EndSeconds = 10 }
        ], []);
        Assert.IsTrue(SongClipVocalDirection.For(source, new(1, 0, 4)).Instrumental);
        Assert.Contains("Vocal throughout", SongClipVocalDirection.For(source, new(2, 4, 6)).Instruction);
        Assert.Contains("0-1s, 2.5-5s", SongClipVocalDirection.For(source, new(2, 5, 10)).Instruction);
        Assert.IsTrue(SongClipVocalDirection.For(source, new(3, 10, 15)).Instrumental);
        Assert.IsTrue(SongClipVocalDirection.For(source, new(3, 6, 7.5)).Instrumental);
        var lrc = source with { Timings = [new(5, "line")] };
        Assert.IsTrue(SongClipVocalDirection.For(lrc, new(1, 0, 5)).Instrumental);
        Assert.Contains("at 1.25s", SongClipVocalDirection.For(lrc, new(2, 3.75, 7)).Instruction);
        Assert.IsFalse(SongClipVocalDirection.For(lrc, new(3, 10, 15)).Instrumental);
        Assert.IsFalse(SongClipVocalDirection.For(lrc with { Timings = [] }, new(1, 0, 4)).Instrumental);
    }

    [TestMethod]
    public void MovedCutRecomputesTheVocalWindowWithoutInventingANewLyricAnchor()
    {
        using var fixture = new Fixture(10);
        var plain = fixture.Attempt with { Timings = "[00:05.00]First line" };
        Assert.DoesNotContain("vocalDirection", Body(plain, fixture.Analysis));
        var attempt = plain with
        {
            Settings = new() { Motion = new() { Mode = SongClipDeno.Mode }, Deno = new(1920, 1080) },
            ConfirmedTiming = [new("First line", 5, 6, "matched"), new("ah", 7, 8, "vocal-event")]
        };
        var input = JsonNode.Parse(Body(attempt, fixture.Analysis))!;
        Assert.Contains("Instrumental throughout", input["slots"]![0]!["vocalDirection"]!.ToString());
        var revised = fixture.Analysis with { Slots = [new(1, 0, 5.5), new(2, 5.5, 10)] };
        var second = JsonNode.Parse(SongClipMontageProtocol.Input(attempt, revised, [revised.Slots[1]], null, [], "", null))!["slots"]![0]!;
        Assert.Contains("0-0.5s, 1.5-2.5s", second["vocalDirection"]!.ToString());
        Assert.DoesNotContain("First line", second["lyricAnchors"]!.ToString());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task NewWorkerFollowsFinalCutWithoutChangingApprovedTextOrResumedJobs(bool legacy)
    {
        using var fixture = new Fixture(15, references: true);
        var plan = SongClipMontageProtocol.Parse(Reply(Body(fixture.Attempt, fixture.Analysis), references: true).Text,
            fixture.Attempt, fixture.Analysis, fixture.Analysis.Slots, Assistant, Roles());
        const string opening = "<Subject 1> performs the verse in tight framing, her mouth clearly visible.";
        plan.Shots[0] = plan.Shots[0] with { Prompt = opening };
        SongClipLyricSource source = new("", [], [new(11.25, "phrase") { EndSeconds = 13 }], []);
        static JsonObject Payload() => new() { ["deno"] = new JsonObject { ["lipSync"] = "gentle" } };
        var path = Path.Combine(fixture.Job, "request.json");
        if (legacy)
        {
            var original = Payload();
            original["montagePlan"] = JsonSerializer.SerializeToNode(plan);
            SongClipStore.Atomic(path, original);
        }
        Task<SongClipMontagePlan> Run() => H3MontageRunner.PrepareWorkerRequestAsync(fixture.Job, Payload(),
            plan, fixture.Analysis, false, false, default, source);
        var result = await Run();
        Assert.AreEqual(opening, plan.Shots[0].Prompt);
        Assert.AreEqual(plan.Shots[1], result.Shots[1]);
        if (legacy) Assert.AreEqual(opening, result.Shots[0].Prompt);
        else
        {
            Assert.Contains("lips gently closed", result.Shots[0].Prompt);
            Assert.Contains("<Subject 1>", result.Shots[0].Prompt);
            Assert.DoesNotContain("performs the verse", result.Shots[0].Prompt);
            Assert.AreEqual(plan.Shots[2].Prompt, result.Shots[2].Prompt);
            Assert.DoesNotContain("1.25-3s", result.Shots[2].Prompt);
        }
        var saved = await File.ReadAllTextAsync(path);
        Assert.AreEqual(result.Shots[0].Prompt, (await Run()).Shots[0].Prompt);
        Assert.AreEqual(saved, await File.ReadAllTextAsync(path));
    }
}
