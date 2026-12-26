using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipUltraTests
{
    private static SongClipAttempt Attempt(string root, SongClipDenoSettings selected) =>
        new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), "song.wav", "", "Fixture", "", "",
            SongClipProject.DefaultDenoSettings() with { Deno = selected }, root, 4)
        { Model = H3MusicRunner.ModelId, References = [], PlanningVersion = 1, DenoRevision = 1 };

    [TestMethod]
    [DataRow("SS12", false, false)]
    [DataRow("RV91C", true, false)]
    [DataRow("RG91", true, true)]
    [DataRow("RV91", true, true)]
    public void WorkerUsesOnlySelectedWeightsAndExpectedSizes(string profile, bool fl, bool adapter)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var python = new ManagedPythonSelection(null!, PythonRuntimeProfile.Cuda126, "python.exe", "cuda:0", 0, "");
        var cards = new[] { "video-h3-models", "video-h3-preview-model", "video-h3-upscale-model" }
            .Select(id => new ManagedModelArtifactCard { ModelArtifactId = id, InstallDirectory = files.Root }).ToArray();
        var h3 = new VideoH3Environment(python, "libs", "comfy", "timeline", "upscaler", "", "", cards);
        var montage = new H3MontageEnvironment(new(h3, "motion", []), "any-song", "analysis",
            SongClipUltraComponents.Extras(files.Root, profile));
        var env = new SongClipDenoEnvironment(montage, "vfx", "attention", "torch");
        foreach (var size in SongClipDeno.Sizes)
        {
            var deno = SongClipUltra.Create(profile, size.Width, size.Height, SongClipLipSync.Enhanced);
            var attempt = Attempt(files.Root, deno);
            H3MontageRunner.ValidateSettings(attempt);
            var req = H3MontageRunner.Request(attempt, store, files.Root, montage, env);
            Assert.AreEqual(profile, req["ultraProfile"]!.GetValue<string>());
            Assert.IsNull(req["pins"]![SongClipUltraMotion.RevisionPin]);
            var fresh = SongClipDeno.ForNewAttempt(attempt);
            var revised = montage with { Cards = SongClipUltraComponents.Extras(files.Root, profile, fresh.UltraImprovementRevision) };
            var active = H3MontageRunner.Request(fresh, store, files.Root, revised, env);
            Assert.AreEqual(profile is "SS12" or "RV91C" ? "1" : null,
                active["pins"]![SongClipUltraMotion.RevisionPin]?.GetValue<string>());
            active["pins"]!.AsObject().Remove(SongClipUltraMotion.RevisionPin);
            var activePins = active["pins"]!.AsObject();
            Assert.AreEqual(profile != "RV91C", activePins.Remove(SongClipUltraImprovements.RevisionPin));
            Assert.AreEqual(adapter, activePins.Remove(SongClipUltraImprovements.WasId));
            Assert.AreEqual(adapter, active.Remove("ultraWas"));
            Assert.AreEqual(profile == "RV91", activePins.Remove(SongClipUltraImprovements.RestoreId));
            Assert.AreEqual(profile == "RV91", active.Remove("ultraRestore"));
            foreach (var script in H3MontageBinding.UltraAdapters(fresh).Where(pin => pin.Path.StartsWith("song_clip_ultra3", StringComparison.Ordinal)))
            {
                var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Tools", script.Path));
                Assert.AreEqual(script.Sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)));
                Assert.AreEqual(script.Sha256, activePins["lopata-" + script.Path]!.GetValue<string>());
                activePins.Remove("lopata-" + script.Path);
            }
            Assert.IsTrue(System.Text.Json.Nodes.JsonNode.DeepEquals(req, active));
            Assert.AreEqual(1, req["ultraRevision"]!.GetValue<int>());
            Assert.AreEqual(11, req["steps"]!.GetValue<int>());
            Assert.AreEqual(size.Width < size.Height ? 1152 : 2048, req["width"]!.GetValue<int>());
            Assert.AreEqual(size.Width < size.Height ? 1920 : 1080, req["outputHeight"]!.GetValue<int>());
            Assert.AreEqual(size.Width, req["deno"]!["width"]!.GetValue<int>());
            Assert.AreEqual(size.Height, req["deno"]!["height"]!.GetValue<int>());
            Assert.AreEqual("enhanced", req["deno"]!["lipSync"]!.GetValue<string>());
            Assert.IsNull(req["deno"]!["codecOpsd"]);
            Assert.IsNull(req["deno"]!["situationalTurbo"]);
            Assert.AreEqual(fl, req.ContainsKey("ultraFl2va"));
            Assert.AreEqual(adapter, req.ContainsKey("ultraAdapter"));
            Assert.AreEqual(profile, req["pins"]!["lopata-ultra-profile"]!.GetValue<string>());
            foreach (var script in H3MontageBinding.UltraAdapters(attempt))
            {
                Assert.AreEqual(script.Sha256, req["pins"]!["lopata-" + script.Path]!.GetValue<string>());
                var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Tools", script.Path));
                Assert.AreEqual(script.Sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)));
            }
            Assert.IsTrue(H3DenoMemory.IsRenderer(SongClipUltra.Worker));
            Assert.IsNotNull(SongClipLivePreview.WorkerArguments(files.Root, SongClipUltra.Worker, null, "request.json"));
            Assert.IsFalse(SongClipDenoCodecOpsd.Eligible(attempt with { References = [
                new("a.png", "performer", "A"), new("b.png", "performer", "B"), new("c.png", "performer", "C")] }));
        }
    }

    [TestMethod]
    public void NoFallbackOrMismatchedResume()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var valid = SongClipUltra.Create("RV91", 2160, 3840);
        var original = Attempt(files.Root, valid);
        store.EnsureAttemptSnapshot(original);
        var changed = original with { Settings = original.Settings with { Deno = valid with { UltraProfile = "SS12" } } };
        Assert.ThrowsExactly<InvalidDataException>(() => store.EnsureAttemptSnapshot(changed));
        foreach (var altered in new[] { valid with { UltraRevision = 2 }, valid with { UltraProfile = "P7" },
            valid with { Quality = DenoQuality.Primary }, valid with { SituationalTurbo = true }, valid with { Turbo = false } })
            Assert.ThrowsExactly<InvalidDataException>(() => H3MontageRunner.ValidateSettings(Attempt(files.Root, altered)));
        var legacy = Attempt(files.Root, new() { LipSync = SongClipLipSync.Gentle });
        Assert.DoesNotContain("Ultra", JsonSerializer.Serialize(legacy));
        Assert.IsEmpty(H3MontageBinding.UltraAdapters(legacy));
    }

    [TestMethod]
    public async Task SampleIsIsolatedAndHasOneValidatedSlot()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(store.Folder(id));
        var test = await SongClipUltraBenchmark.CreateAttemptAsync(store, id, files.Root, 4, 1920, 1080, CancellationToken.None);
        H3MontageRunner.ValidateSettings(test);
        Assert.AreEqual("SS12", test.Settings.Deno!.UltraProfile);
        var plan = await test.ApprovedScript!.ValidateAsync(test, store, CancellationToken.None);
        Assert.AreEqual(4.375, plan.Shots.Single().DurationSeconds);
        Assert.IsFalse(File.Exists(store.Resolve(id, "project.json")));
        Assert.AreEqual(44 + 140000 * 4, new FileInfo(store.Resolve(id, test.Song)).Length);
    }

    [TestMethod]
    public void EstimateScalesOnlyRepeatedWorkAndRejectsCachedSamples()
    {
        var facts = new { ultraProfile = "SS12", ultraRevision = 1, frames = 105, ultraSetupSeconds = 12d,
            ultraSceneSeconds = 100d, ultraModelLoadSeconds = 20d, ultraAssemblySeconds = 4d };
        var measure = SongClipUltraBenchmark.FromReceipt(JsonSerializer.SerializeToElement(facts), 125, 120, 3840, 2160, "test", "cuda:0");
        Assert.AreEqual(125d, measure.Predict("SS12", 4.375), .001);
        Assert.AreEqual(16 + 20 + 80 * 124d / 107 + 9 * 4.46 / 4.375,
            measure.Predict("SS12", 4.46, [new(1, 0, 4.46)]), .001);
        foreach (var (profile, factor) in SongClipUltra.Profiles.Zip(new[] { 1, 1.274, 1.335, 1.532 }))
            Assert.AreEqual(16 + 200 * factor + 18, measure.Predict(profile, 8.75, [new(1, 0, 4.375), new(2, 4.375, 8.75)]), .001);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipUltraBenchmark.FromReceipt(
            JsonSerializer.SerializeToElement(facts with { ultraSceneSeconds = 0d }), 125, 120, 3840, 2160, "test", "cuda:0"));
    }
}
