using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicKaraokeStandTests
{
    [TestMethod]
    public async Task OfflineKaraokeProducesComparableZip()
    {
        using var temp = new MusicProjectTests.Files();
        var store = Path.Combine(temp.Root, "journal");
        var scratch = Path.Combine(temp.Root, "scratch");
        var result = await StandService.RunAtAsync(MusicKaraokeStand.Code, "", 1, null, default, store, scratch);
        var path = Path.Combine(temp.Root, result.FileName);
        await StandJournal.ExportAsync(store, result, path, default);
        if (Environment.GetEnvironmentVariable("LOPATA_STAND_OUT") is { Length: > 0 } evidence)
            File.Copy(path, Path.Combine(Directory.CreateDirectory(evidence).FullName, result.FileName));
        Assert.AreEqual("passed", result.Status, $"{result.Reason} at {result.Step}");
        Assert.AreEqual(result, StandJournal.ReadHistory(store).Single());
        Assert.IsFalse(Directory.EnumerateFileSystemEntries(scratch).Any());

        using var zip = ZipFile.OpenRead(path);
        Assert.AreEqual(6, zip.Entries.Count);
        using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        var recipe = manifest.RootElement.GetProperty("cases").EnumerateArray().Single();
        Assert.AreEqual(MusicKaraokeStand.Code, recipe.GetProperty("code").GetString());
        Assert.AreEqual(AudioStand.WaveHash, recipe.GetProperty("inputs").GetProperty("wav").GetString());
        Assert.AreEqual(AudioStand.PcmHash, recipe.GetProperty("inputs").GetProperty("pcm").GetString());
        using var checks = JsonDocument.Parse(zip.GetEntry("checks.json")!.Open());
        var steps = checks.RootElement.EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { "prepare", "MusicExit", "MusicRetry", "MusicUnavailable" },
            steps.Select(s => s.GetProperty("step").GetString()).ToArray());
        Assert.IsTrue(steps.All(s => s.GetProperty("actual").GetString() == "passed"));

        using var reader = new StreamReader(zip.GetEntry("events.jsonl")!.Open(), Encoding.UTF8);
        var metrics = new Dictionary<string, long>();
        while (await reader.ReadLineAsync() is { } line)
        {
            using var entry = JsonDocument.Parse(line);
            var e = entry.RootElement;
            if (e.GetProperty("status").GetString() == "metric")
                metrics.Add(e.GetProperty("key").GetString()!, e.GetProperty("value").GetInt64());
        }
        Assert.AreEqual(0L, metrics["exit_success"]);
        Assert.AreEqual(5L, metrics["exit_failure"]);
        foreach (var step in new[] { "MusicRetry", "MusicUnavailable" })
        {
            Assert.AreEqual(2L, metrics[step + ".attempts"]);
            Assert.AreEqual(2L, metrics[step + ".hidden"]);
            Assert.AreEqual(1L, metrics[step + ".delivered"]);
            Assert.AreEqual(step == "MusicRetry" ? 1L : 0L, metrics[step + ".timed"]);
            Assert.AreEqual(0L, metrics[step + ".pcm_changed"]);
        }
    }
}
