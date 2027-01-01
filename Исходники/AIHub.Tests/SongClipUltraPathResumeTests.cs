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
    private const string MotionSha = "E96DF480C55E09CE42385F4A890FD1DF7C68F99BE747D35A724D8669718A5C25";
    private const string Mask = "song_clip_deno_ultra_mask.py";
    private const string PriorMaskSha = "8C03DCF0CE493186871837B0EB45562DD6D62BF3DC9AE8830972FED846350108";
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
    [DataRow("SS12", 18673, MotionSha)]
    [DataRow("RV91C", 18673, MotionSha)]
    [DataRow("RG91", 18673, MotionSha)]
    [DataRow("RV91", 18673, MotionSha)]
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
        Task<PinnedTreeFile[]?> Bind() => H3MontageBinding.EnsureAsync(attempt, store, job, cards, default);
        JsonObject Request(PinnedTreeFile[]? preserve) => H3MontageRunner.Request(attempt, store, job, montage, env, preserve);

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
        void WriteHistoricalBinding(SongClipAttempt snapshot, int size, int? priorMaskSize = null, int? montageSize = null)
        {
            var adapters = H3MontageBinding.IdentityAdapters(snapshot).Select(file => file.Path switch
            {
                SongClipDeno.FinishWorker when montageSize != null => new PinnedTreeFile(file.Path, 8531,
                    "04D76DB95B789F30503BDA936AEBEC60AAFDEA78B5EAF0E0E995669EA632CC83"),
                "song_clip_montage.py" when montageSize is int bytes =>
                    new PinnedTreeFile(file.Path, bytes, H3MontageBinding.PreScopedStyleWorkerSha),
                SongClipUltra.Worker when size != 0 => new PinnedTreeFile(file.Path, size, oldSha),
                Mask when priorMaskSize is int length => new PinnedTreeFile(file.Path, length, PriorMaskSha),
                _ => file
            }).ToArray();
            var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { attempt = snapshot, song, references = "", adapters, pins })));
            SongClipStore.Atomic(binding, new { Schema = 1, Mode = SongClipDeno.Mode, Hash = hash });
        }

        if (profile == "RV91" && oldSha == MotionSha)
        {
            var rv = attempt with { UltraImprovementRevision = 1, NewDirection = true };
            var extras = SongClipUltraComponents.Extras(modelsRoot, profile, 1);
            var rvPins = extras.OrderBy(c => c.ModelArtifactId, StringComparer.Ordinal).Select(c => new {
                c.ModelArtifactId, c.Revision, files = c.Files.OrderBy(f => f.RelativePath, StringComparer.Ordinal)
                    .Select(f => new { f.RelativePath, f.SizeBytes, f.Sha256 }) });
            Task<PinnedTreeFile[]?> ResumeVovr() => H3MontageBinding.EnsureAsync(rv, store, job, extras, default);
            void Previous(int files, PinnedTreeFile? forecast = null)
            {
                var old = H3MontageBinding.BeforeRestoreCleanup.Take(files).ToArray();
                if (forecast != null) old = [.. old, forecast];
                var adapters = H3MontageBinding.WithAdapters(H3MontageBinding.IdentityAdapters(rv), old);
                var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                    new { attempt = rv, song, references = "", adapters, pins = rvPins })));
                SongClipStore.Atomic(binding, new { Schema = 1, Mode = SongClipDeno.Mode, Hash = hash });
            }
            foreach (var forecast in new[] {
                new PinnedTreeFile("song_clip_ultra3_forecast.py", 9796,
                    "43662785C484856C5A32F3D89898B5D235E6C72672EA08C848C91F6DFF6E497F"),
                new PinnedTreeFile("song_clip_ultra3_forecast.py", 10659,
                    "8A16846E9E30476FFA321B1B80987BBA746C11850D5BFCFC710A888DBD51B81B") })
            foreach (int count in new[] { 0, 3 })
            {
                Previous(count, forecast);
                var historicalPins = await ResumeVovr();
                Assert.AreEqual(count + 1, historicalPins!.Length);
                var resumedPayload = H3MontageRunner.Request(rv, store, job, montage, env, historicalPins);
                Assert.AreEqual(forecast.Sha256,
                    resumedPayload["pins"]!["lopata-song_clip_ultra3_forecast.py"]!.GetValue<string>());
            }
            Previous(2, H3MontageBinding.BeforeForecastCleanup);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(ResumeVovr);
            Previous(2);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(ResumeVovr);
            Previous(3);
            var verified = await ResumeVovr();
            Assert.AreEqual(3, verified!.Length);
            var payload = H3MontageRunner.Request(rv, store, job, montage, env, verified);
            foreach (var file in verified)
                Assert.AreEqual(file.Sha256, payload["pins"]!["lopata-" + file.Path]!.GetValue<string>());
        }

        if (profile is "SS12" or "RV91C")
        {
            var motion = attempt with { UltraMotionRevision = 1 };
            WriteHistoricalBinding(motion, oldSize);
            Task<PinnedTreeFile[]?> BindMotion() => H3MontageBinding.EnsureAsync(motion, store, job, cards, default);
            if (oldSha == MotionSha) Assert.AreEqual(MotionSha, (await BindMotion())!.Single().Sha256);
            else await Assert.ThrowsExactlyAsync<InvalidDataException>(BindMotion);
        }
        // A pre-fix mask must never grant a new director access to a pre-direction worker.
        var directed = attempt with { NewDirection = true, UltraMotionRevision = profile is "SS12" or "RV91C" ? 1 : 0 };
        Task<PinnedTreeFile[]?> BindDirected() => H3MontageBinding.EnsureAsync(directed, store, job, cards, default);
        if (profile == "RG91" && oldSha == MotionSha)
        {
            WriteHistoricalBinding(directed, 0, montageSize: 48406);
            Assert.IsNull(await BindDirected());
            await Assert.ThrowsExactlyAsync<InvalidDataException>(Bind);
            File.WriteAllBytes(audio, [1, 2, 4]);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(BindDirected);
            File.WriteAllBytes(audio, [1, 2, 3]);
            WriteHistoricalBinding(directed, 0, montageSize: 48407);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(BindDirected);
        }
        WriteHistoricalBinding(directed, oldSize, 3384);
        if (oldSha == MotionSha)
        {
            var both = (await BindDirected())!;
            CollectionAssert.AreEquivalent(new[] { MotionSha, PriorMaskSha }, both.Select(pin => pin.Sha256).ToArray());
            WriteHistoricalBinding(directed, oldSize);
            Assert.AreEqual(MotionSha, (await BindDirected())!.Single().Sha256);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(Bind);
            WriteHistoricalBinding(directed, oldSize + 1);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(BindDirected);
            WriteHistoricalBinding(directed, oldSize, 3385);
            await Assert.ThrowsExactlyAsync<InvalidDataException>(BindDirected);
        }
        else await Assert.ThrowsExactlyAsync<InvalidDataException>(BindDirected);
        WriteHistoricalBinding(directed, 0, 3385);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(BindDirected);
        WriteHistoricalBinding(directed, 0, 3384);
        var maskOnly = (await BindDirected())!.Single();
        Assert.AreEqual(Mask, maskOnly.Path);
        Assert.AreEqual(PriorMaskSha, maskOnly.Sha256);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(Bind);
        WriteHistoricalBinding(attempt, oldSize, 3384);
        var historical = Request(await Bind());
        Assert.AreEqual(oldSha, historical["pins"]![Pin]!.GetValue<string>());
        Assert.AreEqual(PriorMaskSha, historical["pins"]!["lopata-" + Mask]!.GetValue<string>());
        Assert.AreNotEqual(PriorMaskSha, fresh["pins"]!["lopata-" + Mask]!.GetValue<string>());
        WriteHistoricalBinding(attempt, oldSize + 1);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(Bind);
        WriteHistoricalBinding(attempt, oldSize);
        Assert.AreEqual(oldSha, (await Bind())!.Single().Sha256);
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
        foreach (var key in new[] { Pin, "lopata-" + Mask, "lopata-song_clip_deno_ultra_fl.py", H3MontageBinding.LipSyncAdapterPin })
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
