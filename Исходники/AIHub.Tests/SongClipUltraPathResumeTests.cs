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
public sealed class SongClipUltraPathResumeTests
{
    private const string PreLongPathSha = "6F20D12BDC99ECEA2CDC3D96A78B661AF0BAF451D3A4262B9D3B70BBC05A6CD9";
    private const string LongPathSha = "D7E80BE6FD3D550C41F0CCDF059DAD8BF614D45787955CA24AB52E3769500F88";
    private const string Pin = "lopata-" + SongClipUltra.Worker;

    [TestMethod]
    public void PreparationChecksBothLongFilesInTheSelectedStorage()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var root = files.File("Мои модели " + new string('я', 92));
        var cards = SongClipUltraComponents.Extras(root, "RV91");
        var paths = new[] { SongClipUltraComponents.Fl2vaPath(root), SongClipUltraComponents.AdapterPath(root) };
        foreach (var card in cards) card.Files.Single().SizeBytes = 3;
        foreach (var path in paths)
        {
            Assert.IsTrue(path.Length > 260 && path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(SongClipAutomaticPreparation.NeedsDownload(cards));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3]);
        }
        Assert.IsFalse(SongClipAutomaticPreparation.NeedsDownload(cards));
        File.WriteAllBytes(paths[1], [1]);
        Assert.IsTrue(SongClipAutomaticPreparation.NeedsDownload(cards));
    }

    [TestMethod]
    [DataRow("SS12", 13265, PreLongPathSha)]
    [DataRow("RV91C", 13265, PreLongPathSha)]
    [DataRow("RG91", 13265, PreLongPathSha)]
    [DataRow("RV91", 13265, PreLongPathSha)]
    [DataRow("SS12", 14990, LongPathSha)]
    [DataRow("RV91C", 14990, LongPathSha)]
    [DataRow("RG91", 14990, LongPathSha)]
    [DataRow("RV91", 14990, LongPathSha)]
    public async Task OnlyVerifiedPreFixJobKeepsOriginalRequest(string profile, int oldSize, string oldSha)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var modelsRoot = files.File("Отдельное хранилище " + new string('м', 92));
        var settings = SongClipProject.DefaultDenoSettings() with { Deno = SongClipUltra.Create(profile, 1920, 1080) };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), "song.wav",
            "", "Fixture", "", "", settings, modelsRoot, 4)
        { Model = H3MusicRunner.ModelId, References = [], PlanningVersion = 1, DenoRevision = 1 };
        var job = Directory.CreateDirectory(store.Folder(attempt.ProjectId)).FullName;
        var audio = store.Resolve(attempt.ProjectId, attempt.Song);
        File.WriteAllBytes(audio, [1, 2, 3]);
        var cards = SongClipUltraComponents.Extras(modelsRoot, profile);
        var python = new ManagedPythonSelection(null!, PythonRuntimeProfile.Cuda126, "python.exe", "cuda:0", 0, "");
        var models = new[] { "video-h3-models", "video-h3-preview-model", "video-h3-upscale-model" }
            .Select(id => new ManagedModelArtifactCard { ModelArtifactId = id, InstallDirectory = modelsRoot }).ToArray();
        var h3 = new VideoH3Environment(python, "libs", "comfy", "timeline", "upscaler", "", "", models);
        var montage = new H3MontageEnvironment(new(h3, "motion", []), "any-song", "analysis", cards);
        var env = new SongClipDenoEnvironment(montage, "vfx", "attention", "torch");
        Task<string?> Bind() => H3MontageBinding.EnsureAsync(attempt, store, job, cards, default);
        JsonObject Request(string? preserve) => H3MontageRunner.Request(attempt, store, job, montage, env, preserve);

        var fresh = Request(await Bind());
        if (profile != "SS12")
            Assert.AreEqual(SongClipUltraComponents.Fl2vaPath(modelsRoot), fresh["ultraFl2va"]!.GetValue<string>());
        if (profile is "RG91" or "RV91")
            Assert.AreEqual(SongClipUltraComponents.AdapterPath(modelsRoot), fresh["ultraAdapter"]!.GetValue<string>());
        var current = H3MontageBinding.UltraAdapters(attempt).Single(file => file.Path == SongClipUltra.Worker);
        Assert.AreNotEqual(oldSha, current.Sha256);
        Assert.AreEqual(current.Sha256, fresh["pins"]![Pin]!.GetValue<string>());
        Assert.IsNull(await Bind());

        // Recreate both historical bindings independently of the compatibility decision.
        var song = await H3MontageBinding.HashAsync(audio, default);
        var pins = cards.OrderBy(c => c.ModelArtifactId, StringComparer.Ordinal).Select(c => new {
            c.ModelArtifactId, c.Revision, files = c.Files.OrderBy(f => f.RelativePath, StringComparer.Ordinal)
                .Select(f => new { f.RelativePath, f.SizeBytes, f.Sha256 }) });
        var binding = Path.Combine(job, "montage-input-binding.json");
        void WriteHistoricalBinding(SongClipAttempt snapshot, int size)
        {
            var adapters = H3MontageBinding.IdentityAdapters(snapshot).Select(file => file.Path == SongClipUltra.Worker
                ? new PinnedTreeFile(file.Path, size, oldSha) : file).ToArray();
            var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { attempt = snapshot, song, references = "", adapters, pins })));
            SongClipStore.Atomic(binding, new { Schema = 1, Mode = SongClipDeno.Mode, Hash = hash });
        }

        if (profile is "SS12" or "RV91C")
        {
            // Even a matching snapshot with the new motion policy cannot adopt a historical worker.
            var motion = attempt with { UltraMotionRevision = 1 };
            WriteHistoricalBinding(motion, oldSize);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                H3MontageBinding.EnsureAsync(motion, store, job, cards, default));
        }
        WriteHistoricalBinding(attempt, oldSize + 1);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(Bind);
        WriteHistoricalBinding(attempt, oldSize);
        Assert.AreEqual(oldSha, await Bind());
        var savedBinding = File.ReadAllText(binding);
        var (analysis, plan) = SongClipUltraBenchmark.SamplePlan(attempt);
        var saved = fresh.DeepClone().AsObject();
        saved["pins"]![Pin] = oldSha;
        saved["montagePlan"] = JsonSerializer.SerializeToNode(plan);
        var path = Path.Combine(job, "request.json");
        SongClipStore.Atomic(path, saved);
        var original = File.ReadAllText(path);
        File.WriteAllText(Path.Combine(job, "montage-state.json"), "{}");

        Task<SongClipMontagePlan> Resume(JsonObject request) => H3MontageRunner.PrepareWorkerRequestAsync(
            job, request, plan, analysis, false, true, default);
        var resumed = Request(await Bind());
        Assert.AreSame(plan, await Resume(resumed));
        Assert.AreEqual(original, File.ReadAllText(path));
        Assert.AreEqual(savedBinding, File.ReadAllText(binding));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Resume(fresh));
        foreach (var key in new[] { Pin, "lopata-song_clip_deno_ultra_fl.py", H3MontageBinding.LipSyncAdapterPin })
        {
            var changed = saved.DeepClone().AsObject();
            changed["pins"]![key] = key == H3MontageBinding.LipSyncAdapterPin
                ? H3MontageBinding.PreLipSyncGridSha : new string('A', 64);
            SongClipStore.Atomic(path, changed);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Resume(resumed));
        }
        File.AppendAllText(audio, "changed");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(Bind);
    }
}
