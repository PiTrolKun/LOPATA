using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LongMontageTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow("direct")]
    [DataRow("scaled")]
    public async Task OriginalPacketsSurviveFinalizationOf65AcceptedScenes(string variant)
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_LONG65");
        var wave = Environment.GetEnvironmentVariable("LOPATA_LONG65_WAV");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(wave))
        {
            Assert.Inconclusive("Requires the synthetic run65.py output and original tracking WAV.");
            return;
        }
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = limit.Token;
        using var files = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), ComponentAudit.Enabled);
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new() { Locations = [new() { Path = files.Root }] }));
        var store = new SongClipStore(files.Root);
        var input = Path.Combine(root, variant);
        var movie = Path.Combine(input, "montage-raw.mp4");
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(input, "result.json"), token));
        var data = report.RootElement;
        var media = data.GetProperty("media");
        Assert.IsTrue(data.GetProperty("passed").GetBoolean());
        Assert.AreEqual(65, data.GetProperty("scenes").GetArrayLength());
        Assert.AreEqual(1474, media.GetProperty("videoFrames").GetInt32());
        Assert.AreEqual(data.GetProperty("sourceSha256").GetString(), (await H3MontageBinding.HashAsync(wave, token)).ToLowerInvariant());
        Assert.AreEqual(data.GetProperty("outputSha256").GetString(), (await H3MontageBinding.HashAsync(movie, token)).ToLowerInvariant());
        var settings = new SongClipSettings
        {
            Width = media.GetProperty("width").GetInt32(), Height = media.GetProperty("height").GetInt32()
        };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "signal.wav", "", "Synthetic 65 scenes", "", "", settings, files.Root, 1) { Model = H3MusicRunner.ModelId };
        var job = store.Resolve(attempt.ProjectId, "attempts/" + attempt.Id);
        Directory.CreateDirectory(job);
        File.Copy(wave, store.Resolve(attempt.ProjectId, attempt.Song));
        var raw = Path.Combine(job, "montage-raw.mp4");
        File.Copy(movie, raw);
        var final = Path.Combine(job, "clip.mp4");
        var facts = new OutputProvenance
        {
            Scenario = "song-to-clip/h3_music_context", CreatedUtc = DateTimeOffset.UtcNow,
            ModelHistory = "synthetic calibration slates and stereo noise",
            GenerationSeconds = data.GetProperty("phases")[3].GetProperty("seconds").GetDouble()
        };
        await VideoRuntime.PrepareAsync(token);
        var result = await H3MontageRunner.FinalizeAsync(attempt, store, job, raw, final, facts, null, (_, _) => { }, token);
        Assert.AreEqual(final, store.Resolve(attempt.ProjectId, result.File));
        Assert.AreEqual(1474d / 24, result.Seconds, .0011);
        Assert.IsFalse(File.Exists(Path.Combine(job, "clip.installing.mp4")));
        using var probe = await VideoRuntime.ProbeAsync(final, token);
        var tags = H3MusicResultValidation.Provenance(probe.RootElement)!;
        Assert.AreEqual("LOPATA", tags.Program);
        Assert.AreEqual(facts.ProgramVersion, tags.ProgramVersion);
        Assert.AreEqual(facts.ModelHistory, tags.ModelHistory);
        foreach (var stream in new[] { "v:0", "a:0" })
        {
            var before = await PacketsAsync(raw, stream, token);
            var after = await PacketsAsync(final, stream, token);
            Assert.AreEqual(stream == "v:0" ? 1474 : 2880, before.Length);
            CollectionAssert.AreEqual(before, after);
            Console.WriteLine($"{variant} {stream} identical packets={after.Length} seconds={result.Seconds:F6} version={tags.ProgramVersion}");
        }
    }

    private static async Task<string[]> PacketsAsync(string path, string stream, CancellationToken token)
    {
        var json = await VideoRuntime.RunAsync(true, ["-v", "error", "-select_streams", stream, "-show_packets",
            "-show_data_hash", "sha256", "-show_entries", "packet=pts,dts,data_hash", "-of", "json", path], token);
        using var data = JsonDocument.Parse(json);
        return data.RootElement.GetProperty("packets").EnumerateArray().Select(p =>
            $"{p.GetProperty("pts")}:{p.GetProperty("dts")}:{p.GetProperty("data_hash").GetString()}").ToArray();
    }
}
