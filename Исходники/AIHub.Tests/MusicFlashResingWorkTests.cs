using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashResingWorkTests
{
    [TestMethod]
    public void OnlyTheEndOfTheTrackCanExceedSevenSeconds()
    {
        MusicFlashResingRange.Validate(new(4.39, 11.39), 28);
        Assert.IsFalse(MusicFlashResingRange.IsTail(new(4.39, 11.39)));
        Assert.ThrowsExactly<InvalidDataException>(() => MusicFlashResingRange.Validate(new(4, 11.01), 28));
        Assert.ThrowsExactly<InvalidDataException>(() => MusicFlashResingRange.Validate(new(4, 29), 28));
        Assert.ThrowsExactly<InvalidDataException>(() => MusicFlashResingRange.Validate(new(27, 28), 28));
        MusicFlashResingRange.Validate(new(490, 595), 595);
        MusicFlashResingRange.Validate(new(0, 28), 28);
    }

    [TestMethod]
    [DataRow(0, 15)]
    [DataRow(3.127, 14)]
    [DataRow(3.127, 9)]
    public void ContinuationKeepsExactPrefixAndUsesNewLength(double cut, int seconds)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string FileName(string name) => Path.Combine(root.FullName, name + ".wav");
            var original = Enumerable.Repeat((byte)9, 12 * 48000 * 4).ToArray();
            var next = Enumerable.Repeat((byte)13, seconds * 48000 * 4).ToArray();
            MusicPcm16.Write(FileName("old"), original);
            MusicPcm16.Write(FileName("new"), next);
            MusicFlashResingRange.JoinTail(FileName("old"), FileName("new"), cut, FileName("joined"), default);
            var result = MusicPcm16.Read(FileName("joined"));
            var first = (int)Math.Round(cut * 48000) * 4;
            var end = first + 2400 * 4;
            Assert.AreEqual(next.Length, result.Length);
            Assert.IsTrue(result.AsSpan(0, first).SequenceEqual(original.AsSpan(0, first)));
            Assert.IsTrue(result.AsSpan(end).SequenceEqual(next.AsSpan(end)));
            Assert.AreEqual(cut == 0 ? next[first] : original[first], result[first]);
            Assert.ThrowsExactly<InvalidDataException>(() =>
                MusicFlashResingRange.JoinTail(FileName("old"), FileName("new"), 16, FileName("invalid"), default));
            Assert.IsFalse(File.Exists(FileName("invalid")));
        }
        finally { root.Delete(true); }
    }

    // Opt-in with a local copy of original.wav, original.json, original.vae and a list
    // of {Start, End, Seed, Lyrics} edits. The user's project and job are never opened.
    private sealed record Edit(double Start, double End, int Seed, string Lyrics);

    [TestMethod]
    public async Task PhysicalFlashEditsAndPublishesAnIsolatedCopyWhenConfigured()
    {
        var fixture = Environment.GetEnvironmentVariable("LOPATA_FLASH_RESING_SAMPLE");
        var models = Environment.GetEnvironmentVariable("LOPATA_FLASH_RESING_MODELS");
        if (string.IsNullOrEmpty(fixture) || string.IsNullOrEmpty(models)) Assert.Inconclusive("Local Flash sample required.");
        var output = Directory.CreateDirectory(Path.Combine(fixture!, "run-" + Guid.NewGuid().ToString("N"))).FullName;
        using var log = File.CreateText(Path.Combine(output, "pipeline.log"));
        log.AutoFlush = true;
        using var time = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = time.Token;
        var jobs = new MusicGenerationJobs(Path.Combine(output, "jobs"));
        var replay = await MusicFlashRequest.ReadReplayAsync(Path.Combine(fixture, "original.json"), token);
        var lyrics = replay["lyrics"]!.GetValue<string>();
        var settings = MusicFlashCatalog.Defaults();
        settings.Values["seed"] = replay["seed"]!.GetValue<int>();
        settings.Values["lm_seed"] = replay["lm_seed"]!.GetValue<int>();
        var job = jobs.Create(models!, output, "Original", 1, 600, replay["caption"]!.GetValue<string>(), lyrics,
            expert: settings, outputSettings: new() { Format = MusicAudioFormat.Wav }, durationAutomatic: true);
        var variant = job.Variants.Single();
        var copy = Path.Combine(jobs.Folder(job.Id), "input.wav");
        File.Copy(Path.Combine(fixture, "original.wav"), copy);
        File.Copy(copy, variant.ResultPath);
        File.Copy(Path.Combine(fixture, "original.json"), Path.ChangeExtension(copy, ".replay.json"));
        File.Copy(Path.Combine(fixture, "original.vae"), Path.ChangeExtension(copy, ".vae"));
        var assets = await MusicFlashTakes.CaptureAsync(jobs, job.Id, copy, token);
        var hash = await MusicOutputPublisher.HashAsync(copy, token);
        var duration = MusicWaveFile.ReadDuration(copy).TotalSeconds;
        jobs.Save(job with { Variants = [variant with { Completed = true, ResultHash = hash, AudioHash = hash,
            FlashAssets = assets, DurationSeconds = duration, AudioFile = copy }] });
        var source = new MusicResingSource(job.Id, 0);
        var work = new MusicResingWork(jobs);
        var store = new MusicResingStore(jobs);
        var original = MusicPcm16.Read(copy);
        var edits = JsonSerializer.Deserialize<Edit[]>(File.ReadAllText(Path.Combine(fixture, "edits.json")))!;
        Assert.IsTrue(edits.Length > 0);
        foreach (var edit in edits)
        {
            var span = MusicFlashResingRange.Snap(new(edit.Start, edit.End), duration);
            var tail = MusicFlashResingRange.IsTail(span);
            var vulkan = !tail && Environment.GetEnvironmentVariable("LOPATA_FLASH_RESING_VULKAN") == "1";
            var draft = store.Create(source, span, edit.Lyrics, new(job.Style, edit.Lyrics), null, 1, edit.Seed, vulkan);
            var ready = await work.RunAsync(draft, line => { lock (log) log.WriteLine(line); }, token);
            var complete = await work.RunAsync(ready, _ => Assert.Fail("Replayed a finished stage."), token);
            Assert.AreEqual(ready.Candidates[0].AudioHash, complete.Candidates[0].AudioHash);
            Assert.AreEqual(tail, complete.Candidates[0].Stems is null);
            if (vulkan)
            {
                Assert.IsTrue(MusicSeparationRuntime.Matches(complete.SourceStems!));
                Assert.IsTrue(MusicSeparationRuntime.Matches(complete.Candidates[0].Stems!));
                Assert.IsTrue(MusicFlashResingPublish.MatchingSeparation(complete, complete.Candidates[0]));
            }
            var result = await new MusicResingPublish(jobs).FinishAsync(complete, 0,
                tail ? "(new ending)" : "(re-sung)", null, null, token);
            var (reopened, published) = work.ReadSource(new(result.Id, 0));
            if (vulkan) Assert.AreEqual(MusicSeparationRuntime.ModelRevision, reopened.Resing!.SeparatorRevision);
            _ = await MusicFlashResingRecipe.LoadAsync(jobs, new(result.Id, 0), result, token);
            Assert.AreEqual(hash, await MusicOutputPublisher.HashAsync(variant.ResultPath, token));
            var actual = MusicPcm16.Read(published.ResultPath);
            var a = (int)Math.Round(span.Start * 48000) * 4;
            var b = (int)Math.Round(span.End * 48000) * 4;
            Assert.IsTrue(original.AsSpan(0, a).SequenceEqual(actual.AsSpan(0, a)));
            Assert.IsFalse(original.AsSpan(a, b - a).SequenceEqual(actual.AsSpan(a, Math.Min(actual.Length, b) - a)));
            if (!tail) Assert.IsTrue(original.AsSpan(b).SequenceEqual(actual.AsSpan(b)));
            log.WriteLine($"Verified {span.Start}..{span.End}, tail={tail}, seconds={published.DurationSeconds}.");
        }
    }
}
