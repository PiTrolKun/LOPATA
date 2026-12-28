using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipDirectionBoardTests
{
    private static readonly OutputModelUse Model = new("writer", "Writer", "1", "storyboard");
    private const string Story = "Гитарист поднимает занавес. Под ним виден крошечный цирк. Он кланяется кукле.";
    private const string Cards = "One guitarist in five views. Keep his outfit.";

    private static SongClipAttempt Attempt() => new("", "", "", "", "Title", "A song", "", SongClipProject.DefaultDenoSettings(), "", 1)
    {
        Model = H3MusicRunner.ModelId, PlanningVersion = 1, NewDirection = true
    };

    private static SongClipMontageAnalysis Analysis(double seconds)
    {
        int count = (int)Math.Ceiling(seconds / 4);
        return new()
        {
            AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
            DurationSeconds = seconds,
            BeatTimes = Enumerable.Range(0, (int)(seconds * 2)).Select(i => i * .5).ToArray(),
            Slots = Enumerable.Range(0, count).Select(i =>
                new SongClipMontageSlot(i + 1, i * 4, Math.Min(seconds, (i + 1) * 4))).ToArray()
        };
    }

    private static string[] Keys(string body)
    {
        using var request = JsonDocument.Parse(body);
        var data = request.RootElement;
        Assert.AreEqual(Story, data.GetProperty("story").GetString());
        Assert.AreEqual(Cards, data.GetProperty("referenceNotes").GetString());
        return data.GetProperty("slots").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToArray();
    }

    private static VideoStructuredAnswer Answer(string[] keys, int pace = 8, string? mediumChange = null)
    {
        var notes = keys.ToDictionary(key => key, key => new
        {
            link = "carry", plane = "present", medium = key == mediumChange ? "anime" : "live action",
            pace, moment = $"Action at {key}."
        });
        return new(JsonSerializer.Serialize(notes), Model);
    }

    [TestMethod]
    [DataRow(.001)]
    [DataRow(2.001)]
    [DataRow(14.83)]
    [DataRow(15d)]
    [DataRow(15.001)]
    [DataRow(24d)]
    [DataRow(160.888167)]
    [DataRow(514.013)]
    public async Task ArtistChoosesPaceButCannotDropFramesOrRepeatAnEvent(double duration)
    {
        var original = Analysis(duration);
        var before = JsonSerializer.Serialize(original);
        var result = await Board.CreateAsync(Attempt(), original, Story, Cards, (_, body, schema, reserve, _) =>
        {
            var keys = Keys(body);
            var expected = JsonSerializer.SerializeToElement(schema).GetProperty("json_schema")
                .GetProperty("schema").GetProperty("required").EnumerateArray().Select(p => p.GetString()).ToArray();
            CollectionAssert.AreEqual(keys, expected);
            Assert.IsGreaterThan(keys.Length * 40, reserve);
            return Task.FromResult(Answer(keys, 15));
        }, CancellationToken.None);
        Assert.AreEqual(before, JsonSerializer.Serialize(original));
        var stored = JsonSerializer.Deserialize<Board.Prepared>(JsonSerializer.Serialize(result))!;
        stored.Validate(original);
        Assert.AreEqual(Model, stored.Model);
        var slots = stored.Analysis.Slots;
        Assert.AreEqual(duration, slots[^1].EndSeconds);
        Assert.IsTrue(slots.All(s => s.DurationSeconds <= 15 + .000001));
        Assert.AreEqual((int)Math.Ceiling(duration * 24 - 1e-7),
            slots.Sum(s => (int)Math.Ceiling(s.DurationSeconds * 24 - 1e-7)));
        var emitted = new List<string>();
        foreach (var group in slots.Chunk(6))
        {
            using var hints = JsonDocument.Parse(stored.Hints(group));
            emitted.AddRange(hints.RootElement.EnumerateArray()
                .SelectMany(row => row.GetProperty("action").EnumerateArray()).Select(a => a.GetString()!)
                .Where(text => text.StartsWith("Action at ", StringComparison.Ordinal)));
        }
        CollectionAssert.AreEqual(stored.Entries.Select(e => e.Note.Moment).ToArray(), emitted.ToArray());
    }

    [TestMethod]
    public async Task VerifiedLongIntroKeepsTheFirstSungActionOutOfTheSilentShot()
    {
        // The first entrance of Viva Kalman! falls between frames 487 and 488.
        const double onset = 20.32;
        var attempt = Attempt() with
        {
            ConfirmedTiming = [
                new("A", onset, 23, MusicPerformedLine.Addition) { Words = [new("A", onset, 21.60)] },
                new("B", 23.16, 25.80, MusicPerformedLine.Matched)]
        };
        Task<Board.Prepared> Plan(SongClipAttempt input) => Board.CreateAsync(input, Analysis(25.875), Story, Cards,
            (_, body, _, _, _) => Task.FromResult(Answer(Keys(body), 10)), CancellationToken.None);
        var result = await Plan(attempt);
        var slots = result.Analysis.Slots;
        var entrance = slots.Single(s => s.StartSeconds <= onset && s.EndSeconds > onset);
        Assert.AreEqual(487 / 24d, entrance.StartSeconds, .000001);
        var before = slots.Take(entrance.Index - 1).ToArray();
        Assert.IsNotEmpty(before);
        var source = SongClipVisualProtocol.Source(attempt);
        Assert.IsTrue(before.All(s => SongClipVocalDirection.For(source, s).Instrumental));
        Assert.DoesNotContain("Action at b003.", result.Hints(before));
        Assert.Contains("Action at b003.", result.Hints([entrance]));
        var partial = await Plan(attempt with { PartialLyricTiming = true });
        Assert.IsFalse(partial.Analysis.Slots.Any(s => s.StartSeconds == entrance.StartSeconds));
    }

    [TestMethod]
    public async Task FirstVocalIsOnlyAPreferenceWhenItWouldCreateAShortTail()
    {
        var attempt = Attempt() with
        {
            ConfirmedTiming = [new("A", 20.32, 21.50, MusicPerformedLine.Matched)]
        };
        var result = await Board.CreateAsync(attempt, Analysis(21.60), Story, Cards,
            (_, body, _, _, _) => Task.FromResult(Answer(Keys(body), 10)), CancellationToken.None);
        Assert.IsTrue(result.Analysis.Slots.All(slot => slot.DurationSeconds >= 2));
        Assert.AreEqual(21.60, result.Analysis.Slots[^1].EndSeconds);
    }

    [TestMethod]
    public async Task ProtectHeldWordAndLandTheChangeOfMediumOnceAtAFullFrame()
    {
        var original = Analysis(12);
        var attempt = Attempt() with
        {
            ConfirmedTiming = [
                new("A", 0, 4.5, MusicPerformedLine.Matched) { Words = [new("A", 3.25, 4.5)] },
                new("B", 4, 7.5, MusicPerformedLine.Matched),
                new("C", 8, 11, MusicPerformedLine.Matched)]
        };
        var result = await Board.CreateAsync(attempt, original, Story, Cards,
            (_, body, _, _, _) => Task.FromResult(Answer(Keys(body), 4, "b002")), CancellationToken.None);
        Assert.HasCount(3, result.Entries);
        Assert.IsFalse(result.Analysis.Slots.Any(s => s.StartSeconds is > 3.25 and < 4.5));
        var entry = result.Entries[1];
        var slot = result.Analysis.Slots[entry.Slot - 1];
        Assert.AreEqual(entry.StartFrame, slot.StartSeconds * 24, .000001);
        Assert.Contains("anime", result.Hints([slot]));
        Assert.DoesNotContain("Action at b003.", result.Hints([slot]));
        Assert.IsGreaterThan(result.Entries[0].Slot, entry.Slot);
        Assert.IsGreaterThan(entry.Slot, result.Entries[2].Slot);
    }

    [TestMethod]
    public async Task ContextLimitSplitsBoardAndPauseReusesOnlyVerifiedPages()
    {
        var original = Analysis(32);
        var attempt = Attempt();
        var seen = new List<string>();
        Board.Partial? checkpoint = null;
        using var pause = new CancellationTokenSource();
        Task<VideoStructuredAnswer> Generate(string _, string input, object schema, int budget, CancellationToken token)
        {
            var keys = Keys(input);
            if (keys.Length > 4) throw new VideoStructuredContextException(3900, budget, 4096);
            seen.AddRange(keys);
            return Task.FromResult(Answer(keys));
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() => Board.CreateAsync(attempt, original, Story, Cards,
            Generate, pause.Token, checkpoint: page => { checkpoint = page; pause.Cancel(); }));
        var saved = JsonSerializer.Deserialize<Board.Partial>(JsonSerializer.Serialize(checkpoint))!;
        Assert.HasCount(4, saved.Notes);
        await Assert.ThrowsAsync<InvalidDataException>(() => Board.CreateAsync(attempt, original, Story + "!", Cards,
            Generate, CancellationToken.None, saved));
        var resumed = await Board.CreateAsync(attempt, original, Story, Cards, Generate, CancellationToken.None, saved);
        Assert.HasCount(8, resumed.Entries);
        CollectionAssert.AreEqual(Enumerable.Range(1, 8).Select(i => $"b00{i}").ToArray(), seen.ToArray());
        var wrong = resumed with { Entries = [resumed.Entries[0], resumed.Entries[^1] with { Slot = 1 }] };
        Assert.Throws<InvalidDataException>(() => wrong.Validate(original));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    public async Task ResumeFitsOneRepairWithoutSkippingOrReplayingBoardCells(bool interrupted, bool failedInOldVersion)
    {
        var analysis = Analysis(71 * 4);
        var attempt = Attempt();
        Board.Partial? checkpoint = null;
        using var pause = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Board.CreateAsync(attempt, analysis, Story, Cards,
            (_, body, _, _, _) => Task.FromResult(Answer(Keys(body))), pause.Token,
            checkpoint: part => { checkpoint = part; pause.Cancel(); }));
        var saved = JsonSerializer.Deserialize<Board.Partial>(JsonSerializer.Serialize(checkpoint))!;
        Assert.HasCount(24, saved.Notes);
        var savedBytes = JsonSerializer.Serialize(saved);
        using var recovery = SongClipRecovery.Open(SongClipScreenwriter.Kind, failedInOldVersion
            ? [new("plan", 25, 71, 0, 0, "Unknown", "failed", Saved: 24)] : null)!;
        Assert.IsFalse(recovery.ResumingFailedPlan(23, 71));
        Assert.IsFalse(recovery.ResumingFailedPlan(24, 72));
        var reserved = 0;
        recovery.ReserveRepair = error =>
        {
            reserved++;
            if (!recovery.Fail(error)) return false;
            recovery.Started();
            return true;
        };
        var sizes = new List<int>();
        var draft = "";
        var next = 25;
        var accepted = new List<int>();
        Task<VideoStructuredAnswer> Generate(string instructions, string body, object schema, int budget, CancellationToken token)
        {
            var keys = Keys(body);
            var data = JsonSerializer.Deserialize<JsonElement>(body);
            Assert.AreEqual(next, data.GetProperty("firstCell").GetInt32());
            Assert.AreEqual(next + keys.Length - 1, data.GetProperty("lastCell").GetInt32());
            Assert.AreEqual(next + keys.Length == 72, data.GetProperty("containsEndOfSong").GetBoolean());
            CollectionAssert.AreEqual(keys, JsonSerializer.SerializeToElement(schema).GetProperty("json_schema")
                .GetProperty("schema").GetProperty("required").Deserialize<string[]>());
            if (next == 25)
            {
                sizes.Add(keys.Length);
                if (sizes.Count == 1)
                {
                    var first = Answer(keys, 16);
                    draft = interrupted ? first.Text[..^15] : first.Text;
                    return Task.FromResult(first with { Text = draft, IsPartial = interrupted });
                }
                Assert.AreEqual(draft, data.GetProperty("repair").GetProperty("rejectedAnswer").GetString());
                Assert.Contains("only the current slots.id", instructions);
                if (keys.Length > 6) throw new VideoStructuredContextException(13600, budget, 16384);
                Assert.IsTrue(13600 + budget + 256 <= 16384);
            }
            else Assert.IsFalse(data.TryGetProperty("repair", out _));
            next += keys.Length;
            return Task.FromResult(Answer(keys));
        }
        var result = await Board.CreateAsync(attempt, analysis, Story, Cards, Generate, CancellationToken.None,
            saved, part => accepted.Add(part.Notes.Length));
        int[] expected = failedInOldVersion ? [12, 12, 6] : interrupted ? [24, 12, 6] : [24, 24, 12, 6];
        CollectionAssert.AreEqual(expected, sizes);
        Assert.AreEqual(1, reserved);
        Assert.AreEqual(30, accepted.First());
        Assert.AreEqual(71, accepted.Last());
        Assert.AreEqual(savedBytes, JsonSerializer.Serialize(saved));
        CollectionAssert.AreEqual(Enumerable.Range(1, 71).Select(i => $"Action at b{i:000}.").ToArray(),
            result.Entries.Select(e => e.Note.Moment).ToArray());
    }

    [TestMethod]
    public async Task OriginalPipelineAndMissingStoryNeverCallTheBoardModel()
    {
        var original = Analysis(12);
        foreach (var (attempt, story) in new[] { (Attempt() with { NewDirection = false }, Story), (Attempt(), " ") })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => Board.CreateAsync(attempt, original, story, Cards,
                (_, _, _, _, _) => throw new AssertFailedException("Unexpected model invocation."), CancellationToken.None));
        }
    }

    [TestMethod]
    public async Task RejectInvalidPaceAndPartialOrForgedRowsBeforeCheckpoint()
    {
        var original = Analysis(4);
        foreach (var bad in new[]
        {
            Answer(["b001"], 16), Answer(["b001"], 1), Answer(["b001"]) with { IsPartial = true },
            Answer(["b001", "b002"]), Answer(["b002"]), Answer(["b001"]) with { Text = "{}" }
        })
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => Board.CreateAsync(Attempt(), original, Story, Cards,
                (_, _, _, _, _) => Task.FromResult(bad), CancellationToken.None,
                checkpoint: _ => Assert.Fail("Unverified board reached the project.")));
        }
    }
}
