using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipPlannerDiagnosticsTests
{
    private static readonly OutputModelUse Model = new("writer", "Writer", "1", "storyboard");
    private static SongClipAttempt Input(string root) =>
        new("", "", "private-song.wav", "", "Private title", "Private lyrics", "",
            SongClipProject.DefaultDenoSettings(), root, 1)
        {
            Model = H3MusicRunner.ModelId, PlanningVersion = 1, NewDirection = true,
            ConfirmedTiming = [new("Private lyrics", 1, 3, "matched")]
        };
    private static SongClipMontageAnalysis Analysis(int count) => new()
    {
        AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = 5 * count,
        Slots = Enumerable.Range(1, count).Select(i => new SongClipMontageSlot(i, (i - 1) * 5, i * 5)).ToArray()
    };

    [TestMethod]
    public async Task BothRejectionsSurviveResumingFifthOfFiftyEightWithoutExportingPrivateInput()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = Guid.NewGuid().ToString("N");
        var folder = store.Resolve(project, "screenwriter");
        var version = new SongClipScriptVersion { Model = "writer" };
        var job = Path.Combine(folder, version.Id);
        Directory.CreateDirectory(job);
        var attempt = Input(files.Root);
        var analysis = Analysis(58);
        var entries = analysis.Slots.Select(slot => new Board.Entry(Board.Snap(slot.StartSeconds), slot.Index,
            new Board.Note("carry", "present", "live", 5, "The traveler waits behind the door.")
                { Result = "He holds a brass key.", Changes = [], Then = [] })).ToArray();
        const string story = "A traveler opens a blue door and waits by it for the rain to stop.";
        var direction = new SongClipDirectionProduction(
            new("source", story, story, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "test"),
            new Board.Prepared(analysis, Model, entries));
        var calls = new List<int>();
        const string style = "Golden bokeh in a dark blue courtyard.";
        Task<VideoStructuredAnswer> Generate(string system, string body, object format, CancellationToken token)
        {
            var index = JsonNode.Parse(body)!["slots"]![0]!["index"]!.GetValue<int>();
            calls.Add(index);
            int pass = calls.Count(i => i == 5);
            var shot = new
            {
                index, startSeconds = (index - 1) * 5, durationSeconds = 5,
                prompt = new { phase1 = $"The traveler waits behind private door number {index}." },
                lyricAnchors = Array.Empty<string>(), transition = "fresh", performerVisible = true,
                referenceIndices = Array.Empty<int>(), shotSize = "wide",
                cameraAngle = index == 5 && pass == 1 ? "private-angle" : "eye_level"
            };
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new
            {
                globalStyle = index == 5 && pass == 2 ? "Private neon lights along the frozen shore." : style,
                shots = new[] { shot }
            }), Model));
        }

        Task<SongClipMontagePlan> Run() => SongClipMontagePlanning.EnsureCoreAsync(attempt, job, analysis,
            new string('b', 64), Generate, (_, _) => { }, default, englishPrompts: true, acceptedPrefix: version.AcceptPrefix,
            direction: direction, latestRevisions: version.RevisedShots);

        var desktop = files.File("reports");
        VideoFailureReport Start(bool resume)
        {
            var report = VideoFailureReport.Enter(SongClipScreenwriter.Kind, Guid.NewGuid().ToString("N"), desktop)!;
            report.MarkStarted();
            VideoFailureReport.StartWriter(id => new(folder, id, Guid.Parse(version.Id), 1, false));
            VideoFailureReport.Writer!.Begin(resume, true, 0, version.Scenes.Count);
            return report;
        }
        using (var report = Start(false))
        {
            var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Run());
            Assert.AreEqual(SongClipMontageProtocol.InvalidReply, error.Message);
            await report.SaveAsync(error);
            Assert.HasCount(4, version.Scenes);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 5 }, calls);
            var text = await File.ReadAllTextAsync(Directory.GetFiles(desktop, "*.txt").Single());
            Assert.Contains("ChangedStyle", text);
            Assert.Contains("cameraAngle", text);
            Assert.DoesNotContain("private", text.ToLowerInvariant());
        }
        const string edit = "The traveler has a private red scarf in the rain.";
        version.Scenes[2].Add(new(edit, null));
        version = JsonSerializer.Deserialize<SongClipScriptVersion>(JsonSerializer.Serialize(version))!;
        using (Start(true)) await Run();
        Assert.HasCount(58, version.Scenes);
        Assert.AreEqual(edit, version.CurrentShot(3).Prompt);
        CollectionAssert.AreEqual(Enumerable.Range(5, 54).ToArray(), calls.Skip(6).ToArray());
        var timeline = Path.Combine(folder, "writer-events.jsonl");
        await File.AppendAllTextAsync(timeline, "{\"Field\":\"private-field\",\"Text\":\"private text\"}\n");
        var locale = new LocalizationService();
        locale.Load("en");
        var target = files.File("events.txt");
        await SongClipWriterJournal.ExportAsync(store, project, target, default, locale);
        var lines = await File.ReadAllLinesAsync(target);
        var failures = lines.Where(x => x.StartsWith('{')).Select(x => JsonNode.Parse(x)!)
            .Where(x => x["Event"]?.GetValue<string>() == "Rejected").ToArray();
        Assert.HasCount(2, failures);
        for (int i = 0; i < 2; i++)
        {
            var row = failures[i];
            Assert.AreEqual(Guid.Parse(version.Id), Guid.Parse(row["Version"]!.GetValue<string>()));
            Assert.AreEqual(5, row["Scene"]!.GetValue<int>());
            Assert.AreEqual(i + 1, row["Pass"]!.GetValue<int>());
            Assert.AreEqual(4, row["Saved"]!.GetValue<int>());
            Assert.AreEqual(i == 0 ? "cameraAngle" : "globalStyle", row["Field"]!.GetValue<string>());
            Assert.AreEqual(i == 0 ? "UnsupportedValue" : "ChangedStyle", row["Problem"]!.GetValue<string>());
        }
        var exported = string.Join("\n", lines);
        Assert.Contains("scene 5 · pass 2", exported);
        Assert.Contains("The global style differs", exported);
        Assert.Contains("[gap]", exported);
        Assert.DoesNotContain("private", exported.ToLowerInvariant());
    }

    [TestMethod]
    public async Task EachRejectedPicturePassIsRecordedOnceWithItsEvidence()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var folder = files.File("journal");
        using var report = VideoFailureReport.Enter(SongClipScreenwriter.Kind, Guid.NewGuid().ToString("N"), files.File("reports"))!;
        report.MarkStarted();
        VideoFailureReport.StartWriter(id => new(folder, id, Guid.NewGuid(), 1, false));
        var journal = VideoFailureReport.Writer!;
        journal.Begin(false, true, 0, 4);
        Task<int> Generate(int count, int pass, string? instructions)
        {
            journal.Record(SongClipWriterJournal.Action.Request, 5, count, pass, 4);
            var prompt = pass == 1 ? "A private <Subject 1's hand reaches for the door." : "A private hand reaches for the door.";
            var shot = new SongClipMontageShot(5, 20, 5, prompt, [], "fresh", false, [9], "wide", "eye_level");
            SongClipMontageProtocol.ValidateReferences(shot, null, true, directionDraft: true);
            return Task.FromResult(1);
        }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            SongClipPlannerRecovery.BatchAsync<int>(1, Generate, (_, _) => { }, default, firstScene: 5));
        var failures = File.ReadAllLines(Path.Combine(folder, "writer-events.jsonl")).Select(line => JsonNode.Parse(line)!)
            .Where(item => item["Event"]?.GetValue<string>() == "Rejected").ToArray();
        Assert.HasCount(2, failures);
        Assert.AreEqual("MalformedSubject", failures[0]["Problem"]!.GetValue<string>());
        Assert.AreEqual("prompt", failures[0]["Field"]!.GetValue<string>());
        Assert.AreEqual("UnknownPicture", failures[1]["Problem"]!.GetValue<string>());
        Assert.AreEqual("referenceIndices", failures[1]["Field"]!.GetValue<string>());
        Assert.AreEqual(2, failures[1]["Pass"]!.GetValue<int>());
        Assert.AreEqual(9, failures[1]["Selected"]![0]!.GetValue<int>());
    }

    [TestMethod]
    [DataRow("startSeconds", "2", "WrongTime")]
    [DataRow("durationSeconds", "4", "WrongTime")]
    [DataRow("prompt", "\"short\"", "TextLength")]
    [DataRow("lyricAnchors", "[\"private wording\"]", "AnchorMismatch")]
    [DataRow("referenceIndices", "[8]", "UnknownPicture")]
    [DataRow("performerVisible", "\"secret\"", "WrongType")]
    [DataRow("shotSize", null, "MissingField")]
    public void RejectionNamesOnlyKnownFields(string field, string? value, string rule)
    {
        var analysis = Analysis(1);
        var shot = new SongClipMontageShot(1, 0, 5, "The camera pans to an open door.", ["Private lyrics"],
            "fresh", true, [], "wide", "eye_level");
        var row = JsonSerializer.SerializeToNode(shot)!.AsObject();
        if (value is null) row.Remove(field);
        else row[field] = JsonNode.Parse(value);
        var text = JsonSerializer.Serialize(new { globalStyle = "Golden bokeh in a dark blue courtyard.", shots = new[] { row } });
        var error = Assert.ThrowsExactly<InvalidDataException>(() => SongClipMontageProtocol.Parse(text, Input(""),
            analysis, analysis.Slots, Model, null));
        var reason = SongClipPlannerIssue.From(error)!;
        Assert.AreEqual(field, JsonNamingPolicy.CamelCase.ConvertName(reason.Field.ToString()));
        Assert.AreEqual(rule, reason.Rule.ToString());
        Assert.AreEqual(1, reason.Scene);
    }
}
