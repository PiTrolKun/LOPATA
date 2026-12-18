using System.IO;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashSoundPhysicalTests
{
    // Opt in with an isolated original.wav, original.json and original.vae from one Flash take.
    [TestMethod]
    public async Task PhysicalFlashRendersNewSoundFromSavedCompositionWhenConfigured()
    {
        var fixture = Environment.GetEnvironmentVariable("LOPATA_FLASH_RESING_SAMPLE");
        var models = Environment.GetEnvironmentVariable("LOPATA_FLASH_RESING_MODELS");
        if (string.IsNullOrEmpty(fixture) || string.IsNullOrEmpty(models)) Assert.Inconclusive("Local Flash sample required.");
        using var time = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = time.Token;
        var output = Directory.CreateDirectory(Path.Combine(fixture!, "sound-" + Guid.NewGuid().ToString("N"))).FullName;
        using var log = File.CreateText(Path.Combine(output, "pipeline.log"));
        log.AutoFlush = true;
        var jobs = new MusicGenerationJobs(Path.Combine(output, "jobs"));
        var replay = await MusicFlashRequest.ReadReplayAsync(Path.Combine(fixture, "original.json"), token);
        var score = replay["score"]?.GetValue<string>();
        var settings = MusicFlashCatalog.Defaults();
        settings.Values["abc"] = string.IsNullOrWhiteSpace(score) ? 0 : 1;
        settings.Values["seed"] = replay["seed"]!.GetValue<int>();
        settings.Values["lm_seed"] = replay["lm_seed"]!.GetValue<int>();
        var job = jobs.Create(models!, output, "Original", 1, MusicFlashCatalog.MaximumDuration,
            replay["caption"]!.GetValue<string>(), replay["lyrics"]!.GetValue<string>(), expert: settings,
            outputSettings: new() { Format = MusicAudioFormat.Wav }, durationAutomatic: true);
        var take = job.Variants.Single();
        var copy = jobs.StagePath(job.Id, ".wav");
        File.Copy(Path.Combine(fixture, "original.wav"), copy);
        File.Copy(copy, take.ResultPath);
        File.Copy(Path.Combine(fixture, "original.json"), Path.ChangeExtension(copy, ".replay.json"));
        File.Copy(Path.Combine(fixture, "original.vae"), Path.ChangeExtension(copy, ".vae"));
        var assets = await MusicFlashTakes.CaptureAsync(jobs, job.Id, copy, token);
        var hash = await MusicOutputPublisher.HashAsync(copy, token);
        if (!string.IsNullOrWhiteSpace(score))
        {
            var path = jobs.StagePath(job.Id, ".abc");
            await File.WriteAllTextAsync(path, score, token);
            take = take with { PlanFile = path, PlanHash = await MusicOutputPublisher.HashAsync(path, token) };
        }
        jobs.Save(job with { Variants = [take with { Completed = true, ResultHash = hash, AudioHash = hash,
            FlashAssets = assets, DurationSeconds = MusicWaveFile.ReadDuration(copy).TotalSeconds, AudioFile = copy }] });

        var next = await MusicFlashTakes.CreateAsync(jobs, job.Id, 0, null, token);
        Assert.AreEqual(new MusicFlashSource(job.Id, 0, assets, null, null), next.FlashSource);
        Assert.AreNotEqual(take.ResultPath, next.Variants.Single().ResultPath);
        Assert.AreEqual(take.LanguageSeed, next.Variants[0].LanguageSeed);
        Assert.AreNotEqual(take.SoundSeed, next.Variants[0].SoundSeed);
        var worker = new MusicFlashWorker(models);
        worker.Log += line => { lock (log) log.WriteLine(line); };
        await MusicAudioRuntime.Default.PrepareAsync(token);
        await new MusicGenerationRunner(jobs, worker).RunAsync(next.Id, token);

        var result = await MusicOutputPublisher.VerifyCompletedAsync(jobs, next.Id, 0, token);
        var published = result.Variants.Single();
        Assert.IsTrue(MusicGenerationJobs.ResultVisible(published));
        Assert.IsNotNull(published.FlashAssets);
        var input = await MusicFlashTakes.ResolveAsync(jobs, new(next.Id, 0, published.FlashAssets, null, null), token);
        var rendered = await MusicFlashRequest.ReadReplayAsync(input.ReplayPath, token);
        Assert.AreEqual(next.Variants[0].SoundSeed, rendered["seed"]!.GetValue<int>());
        Assert.AreEqual(take.LanguageSeed, rendered["lm_seed"]!.GetValue<int>());
        foreach (var key in new[] { "plan", "score", "music_tokens", "lyrics" })
            Assert.AreEqual(replay[key]?.GetValue<string>().TrimEnd() ?? "", rendered[key]?.GetValue<string>().TrimEnd() ?? "", key);
        var original = MusicPcm16.Read(copy);
        var actual = MusicPcm16.Read(published.ResultPath);
        Assert.AreEqual(original.Length, actual.Length);
        Assert.IsFalse(original.AsSpan().SequenceEqual(actual));
        Assert.AreEqual(hash, await MusicOutputPublisher.HashAsync(take.ResultPath, token));
        _ = await MusicFlashTakes.ResolveAsync(jobs, next.FlashSource!, token);
        log.WriteLine($"Verified saved composition, seed {take.SoundSeed} -> {published.SoundSeed}, seconds={published.DurationSeconds}.");
    }
}
