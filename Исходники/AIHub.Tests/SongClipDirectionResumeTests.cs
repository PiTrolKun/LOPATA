using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipDirectionResumeTests
{
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(true, false, true)]
    public async Task OnlyValidFinalBatchCanReachTheCheckpoint(bool manual, bool repeated, bool loadBadEnding)
    {
        using var files = new VideoPreparationTests.TestFiles();
        const string role = "The guitarist performs the song under the circus lights.";
        const string story = "A curtain opens slowly and the guitarist steps into the arena.";
        var model = new OutputModelUse("writer", "Writer", "1", "storyboard");
        var actor = SongClipDirectionReference.Create("guitarist.png", role, new() { Role = "leadVocal" });
        var attempt = new SongClipAttempt("", "", "song.wav", repeated ? "" : actor.File, "Circus", "The curtain opens", "",
            SongClipProject.DefaultDenoSettings(), files.Root, 1)
        {
            Model = H3MusicRunner.ModelId, PlanningVersion = 1, NewDirection = true,
            References = repeated ? [] : [actor]
        };
        var analysis = new SongClipMontageAnalysis
        {
            AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = 35,
            Slots = Enumerable.Range(1, 7).Select(i => new SongClipMontageSlot(i, (i - 1) * 5, i * 5)).ToArray()
        };
        var board = new Board.Prepared(analysis, model, analysis.Slots.Select(s =>
            new Board.Entry((s.Index - 1) * 120, s.Index, new("carry", "present", "live action", 5, story))).ToArray());
        var direction = new SongClipDirectionProduction(
            new("source", story, story, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "test"), board);
        var progress = files.File("montage-plan-progress.json");
        var requests = new List<int>();
        var shown = new List<int>();
        var corrected = false;
        var repairRequested = false;
        SongClipMontageShot Shot(int index)
        {
            var ending = corrected && index == 7;
            var visible = ending && !repeated;
            var prompt = visible ? "<Subject 1> steps into the spotlight with a guitar."
                : ending ? "The red curtain closes over the dark arena."
                : $"The camera follows the curtain opening over row {(repeated ? 1 : index)}.";
            return new(index, (index - 1) * 5, 5, prompt, [], "fresh", visible, visible ? [1] : [], "wide", "eye_level");
        }

        Task<VideoStructuredAnswer> Generate(string system, string body, object _, CancellationToken token)
        {
            using var input = JsonDocument.Parse(body);
            if (!input.RootElement.TryGetProperty("slots", out var slots))
                return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new
                {
                    references = new[] { new SongClipReferenceRole(1, "performer", role) }
                }), model));
            var shots = slots.EnumerateArray().Select(s => Shot(s.GetProperty("index").GetInt32())).ToArray();
            requests.Add(shots[0].Index);
            repairRequested |= system.Contains(repeated ? "prompts are identical" : "performer has not appeared");
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new
            {
                globalStyle = "Deep red light and a soft glow on the velvet curtain.", shots
            }), model));
        }
        Task<SongClipMontagePlan> Run() => SongClipMontagePlanning.EnsureCoreAsync(attempt, files.Root, analysis,
            new string('a', 64), Generate, (_, _) => { }, default, englishPrompts: manual,
            acceptedPrefix: manual ? plan => shown.Add(plan.Shots.Length) : null, direction: direction);

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Run());
        Assert.IsTrue(repairRequested);
        Assert.IsFalse(shown.Contains(7));
        var checkpoint = JsonNode.Parse(File.ReadAllText(progress))!.AsObject();
        var batches = checkpoint["Batches"]!.Deserialize<SongClipMontagePlan[]>()!;
        var prefix = batches.SelectMany(batch => batch.Shots).Select(shot => shot.Prompt).ToArray();
        Assert.AreEqual(6, prefix.Length);
        if (loadBadEnding)
        {
            // Recreate a pre-fix, fully bound but unusable checkpoint.
            batches = [.. batches, batches[^1] with { Shots = [Shot(7)] }];
            checkpoint["Batches"] = JsonSerializer.SerializeToNode(batches);
            checkpoint["BatchesSha256"] = SongClipMontageProtocol.Hash(batches);
            SongClipStore.Atomic(progress, checkpoint);
        }
        requests.Clear();
        shown.Clear();
        corrected = true;
        if (manual && loadBadEnding)
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Run());
            Assert.AreEqual(0, shown.Count);
            Assert.AreEqual(0, requests.Count);
            return;
        }
        var result = await Run();
        CollectionAssert.AreEqual(new[] { 7 }, requests.ToArray());
        CollectionAssert.AreEqual(prefix, result.Shots.Take(6).Select(shot => shot.Prompt).ToArray());
        Assert.AreEqual(Shot(7).Prompt, result.Shots[^1].Prompt);
        if (manual) CollectionAssert.AreEqual(new[] { 6, 7 }, shown.ToArray());
        requests.Clear();
        await Run();
        Assert.AreEqual(0, requests.Count);
    }
}
