using System.IO;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontagePlanTests
{
    [TestMethod]
    [DataRow(true, "[re:LOPATA]\n")]
    [DataRow(false, "")]
    public async Task UntimedChineseLyricsAllowUnanchoredShotsAndResumeAtTheNextBatch(bool screenwriter, string timings)
    {
        using var fixture = new Fixture(40, references: true);
        var attempt = fixture.Attempt with
        {
            Lyrics = "小猫修好旧钟\n窗边亮起晨光", Timings = timings,
            Settings = new() { Motion = new() { Mode = SongClipDeno.Mode }, Deno = new(1920, 1080) }
        };
        var requested = new List<int>();
        Task<SongClipMontagePlan> Run(bool pause) => SongClipMontagePlanning.EnsureCoreAsync(
            attempt, fixture.Job, fixture.Analysis, new string('a', 64), (system, body, _, _) =>
            {
                var input = JsonNode.Parse(body)!;
                if (input["slots"] is null) return Task.FromResult(ReferenceReply());
                if (pause && First(body) == 7) throw new OperationCanceledException();
                requested.Add(First(body));
                Assert.Contains("optional thematic links", system);
                Assert.AreEqual("窗边亮起晨光", input["lyricsLines"]![1]!.GetValue<string>());
                Assert.AreEqual(0, input["knownTimingCues"]!.AsArray().Count);
                var answer = Reply(body, references: true);
                var json = JsonNode.Parse(answer.Text)!;
                foreach (var shot in json["shots"]!.AsArray())
                {
                    if (shot!["index"]!.GetValue<int>() == 2) continue;
                    shot["lyricAnchors"] = new JsonArray();
                }
                return Task.FromResult(answer with { Text = json.ToJsonString() });
            }, (_, _) => { }, CancellationToken.None, englishPrompts: screenwriter);

        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => Run(pause: true));
        Assert.IsTrue(File.Exists(fixture.Progress));
        var plan = await Run(pause: false);
        CollectionAssert.AreEqual(new[] { 1, 7 }, requested.ToArray());
        Assert.HasCount(8, plan.Shots);
        Assert.AreEqual("小猫修好旧钟", plan.Shots[1].LyricAnchors.Single());
        Assert.IsTrue(plan.Shots.Where(s => s.Index != 2).All(s => s.LyricAnchors.Length == 0));
        CollectionAssert.AreEqual(new[] { 1, 2 }, plan.Shots[6].ReferenceIndices);
        _ = SongClipMontageProtocol.Validate(plan, attempt, fixture.Analysis, englishPrompts: screenwriter);
    }

    [TestMethod]
    public void UntimedAnchorsMustStillBeArraysOfDistinctOriginalLines()
    {
        using var fixture = new Fixture(10);
        var attempt = fixture.Attempt with { Lyrics = "月光照着小猫", Timings = "[re:LOPATA]" };
        var json = JsonNode.Parse(Reply(Body(attempt, fixture.Analysis)).Text)!;
        var shot = json["shots"]![0]!;
        foreach (var invalid in new JsonArray?[] { null, new("无关的句子"), new("月光照着小猫", "月光照着小猫") })
        {
            shot["lyricAnchors"] = invalid;
            Assert.ThrowsExactly<InvalidDataException>(() => SongClipMontageProtocol.Parse(json.ToJsonString(),
                attempt, fixture.Analysis, fixture.Analysis.Slots, Assistant, null, supplyTimedAnchors: true));
        }
    }

    [TestMethod]
    public void TimedChineseLineIsRestoredInDraftAndRequiredInSavedShot()
    {
        using var fixture = new Fixture(10);
        var attempt = fixture.Attempt with { Lyrics = "窗边亮起晨光", Timings = "[00:06.50]窗边亮起晨光" };
        var json = JsonNode.Parse(Reply(Body(attempt, fixture.Analysis)).Text)!;
        json["shots"]![1]!["lyricAnchors"] = new JsonArray();
        var plan = SongClipMontageProtocol.Parse(json.ToJsonString(), attempt, fixture.Analysis,
            fixture.Analysis.Slots, Assistant, null, supplyTimedAnchors: true);
        Assert.HasCount(0, plan.Shots[0].LyricAnchors);
        Assert.AreEqual("窗边亮起晨光", plan.Shots[1].LyricAnchors.Single());
        plan.Shots[1] = plan.Shots[1] with { LyricAnchors = [] };
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipMontageProtocol.Validate(plan, attempt, fixture.Analysis));
    }
}
