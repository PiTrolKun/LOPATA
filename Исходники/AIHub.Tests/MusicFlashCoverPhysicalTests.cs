using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashCoverPhysicalTests
{
    // Use a private copy of a short recording with chords. Each run owns a new output directory.
    [TestMethod, TestCategory("Native")]
    public async Task PhysicalFlashCoversSourceMelodyAndChordsWhenConfigured()
    {
        var sample = Environment.GetEnvironmentVariable("LOPATA_FLASH_COVER_SAMPLE");
        var models = Environment.GetEnvironmentVariable("LOPATA_FLASH_COVER_MODELS");
        var root = Environment.GetEnvironmentVariable("LOPATA_FLASH_COVER_OUTPUT");
        if (string.IsNullOrWhiteSpace(sample) || string.IsNullOrWhiteSpace(models) || string.IsNullOrWhiteSpace(root))
            Assert.Inconclusive("Local cover sample, installed Flash models and an output folder required.");

        using var time = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = time.Token;
        var originalHash = await MusicAudioTaskFiles.HashAsync(sample!, token);
        var id = Guid.NewGuid().ToString("N");
        var output = Directory.CreateDirectory(Path.Combine(root!, "cover-" + id)).FullName;
        using var log = File.CreateText(Path.Combine(output, "pipeline.log"));
        log.AutoFlush = true;
        void Write(string line) { lock (log) log.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {line}"); }

        var jobs = new MusicGenerationJobs(Path.Combine(output, "jobs"));
        var task = await MusicAudioTaskFiles.CaptureAsync(new()
        {
            Enabled = true, Mode = MusicAudioTaskMode.Cover, KeepHarmony = true, Source = new(sample!)
        }, jobs.Folder(id), MusicFlashCatalog.Variation, token);
        var source = task?.Source;
        Assert.IsNotNull(source);
        Assert.AreNotEqual(sample, source.Path);
        Assert.AreEqual(originalHash, source.OriginSha256);
        var seconds = (int)Math.Ceiling(MusicWaveFile.ReadDuration(source.Path).TotalSeconds);
        const string style = "Instrumental jazz-rock, tenor saxophone lead, Rhodes electric piano, fretless bass, live drums";
        var job = jobs.Create(models!, output, "Flash jazz-rock cover", 1, seconds, style, "",
            expert: MusicFlashCatalog.Defaults(), wishes: MusicWishSnapshot.Capture(new() { Instrumental = true }),
            outputSettings: new() { Format = MusicAudioFormat.Wav }, requestedJobId: id);
        jobs.Save(job with { AudioTask = task });
        var worker = new MusicFlashWorker(models!);
        worker.Log += Write;
        Write($"Source {seconds}s, staged SHA256 {source.Sha256}");
        await new MusicGenerationRunner(jobs, worker, log: Write).RunAsync(id, token);

        var done = await MusicOutputPublisher.VerifyCompletedAsync(jobs, id, 0, token);
        var take = done.Variants.Single();
        Assert.IsTrue(MusicGenerationJobs.ResultVisible(take));
        Assert.IsNotNull(take.PlanFile);
        Assert.AreEqual(take.PlanHash, await MusicAudioTaskFiles.HashAsync(take.PlanFile, token));
        var abc = (await File.ReadAllTextAsync(take.PlanFile, token)).Trim();
        StringAssert.Contains(abc, "K:");
        Assert.IsTrue(abc.Split('\n').Any(line => line.Contains('|') && line.Contains('"')),
            "Expected chord symbols in a transcribed bar.");
        Assert.IsNotNull(take.FlashAssets);
        var input = await MusicFlashTakes.ResolveAsync(jobs, new(id, 0, take.FlashAssets, null, null), token);
        var replay = await MusicFlashRequest.ReadReplayAsync(input.ReplayPath, token);
        Assert.AreEqual(abc, replay["score"]?.GetValue<string>().Trim());
        Assert.AreEqual(style, replay["caption"]?.GetValue<string>());
        var frames = MusicFlashRequest.ReadCodes(replay, "Missing cover music codes.").Length;
        var duration = MusicWaveFile.ReadDuration(take.ResultPath).TotalSeconds;
        Assert.AreEqual(frames / (double)MusicFlashResingRecipe.FramesPerSecond, duration, .0001);
        Assert.IsTrue(duration > 0 && duration <= seconds + .08);
        var pcm = MusicPcm16.Read(take.ResultPath);
        Assert.IsTrue(pcm.Any(b => b != 0));
        Assert.IsFalse(pcm.AsSpan().SequenceEqual(MusicPcm16.Read(source.Path)));
        await MusicAudioTaskFiles.VerifyAsync(source, token);
        Assert.AreEqual(originalHash, await MusicAudioTaskFiles.HashAsync(sample!, token));

        using var probe = JsonDocument.Parse(await MusicAudioRuntime.Default.RunAsync(true,
            ["-v", "error", "-show_entries", "format_tags", "-of", "json", take.ResultPath], token));
        var tags = probe.RootElement.GetProperty("format").GetProperty("tags");
        Assert.AreEqual(MusicFlashCatalog.Variation, tags.GetProperty("LOPATA_VARIATION").GetString());
        StringAssert.Contains(tags.GetProperty("LOPATA_PRECISION").GetString()!, "BF16");
        using var operation = JsonDocument.Parse(tags.GetProperty("LOPATA_AUDIO_OPERATION").GetString()!);
        Assert.AreEqual("Cover", operation.RootElement.GetProperty("operation").GetString());
        Assert.IsTrue(operation.RootElement.GetProperty("KeepHarmony").GetBoolean());
        Assert.AreEqual(originalHash, operation.RootElement.GetProperty("source").GetProperty("OriginSha256").GetString());
        using var flash = JsonDocument.Parse(tags.GetProperty("LOPATA_FLASH").GetString()!);
        Assert.AreEqual(take.EffectivePlanHash ?? take.PlanHash, flash.RootElement.GetProperty("scoreHash").GetString());
        Write($"Verified ABC {take.PlanHash}, {frames} codes, {duration}s, result SHA256 {take.ResultHash}");
    }
}
