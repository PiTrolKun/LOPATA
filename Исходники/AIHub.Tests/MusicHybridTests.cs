using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ExternalAgents;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicHybridTests
{
    [TestMethod]
    public void EightRoutesKeepTheirOwnProjectAndRuntimeSettings()
    {
        using var temp = new MusicProjectTests.Files();
        var store = new MusicProjects(Path.Combine(temp.Root, "projects"));
        var jobs = new MusicGenerationJobs(Path.Combine(temp.Root, "jobs"));
        var defaults = MusicModelVariants.Defaults(MusicHybridCatalog.Variation);
        Assert.AreEqual(new MusicHybridSettings(), defaults.Hybrid);
        Assert.AreEqual(480, MusicDurationPolicy.MaximumManualSeconds(defaults.Variation));
        for (var mask = 0; mask < 8; mask++)
        {
            var setting = new MusicHybridSettings((mask & 1) != 0, (mask & 2) != 0, (mask & 4) != 0,
                true, (mask & 2) != 0, (mask & 4) != 0, 16);
            var active = defaults.Snapshot() with { Hybrid = setting };
            active.Values["lm_seed"] = 17;
            active.Values["seed"] = 29;
            var job = jobs.Create(temp.Root, temp.Root, "Тест", 2, 30, "rock", "Строка", expert: active);
            var restored = jobs.Load(job.Id);
            Assert.AreEqual(17, restored.Variants[0].LanguageSeed);
            Assert.AreEqual(29, restored.Variants[0].SoundSeed);
            Assert.AreEqual(setting.DecoderRevision, restored.DecoderRevision);
            Assert.AreNotEqual(jobs.HybridRequestPath(job.Id, 0), jobs.HybridRequestPath(job.Id, 1));
            var snapshot = MusicProjectSnapshot.FromJob(restored);
            var saved = store.Fix(store.CreateDraft(), snapshot);
            var loaded = store.Load(saved.Id).Saved!;
            Assert.IsTrue(active.SameAs(loaded.Expert));
            Assert.IsFalse(active.SameAs(active with { Hybrid = setting with { PlanFtw = !setting.PlanFtw } }));
            var tags = MusicSongMetadata.Create(restored, restored.Variants[0], 0);
            Assert.AreEqual(setting, JsonSerializer.Deserialize<MusicHybridSettings>(tags["LOPATA_HYBRID_SETTINGS"]));
            var roles = JsonSerializer.Deserialize<JsonElement>(tags["LOPATA_HYBRID_ROLES"]);
            var i = 1;
            foreach (var role in new[] { "composition", "performance", "sound" })
            {
                Assert.AreEqual((mask & i) != 0 ? MusicFtwCatalog.Bf16 : MusicFlashCatalog.Variation,
                    roles.GetProperty(role).GetProperty("model").GetString());
                i <<= 1;
            }
        }
        Assert.Throws<InvalidDataException>(() => (defaults with { Hybrid = null }).Validate());
        Assert.Throws<InvalidDataException>(() => (defaults with { Hybrid = new(FlashSteps: 0) }).Validate());
        Assert.Throws<InvalidDataException>(() => (MusicFlashCatalog.Defaults() with { Hybrid = new() }).Validate());
    }

    [TestMethod]
    public void IntroTrimsOnlyCompleteSilentGroupsAndKeepsPickup()
    {
        const string prefix = "X:1\nK:C\n% intro\n";
        const string rest = "V: Vocal\nz8 | z8 |\nV: Ins\nC8 | D8 |\n";
        const string sung = "V: Vocal\nz7 C |\nV: Ins\nC8 |\n% verse\nV: Vocal\nCDEF|\n";
        Assert.AreEqual(prefix + sung, MusicHybridWorker.ShortenIntro(prefix + rest + rest + sung, out var removed));
        Assert.AreEqual(2, removed);
        Assert.AreEqual(prefix + sung, MusicHybridWorker.ShortenIntro(prefix + sung, out removed));
        Assert.AreEqual(0, removed);
        Assert.AreEqual("pop rock", MusicHybridWorker.CaptionFromPlan("caption: pop\n  rock\nbpm: 104"));
        Assert.AreEqual(3, MusicHybridWorker.CountCodes("0,32767,1"));
        foreach (var bad in new[] { "", "0,", "1,,2", "0,32768", "-1,1" })
            Assert.Throws<InvalidDataException>(() => MusicHybridWorker.CountCodes(bad));
    }

    [TestMethod]
    public void HybridDraftSettingsAreOnlyAdvertisedForTheirOwnVariation()
    {
        var description = JsonSerializer.SerializeToElement(AgentProjects.Describe(ScenarioNavigationCatalog.Music), AgentProtocol.Json);
        var schema = description.GetProperty("dataSchema");
        var options = schema.GetProperty("properties").GetProperty("hybrid").GetProperty("properties");
        foreach (var field in new[] { "planFtw", "performanceFtw", "soundFtw", "flashStyle", "preview", "flashSteps", "shortIntro", "studioDecoder" })
            Assert.IsTrue(options.TryGetProperty(field, out _), field);
        var routes = schema.GetProperty("allOf").EnumerateArray().Where(item =>
            !item.GetProperty("then").GetProperty("properties").TryGetProperty("hybrid", out _)).ToArray();
        Assert.HasCount(1, routes);
        Assert.AreEqual(MusicHybridCatalog.Variation, routes.Single().GetProperty("if").GetProperty("properties")
            .GetProperty("variation").GetProperty("enum")[0].GetString());
    }

    [TestMethod]
    public async Task BrokenCheckpointReportsFailedStageWithoutLoadingEngines()
    {
        using var temp = new MusicProjectTests.Files();
        var jobs = new MusicGenerationJobs(temp.Root);
        var job = jobs.Create(temp.Root, temp.Root, "Test", 1, 25, "pop", "Строка", expert: MusicHybridSettings.Defaults());
        var path = jobs.HybridRequestPath(job.Id, 0) + ".plan.json";
        await File.WriteAllTextAsync(path, "{");
        var worker = new MusicHybridWorker(temp.Root);
        var steps = new List<string>();
        worker.Step += (step, state) => steps.Add(step + state);
        await Assert.ThrowsAsync<InvalidDataException>(() => new MusicGenerationRunner(jobs, worker).RunAsync(job.Id, default));
        Assert.IsTrue(steps.Contains("1error"));
        Assert.IsFalse(steps.Contains("2running"));
        Assert.IsFalse(File.Exists(job.Variants[0].ResultPath));
        Assert.AreEqual("{", await File.ReadAllTextAsync(path));
    }
}
