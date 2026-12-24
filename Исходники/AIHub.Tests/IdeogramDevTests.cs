using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class IdeogramDevTests
{
    private static ImageGenerationRequest Request(string dir) =>
        new(Guid.NewGuid().ToString("N"), "ideogram46-realism", "Вывеска", 1024, 1024, [42], dir, dir);

    [TestMethod]
    public void OnlyRealismIsRegisteredWithoutGemmaOrMagicPrompt()
    {
        var dir = Directory.CreateTempSubdirectory("ideogram-cards-");
        try
        {
            using var preparation = new ImageGenerationInstallation(new ManagedModelLibraryStore(dir.FullName));
            var profile = ImageGenerationCatalog.Manifest.Models.Single(m => IdeogramSession.Supports(m.Id));
            Assert.AreEqual("ideogram46-realism", profile.Id);
            Assert.IsFalse(preparation.Register(dir.FullName, profile.Id)
                .Any(c => c.ModelArtifactId is ManagedModelCatalog.LetItOutArtifactId or "generation-ideogram46-magic"));
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void NativeLimitsAndOtherProfiles()
    {
        foreach (var (w,h) in new[] { (4096,4096), (8192,2048), (2048,8192), (3840,2160), (2160,3840), (256,1536) })
        {
            ImageGenerationCatalog.Validate(Request("") with { Width = w, Height = h });
            CollectionAssert.Contains(IdeogramSizes.Options(w,h).ToList(), (w,h));
        }
        CollectionAssert.Contains(IdeogramSizes.Options(1024,576).ToList(), (3840,2160));
        CollectionAssert.Contains(IdeogramSizes.Options(1024,256).ToList(), (8192,2048));
        foreach (var (w,h) in new[] { (4112,4096), (8192,2064), (8192,1024), (8208,1600), (256,1552), (1025,768) })
            Assert.Throws<ArgumentException>(() => ImageGenerationCatalog.Validate(Request("") with { Width = w, Height = h }));
        foreach (var m in ImageGenerationCatalog.Manifest.Models.Where(m => IdeogramSession.Supports(m.Id)))
            ImageGenerationCatalog.Validate(Request("") with { ModelId = m.Id, Width = 4096, Height = 4096 });
        Assert.AreEqual((4096,4096), IdeogramSizes.Fit(1,1,8192));
        Assert.AreEqual((1536,256), IdeogramSizes.Fit(6,1,1024));
        Assert.AreEqual("1:4", IdeogramSizes.Label(2048,8192));
        foreach (var ratio in IdeogramSizes.Ratios)
        {
            var sizes = IdeogramSizes.Options(ratio.Width,ratio.Height).ToArray();
            Assert.IsTrue(sizes.Length > 0 && sizes.All(s => IdeogramSizes.Valid(s.Width,s.Height)));
            Assert.AreEqual(sizes.Length, sizes.Distinct().Count());
        }
    }

    [TestMethod]
    public void HistoryNamesSurviveWithoutMakingRetiredProfilesRunnable()
    {
        foreach (var id in new[] { "ideogram46-dev", "ideogram46-turbotime", "ideogram46-distill",
            "ideogram46-distill4", "ideogram46-dmd2", "ideogram46-fusion" })
        {
            Assert.IsFalse(ImageGenerationCatalog.IsAvailable(id));
            Assert.IsFalse(IdeogramSession.Supports(id));
            StringAssert.StartsWith(ImageGenerationCatalog.DisplayName(id), "Ideogram 4.6");
            Assert.AreEqual("Generation.ModelUnavailable", Assert.ThrowsExactly<InvalidOperationException>(() =>
                ImageGenerationCatalog.Validate(Request("") with { ModelId = id })).Message);
        }
        foreach (var suffix in new[] { "magic", "turbotime", "distill", "dmd2", "fusion" })
        {
            var artifact = "generation-ideogram46-" + suffix;
            Assert.IsTrue(ImageGenerationCatalog.IsRetiredArtifact(artifact));
            Assert.IsFalse(ImageGenerationCatalog.Manifest.Artifacts.Any(a => a.Id == artifact));
        }
        Assert.IsFalse(ImageGenerationCatalog.IsRetiredArtifact("generation-ideogram46-realism"));
    }

    [TestMethod]
    public void RealismChecksDirectReferencesBeforeStartingWorker()
    {
        var req = Request("");
        ImageGenerationCatalog.Validate(req);
        var missing = Assert.ThrowsExactly<FileNotFoundException>(() =>
            ImageGenerationCatalog.Validate(req with { ReferenceImages = ["direct.png"] }));
        Assert.AreEqual("Generation.Ideogram.ReferenceMissing", missing.Message);
        var excess = Assert.ThrowsExactly<ArgumentException>(() =>
            ImageGenerationCatalog.Validate(req with { ReferenceImages = ["1.png", "2.png", "3.png"] }));
        Assert.AreEqual("Generation.Ideogram.ReferenceLimit", excess.Message);
    }

    [TestMethod]
    public async Task FailedWorkerStartReleasesWarmupIndicator()
    {
        var resident = new ImageGenerationResident();
        var loading = new List<bool>();
        try
        {
            // Missing runtime cards make preparation fail before any process starts.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                resident.IdeogramAsync(Request(""), [], 0, null, loading.Add, default));
            CollectionAssert.AreEqual(new[] { true, false }, loading);
        }
        finally { await resident.RetireAsync(); }
    }

    [TestMethod]
    public async Task WorkerAcknowledgesEveryStepAndTheFinishedFile()
    {
        var seen = new List<int>();
        await IdeogramSession.ReadReplyAsync(new StringReader("step 0\nstep 1\nstep 2\nok\n"), 2, seen.Add, default);
        await IdeogramSession.ReadReplyAsync(new StringReader("ok\n"), 0, seen.Add, default);
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, seen);
        foreach (var reply in new[] { "ok\n", "step 0\nstep 2\n", "step 0\nstep 1\nstep 2\n", "other\n" })
            await Assert.ThrowsAsync<BackgroundOperationFailedException>(() =>
                IdeogramSession.ReadReplyAsync(new StringReader(reply), 2, null, default));
        var oom = await Assert.ThrowsAsync<BackgroundOperationFailedException>(() =>
            IdeogramSession.ReadReplyAsync(new StringReader("step 0\noom\n"), 2, null, default));
        Assert.AreEqual("Generation.Ideogram.OutOfMemory", oom.Message);
        using var replies = new StringReader("reference_error\nstep 0\nstep 1\nok vram\n");
        var attachment = await Assert.ThrowsAsync<BackgroundOperationFailedException>(() =>
            IdeogramSession.ReadReplyAsync(replies, 1, null, default));
        Assert.AreEqual("Generation.Ideogram.ReferenceUnreadable", attachment.Message);
        Assert.AreEqual(ImageGenerationGpuPlacement.Vram, await IdeogramSession.ReadReplyAsync(replies, 1, null, default));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            IdeogramSession.ReadReplyAsync(new StringReader("ok\n"), 0, null, new CancellationToken(true)));
    }

    [TestMethod]
    [DataRow("ok hybrid", "Hybrid", JsonValueKind.True)]
    [DataRow("ok vram", "Vram", JsonValueKind.False)]
    [DataRow("ok", null, JsonValueKind.Null)]
    public async Task PlacementBelongsToTheCompletedFrame(string reply, string? expected, JsonValueKind offload)
    {
        var actual = await IdeogramSession.ReadReplyAsync(new StringReader($"step 0\nstep 1\n{reply}\n"), 1, null, default);
        Assert.AreEqual(expected, actual?.ToString());
        var receipt = new ImageGenerationRuntimeReceipt(null, "ComfyUI", "revision", "cuda:0", IdeogramSession.RuntimeId)
            { Placement = actual?.ToString() };
        var fields = ImageGenerationMetadata.Create(Request(""), 0, DateTimeOffset.UtcNow, receipt);
        using var metadata = JsonDocument.Parse(fields["LOPATA"]);
        Assert.AreEqual(offload, metadata.RootElement.GetProperty("OffloadToCpu").ValueKind);
        Assert.AreEqual(expected, metadata.RootElement.GetProperty("Runtime").GetProperty("Placement").GetString());
    }

    [TestMethod, TestCategory("Live")]
    public async Task DirectProfilesLive()
    {
        const string modelId = "ideogram46-realism";
        var root = Environment.GetEnvironmentVariable("LOPATA_IDEOGRAM_TEST_ROOT");
        var output = Environment.GetEnvironmentVariable("LOPATA_IDEOGRAM_TEST_OUTPUT");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(output)) Assert.Inconclusive("Opt-in local test");
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(output), modelId + "-" + Guid.NewGuid().ToString("N"))).FullName;
        await EngineSetService.Shared.InitializeAsync();
        using var preparation = new ImageGenerationInstallation();
        var large = Environment.GetEnvironmentVariable("LOPATA_IDEOGRAM_TEST_LARGE") == "1";
        var references = Environment.GetEnvironmentVariable("LOPATA_IDEOGRAM_TEST_REFERENCES") == "1";
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(large ? 25 : 8));
        var request = Request(dir) with { ModelsRoot = root, EngineSetId = EngineSetSelection.ActiveId,
            ModelId = modelId, Prompt = "Красное яблоко на зелёной тарелке. Белый фон." };
        var cards = await preparation.PrepareAsync(root, request.ModelId, false, null, deadline.Token);
        var resident = new ImageGenerationResident();
        var starts = 0;
        var steps = new List<(string, int)>();
        var worker = new ImageGenerationNativeWorker(null, resident,
            active => { if (active) starts++; }, (id, step) => steps.Add((id, step)));
        try
        {
            // Reuse the same process after a high-memory frame. The second
            // request must not inherit the first request's memory policy.
            var original = await DrawAsync("42", 42, large ? 3840 : 1024, request.Prompt);
            if (references)
            {
                const string prompt = "Поставь предмет с референса вместе с тарелкой на деревянный стол в уютной кухне. Сохрани их цвет и форму.";
                var placed = await DrawAsync("43-ref", 43, 1024, prompt, original);
                // Simulate losing a copy between host validation and opening it in the warm worker.
                var invalid = request with { ReferenceImages = [Path.Combine(dir, "потерянный файл.png")] };
                var unexpected = Path.Combine(dir, "unexpected.png");
                var failure = await Assert.ThrowsAsync<BackgroundOperationFailedException>(() =>
                    worker.GenerateWithReceiptAsync(invalid, 0, cards, "", unexpected, deadline.Token));
                Assert.AreEqual("Generation.Ideogram.ReferenceUnreadable", failure.Message);
                Assert.IsFalse(File.Exists(unexpected));
                Assert.HasCount(0, steps);
                await DrawAsync("44-two", 44, 1024, "Покажи обе тарелки рядом на столе.", original, placed);
                await DrawAsync("43-control", 43, 1024, prompt);
            }
            else await DrawAsync("43", 43, 1024, request.Prompt);
            Assert.AreEqual(1, starts);

            async Task<string> DrawAsync(string name, long seed, int side, string prompt, params string[] paths)
            {
                var image = Path.Combine(dir, name + ".png");
                var run = request with
                {
                    Seeds = [seed], Id = Guid.NewGuid().ToString("N"), Width = side, Height = side,
                    Prompt = prompt, ReferenceImages = paths
                };
                ImageGenerationCatalog.Validate(run);
                var receipt = await worker.GenerateWithReceiptAsync(run, 0, cards, "", image, deadline.Token);
                Assert.IsTrue(receipt?.Placement is "Hybrid" or "Vram");
                var fields = ImageGenerationMetadata.Create(run, 0, DateTimeOffset.Now, receipt);
                using var metadata = JsonDocument.Parse(fields["LOPATA"]);
                Assert.AreEqual(paths.Length, metadata.RootElement.GetProperty("ReferenceImageCount").GetInt32());
                Assert.IsFalse(fields["LOPATA"].Contains(Path.GetFileName(dir), StringComparison.Ordinal));
                PngMetadataWriter.Write(image, fields, deadline.Token);
                Assert.IsTrue(ImageGenerationRuntime.IsValidImage(image, run));
                CollectionAssert.AreEqual(Enumerable.Range(0, 1 + ImageGenerationCatalog.Get(run.ModelId).Steps)
                    .Select(n => (run.Id, n)).ToList(), steps);
                steps.Clear();
                return image;
            }
        }
        finally { await resident.RetireAsync(); }
    }
}
