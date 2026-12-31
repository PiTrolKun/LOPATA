using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipDirectionReferenceWorkerTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyBindingRemainsReadableAndOnlyNewRequestsOptIn(bool ultra)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var settings = SongClipProject.DefaultDenoSettings();
        if (ultra) settings = settings with { Deno = SongClipUltra.Create("SS12", 1920, 1080) };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "song.wav", "", "Fixture", "", "", settings, files.Root, 4)
            { Model = H3MusicRunner.ModelId, References = [], PlanningVersion = 1, DenoRevision = 1 };
        var job = Directory.CreateDirectory(store.Folder(attempt.ProjectId)).FullName;
        var audio = store.Resolve(attempt.ProjectId, attempt.Song);
        File.WriteAllBytes(audio, [1, 2, 3]);
        var python = new ManagedPythonSelection(null!, PythonRuntimeProfile.Cuda126, "python.exe", "cuda:0", 0, "");
        var models = new[] { "video-h3-models", "video-h3-preview-model", "video-h3-upscale-model" }
            .Select(id => new ManagedModelArtifactCard { ModelArtifactId = id, InstallDirectory = files.Root }).ToArray();
        var h3 = new VideoH3Environment(python, "libs", "comfy", "timeline", "upscaler", "", "", models);
        var montage = new H3MontageEnvironment(new(h3, "motion", []), "any-song", "analysis", []);
        var env = new SongClipDenoEnvironment(montage, "vfx", "attention", "torch");
        JsonObject Request(SongClipAttempt source) => H3MontageRunner.Request(source, store, job, montage, env, null);
        var original = Request(attempt);
        Assert.IsFalse(original.ContainsKey("newDirection"));
        Assert.IsFalse(original.ContainsKey("strictReferenceIndices"));

        var song = await H3MontageBinding.HashAsync(audio, default);
        var binding = Path.Combine(job, "montage-input-binding.json");
        var active = H3MontageBinding.IdentityAdapters(attempt);
        void Record(PinnedTreeFile[] adapters)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { attempt, song, references = "", adapters, pins = Array.Empty<object>() })));
            SongClipStore.Atomic(binding, new { Schema = 1, Mode = SongClipDeno.Mode, Hash = hash });
        }
        // No release combined the old worker with the corrected RTX finisher.
        var oldWorker = new PinnedTreeFile("song_clip_montage.py", 56191, H3MontageBinding.BeforeFrameCountSha);
        var oldFinish = new PinnedTreeFile(SongClipDeno.FinishWorker, 8531,
            "04D76DB95B789F30503BDA936AEBEC60AAFDEA78B5EAF0E0E995669EA632CC83");
        foreach (var single in new[] { oldWorker, oldFinish })
        {
            Record(H3MontageBinding.WithAdapters(active, [single]));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                H3MontageBinding.EnsureAsync(attempt, store, job, [], default));
        }
        Record(H3MontageBinding.WithAdapters(active, [oldWorker, oldFinish]));
        var earlier = File.ReadAllBytes(binding);
        Assert.IsNull(await H3MontageBinding.EnsureAsync(attempt, store, job, [], default));
        CollectionAssert.AreEqual(earlier, File.ReadAllBytes(binding));
        Record(H3MontageBinding.WithAdapters(active,
            [new("song_clip_montage.py", 40149, H3MontageBinding.PreDirectionWorkerSha), oldFinish]));
        var before = File.ReadAllBytes(binding);
        Assert.IsNull(await H3MontageBinding.EnsureAsync(attempt, store, job, [], default));
        CollectionAssert.AreEqual(before, File.ReadAllBytes(binding));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            H3MontageBinding.EnsureAsync(attempt with { NewDirection = true }, store, job, [], default));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            H3MontageBinding.EnsureAsync(attempt with { Lyrics = "changed" }, store, job, [], default));

        SongClipReference[] refs = [
            SongClipDirectionReference.Create("1.png", "wardrobe", new() { Category = "appearance", Fidelity = "strict" }),
            SongClipDirectionReference.Create("2.png", "singer", new() { Role = "leadVocal", Fidelity = "strict" }),
            SongClipDirectionReference.Create("3.png", "lead", new() { Category = "lead", Fidelity = "basis" })
        ];
        var request = Request(attempt with { NewDirection = true, Reference = refs[0].File, References = refs });
        Assert.IsTrue(request["newDirection"]!.GetValue<bool>());
        CollectionAssert.AreEqual(new[] { 2 }, request["strictReferenceIndices"]!.Deserialize<int[]>());
    }
}
