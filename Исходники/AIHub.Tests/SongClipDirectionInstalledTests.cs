using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipDirectionInstalledTests
{
    // Private real song, source image and its visual reading stay outside the repository.
    private sealed record Fixture(string SongPath, string ReferencePath, SongClipAttempt Attempt, SongClipReference Reference);

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task WholeSongAutomaticDirectionWithVisualReference()
    {
        if (Environment.GetEnvironmentVariable("LOPATA_DIRECTION_FIXTURE") is not { Length: > 0 } path)
        {
            Assert.Inconclusive("Set LOPATA_DIRECTION_FIXTURE to a local whole-song fixture JSON.");
            return;
        }
        var root = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path))!;
        var source = fixture.Attempt;
        Assert.IsTrue(source.NewDirection);
        Assert.IsNotNull(source.Settings.Deno);
        Assert.IsNotNull(fixture.Reference.Direction?.Reading);
        Assert.IsNull(source.ApprovedScript);
        using var audit = ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled: false);
        using var operation = ComponentAudit.CaptureOperation();
        var store = new SongClipStore(Path.Combine(root, "projects"));
        var token = TestContext.CancellationToken;
        var song = await store.ImportAsync(source.ProjectId, fixture.SongPath, token);
        var image = await store.ImportAsync(source.ProjectId, fixture.ReferencePath, token);
        var attempt = source with { Song = song, Reference = image, References = [fixture.Reference with { File = image }] };
        var project = new SongClipProject { Id = attempt.ProjectId, Name = attempt.Name, Model = attempt.Model,
            NewDirection = true, DirectionLocked = true, Settings = attempt.Settings, Lyrics = attempt.Lyrics,
            Timings = attempt.Timings, Song = song, Reference = image, References = attempt.References, PendingAttemptId = attempt.Id };
        store.EnsureAttemptSnapshot(attempt);
        store.Save(project);
        var log = Path.Combine(root, "progress.log");
        var gate = new object();
        void Report(double progress, string message)
        {
            lock (gate) File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss} {progress:P1} {message}{Environment.NewLine}");
        }
        Report(0, project.Name);
        var result = await H3MusicRunner.RunAsync(attempt, store, Report, token);
        var output = store.Resolve(project.Id, result.File);
        using var probe = await VideoRuntime.ProbeAsync(output, token);
        var tracks = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = tracks.Single(stream => stream.GetProperty("codec_type").GetString() == "video");
        Assert.AreEqual(attempt.Settings.Deno.Width, video.GetProperty("width").GetInt32());
        Assert.AreEqual(attempt.Settings.Deno.Height, video.GetProperty("height").GetInt32());
        Assert.AreEqual("24/1", video.GetProperty("avg_frame_rate").GetString());
        Assert.IsTrue(tracks.Any(stream => stream.GetProperty("codec_type").GetString() == "audio"));
        var folder = store.Resolve(project.Id, "direction/" + attempt.Id);
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "render.json")));
        var production = data.RootElement.GetProperty("Value").Deserialize<SongClipDirectionProduction>()!;
        Assert.IsTrue(production.Story.Approved);
        Assert.AreEqual(SongClipFilmier.Id, production.Story.Model.Id);
        var frames = (int)Math.Ceiling(production.Board.Analysis.DurationSeconds * 24);
        Assert.AreEqual(frames.ToString(System.Globalization.CultureInfo.InvariantCulture), video.GetProperty("nb_frames").GetString());
        project.Results.Add(result);
        project.PendingAttemptId = "";
        store.Save(project);
        var restored = store.Load(project.Id);
        Assert.AreEqual(true, restored.NewDirection);
        Assert.IsFalse(restored.CanChooseDirection);
        Assert.AreEqual(output, store.Resolve(restored.Id, restored.Results.Single().File));
        Report(1, output);
    }

    public required TestContext TestContext { get; set; }
}
