using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class EngineSetMaintenanceShortsIntegrationTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task ShortProjectUsesItsOwnAssetsAndTheSelectedEngineSet()
    {
        var fixture = Environment.GetEnvironmentVariable("LOPATA_ENGINE_MAINTENANCE_FIXTURE");
        var stand = Environment.GetEnvironmentVariable("LOPATA_UPDATE_STAND_ROOT");
        var models = Environment.GetEnvironmentVariable("LOPATA_ENGINE_MAINTENANCE_MODELS");
        var selected = Environment.GetEnvironmentVariable("LOPATA_ENGINE_MAINTENANCE_SET");
        if (fixture is null || stand is null || models is null || selected is not ("002" or "003"))
        {
            Assert.Inconclusive("The maintenance fixture, isolated profile, local models and exact engine set are required.");
            return;
        }
        stand = Path.GetFullPath(stand);
        Assert.AreEqual(stand, AppDataPaths.BaseDirectory);
        Assert.IsNull(AppDataPaths.ProjectRoot);
        var ordinary = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI_HUB");
        Assert.AreNotEqual(ordinary, stand);
        Assert.IsTrue(Path.GetFullPath(fixture).StartsWith(Path.GetDirectoryName(stand) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase));

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(35));
        var token = deadline.Token;
        var watch = Stopwatch.StartNew();
        var results = Path.Combine(stand, "short-results");
        Directory.CreateDirectory(results);
        var output = Path.Combine(results, "fixture-" + selected + "-" + Guid.NewGuid().ToString("N") + ".mp4");
        var draft = JsonSerializer.Deserialize<ShortsDraft>(await File.ReadAllTextAsync(fixture, token))
            ?? throw new InvalidDataException("Invalid short fixture.");
        draft = draft with { OutputPath = output };
        Assert.AreEqual(108, draft.ExcerptFrames);
        Assert.IsTrue(draft.FromSong);
        await EngineSetService.Shared.InitializeAsync(token);
        if (EngineSetSelection.ActiveId != selected)
            await EngineSetService.Shared.ActivateAsync(selected, token);
        Assert.AreEqual(selected, EngineSetSelection.ActiveId);
        Assert.Contains(selected, await EngineSetService.Shared.GetInstalledAsync(token));
        var activationSeconds = watch.Elapsed.TotalSeconds;

        var job = await ShortsJob.CreateAsync(draft, models, 4, token);
        var song = job.Song ?? throw new InvalidDataException("The music short did not create its song attempt.");
        song = song with { Settings = song.Settings with { Seed = 742 } };
        job = job with { Song = song };
        // The application normally assigns a random seed for shorts. Only this isolated job fixes it.
        SongClipStore.Atomic(ShortsJob.Assets.Resolve(job.Id, $"attempts/{song.Id}/snapshot.json"), song);
        job.Save();
        var report = Path.ChangeExtension(output, ".jsonl");
        var logGate = new object();
        void Progress(string message)
        {
            lock (logGate)
                File.AppendAllText(report, JsonSerializer.Serialize(new { seconds = watch.Elapsed.TotalSeconds, message }) + Environment.NewLine);
        }
        var jobSetupSeconds = watch.Elapsed.TotalSeconds - activationSeconds;
        watch.Restart();
        var first = await ShortsRunner.RunAsync(job, Progress, token);
        var firstSeconds = watch.Elapsed.TotalSeconds;
        var firstHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(first, token)));
        watch.Restart();
        var repeat = await ShortsRunner.RunAsync(ShortsJob.Load(job.Id), Progress, token);
        var repeatSeconds = watch.Elapsed.TotalSeconds;
        Assert.AreEqual(first, repeat);
        Assert.AreEqual(firstHash, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(repeat, token))));
        SongClipStore.Atomic(Path.ChangeExtension(output, ".receipt.json"), new {
            selected, duration = draft.SongSeconds, seed = song.Settings.Seed, activationSeconds, jobSetupSeconds,
            firstSeconds, repeatSeconds, firstHash,
            frames = job.OutputFrames, output = first,
        });
    }
}
