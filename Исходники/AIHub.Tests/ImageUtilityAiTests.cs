using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoPreparation;
using Lopata.Collection;

namespace AIHub.Tests;

[TestClass]
public sealed class ImageUtilityAiTests
{
    [TestMethod]
    public void NcnnPhotographicWeightsRejectUnsupportedScale()
    {
        Assert.Throws<ImageUtilityException>(() => Arguments("real-esrgan", new() { ["scale"] = "2" }));
        var anime = Arguments("real-esrgan", new() { ["model"] = "realesr-animevideov3", ["scale"] = "2" });
        CollectionAssert.Contains(anime.ToArray(), "realesr-animevideov3");
    }

    [TestMethod]
    public void CuganRejectsMissingWeightCombinations()
    {
        Assert.Throws<ImageUtilityException>(() => Arguments("real-cugan", new() { ["model"] = "models-pro", ["scale"] = "4" }));
        Assert.Throws<ImageUtilityException>(() => Arguments("real-cugan", new() { ["scale"] = "3", ["noise"] = "1" }));
        Assert.Throws<ImageUtilityException>(() => Arguments("real-cugan", new() { ["model"] = "models-nose" }));
        var valid = Arguments("real-cugan", new() { ["model"] = "models-nose", ["noise"] = "0" });
        CollectionAssert.Contains(valid.ToArray(), System.IO.Path.Combine("C:\\native", "models-nose"));
    }

    [TestMethod]
    public void MultiGpuUsesArgumentListValuesAndValidatesCardinality()
    {
        var settings = new Dictionary<string, string> { ["device"] = "0,1", ["tile"] = "64,128", ["threads"] = "1:2,2:2", ["tta"] = "true" };
        var args = Arguments("real-esrgan", settings);
        CollectionAssert.Contains(args.ToArray(), "0,1");
        CollectionAssert.Contains(args.ToArray(), "-x");
        CollectionAssert.Contains(args.ToArray(), "C:\\image inputs\\input.png");
        settings["tile"] = "64";
        Assert.Throws<ImageUtilityException>(() => Arguments("real-esrgan", settings));
        Assert.Throws<ImageUtilityException>(() => Arguments("real-esrgan", new() { ["threads"] = "1:2 & calc:2" }));
    }

    [TestMethod]
    public void EverySelectableAiMethodHasPinnedArtifactsAndValidDefaults()
    {
        foreach (var method in ImageUtilityCatalog.Methods.Where(method => method.IsAi).Select(method => method.Id))
        {
            var artifacts = ImageUtilityAiCatalog.CreateCards(method, Path.GetTempPath());
            Assert.IsNotEmpty(artifacts);
            Assert.IsTrue(artifacts.All(card => card.Files.Count > 0));
            foreach (var file in artifacts.SelectMany(a => a.Files))
            {
                Assert.AreEqual(64, file.Sha256.Length);
                Assert.IsTrue(file.Sha256.All(Uri.IsHexDigit));
                Assert.IsGreaterThan(0L, file.SizeBytes);
                Assert.StartsWith("https://", file.SourceUrl);
            }
            var defaults = ImageUtilityAiCatalog.Settings(method).ToDictionary(s => s.Key, s => s.DefaultValue);
            if (method is "real-esrgan" or "real-cugan") Assert.IsNotEmpty(Arguments(method, defaults));
        }
        CollectionAssert.AreEquivalent(new[] { "scale-2", "scale-3", "scale-4", "scale-8" },
            ImageUtilityAiCatalog.Artifacts.Single(a => a.MethodId == "swinir").Files
                .Where(f => f.Purpose.StartsWith("scale-", StringComparison.Ordinal)).Select(f => f.Purpose).ToArray());
    }

    [TestMethod]
    public void RealismReusesGenerationArtifactsAndDoesNotClaimConversion()
    {
        const string id = IdeogramSession.ModelId;
        var cards = ImageUtilityAiCatalog.CreateCards(id, Path.GetTempPath());
        var components = ImageGenerationCatalog.Get(id).Components;
        CollectionAssert.AreEquivalent(components.Append(VideoH3RuntimeCatalog.Id).Append(VideoH3RuntimeCatalog.MaintenanceId).ToArray(),
            cards.Select(card => card.ModelArtifactId).ToArray());
        Assert.IsTrue(cards.All(card => ImageUtilityAiService.UsesArtifact(id, card.ModelArtifactId)));
        Assert.IsFalse(ImageUtilityAiService.UsesArtifact(id, "real-esrgan"));
        var options = new ImageUtilityOptions { MethodId = id, Parameters = new() { ["prompt"] = "private instruction" } };
        var method = ImageUtilityCatalog.GetMethod(id);
        var facts = ImageUtilityProvenance.Create(options, method);
        CollectionAssert.AreEquivalent(components, facts.Models.Select(model => model.Id).ToArray());
        foreach (var model in facts.Models)
            Assert.AreEqual(cards.Single(c => c.ModelArtifactId == model.Id).Revision, model.Revision);
        Assert.IsFalse(facts.Json().Contains(options.Parameters["prompt"], StringComparison.Ordinal));
        options.FormatOnly = true;
        Assert.IsEmpty(ImageUtilityProvenance.Create(options, method).Models);
    }

    [TestMethod]
    public void RealismRedrawUsesOriginalPixelsAndFittedSizeWithOptionalPrompt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var ai = new ImageUtilityAiService(new ManagedModelLibraryStore(files.File("state")));
        ai.ConfigureStorage(files.Root);
        var input = files.File("исходный файл.png");
        var output = files.File("output.png");
        using var bitmap = new SkiaSharp.SKBitmap(64, 36);
        bitmap.Erase(SkiaSharp.SKColors.Red);
        using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(input, png.ToArray());
        var parameters = new Dictionary<string, string>
        {
            ["target-width"] = "1920", ["target-height"] = "1080", ["prompt"] = "  Сохрани цвет.  "
        };
        var request = ai.RealismRequest(input, output, parameters);
        Assert.AreEqual(IdeogramSession.ModelId, request.ModelId);
        Assert.AreEqual("Сохрани цвет.", request.Prompt);
        CollectionAssert.AreEqual(new[] { input }, request.ReferenceImages);
        Assert.IsNull(request.Initialization);
        Assert.AreEqual(IdeogramSizes.Fit(1920, 1080, 1920), (request.Width, request.Height));
        parameters["prompt"] = " ";
        parameters["target-width"] = parameters["target-height"] = "7680";
        var large = ai.RealismRequest(input, output, parameters);
        Assert.AreEqual((4096, 4096), (large.Width, large.Height));
        Assert.IsFalse(string.IsNullOrWhiteSpace(large.Prompt));
        parameters["target-height"] = "100";
        var error = Assert.Throws<ImageUtilityException>(() => ai.RealismRequest(input, output, parameters));
        Assert.AreEqual("ImageUtility.Ai.RealismAspect", error.MessageKey);
    }

    [TestMethod, TestCategory("Live"), DoNotParallelize]
    public async Task RealismAppleLive()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_IDEOGRAM_TEST_ROOT");
        var output = Environment.GetEnvironmentVariable("LOPATA_IDEOGRAM_TEST_OUTPUT");
        var source = Environment.GetEnvironmentVariable("LOPATA_IDEOGRAM_TEST_APPLE");
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(output) || string.IsNullOrWhiteSpace(source))
            Assert.Inconclusive("Optional local Realism utility test with an existing apple PNG.");
        Assert.IsTrue(Path.IsPathFullyQualified(source) && File.Exists(source));
        var original = File.ReadAllBytes(source);
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetFullPath(output), "utility-realism-" + Guid.NewGuid().ToString("N"))).FullName;
        var previousCollection = Environment.GetEnvironmentVariable("LOPATA_COLLECTION_TEST_ROOT");
        Environment.SetEnvironmentVariable("LOPATA_COLLECTION_TEST_ROOT", Path.Combine(dir, "collection"));
        try
        {
            await EngineSetService.Shared.InitializeAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            using var ai = new ImageUtilityAiService();
            ai.ConfigureStorage(root);
            var processor = new ImageUtilityProcessor(ai: ai);
            var input = await processor.InspectAsync(source, deadline.Token);
            Assert.AreEqual("PNG", input.Format);
            Assert.AreEqual(1, input.Frames);
            var item = new ImageUtilityItem { Source = source, DisplayName = Path.GetFileName(source) };
            var job = new ImageUtilityJob
            {
                Options = new()
                {
                    MethodId = IdeogramSession.ModelId, Preset = 720, Format = "png", ExportFolder = dir,
                    Parameters = new() { ["prompt"] = "Поставь яблоко с референса на зелёной тарелке на деревянный стол в уютной кухне. Сохрани цвет и форму яблока." }
                },
                Items = [item]
            };
            var queue = new ImageUtilityQueue(processor, new ImageUtilityStore(Path.Combine(dir, "state")));
            await ai.RunBatchAsync(queue, job, null, deadline.Token);
            Assert.IsTrue(job.Finished);
            Assert.AreEqual(ImageUtilityItemStatus.Completed, item.Status, item.ErrorKey + " " + item.Error);
            Assert.AreEqual(1, item.Attempts);
            Assert.IsNotNull(item.OutputPath);
            Assert.AreNotEqual(source, item.OutputPath);
            Console.WriteLine(item.OutputPath);
            var result = await processor.InspectAsync(item.OutputPath, deadline.Token);
            Assert.AreEqual("PNG", result.Format);
            Assert.AreEqual(ImageUtilityDimensions.Calculate(input.Width, input.Height, 720), (result.Width, result.Height));
            Assert.AreEqual("image-utility/resize/" + IdeogramSession.ModelId, CollectionOriginReader.Read(item.OutputPath)?.Scenario);
            CollectionAssert.AreEqual(original, File.ReadAllBytes(source));
        }
        finally { Environment.SetEnvironmentVariable("LOPATA_COLLECTION_TEST_ROOT", previousCollection); }
    }

    [TestMethod]
    public void KandinskyUsesPinnedImageWeightsAndTheSharedRuntimeWithoutVideoWeights()
    {
        const string method = ImageUtilityAiCatalog.Kandinsky;
        var cards = ImageUtilityAiCatalog.CreateCards(method, System.IO.Path.GetTempPath());
        CollectionAssert.AreEquivalent(new[] { method, "kandinsky-vsr-2-runtime", "song-clip-deno-sol-torch" },
            cards.Select(card => card.ModelArtifactId).ToArray());
        var model = cards.Single(card => card.ModelArtifactId == method);
        Assert.AreEqual("image-sr-wheel", model.Files.Single(file => file.RelativePath.EndsWith(".whl")).Purpose);
        var settings = ImageUtilityAiCatalog.Settings(method).Single();
        Assert.AreEqual("4", settings.DefaultValue);
        Assert.HasCount(9, settings.Choices!);
        var facts = ImageUtilityProvenance.Create(new() { MethodId = method }, ImageUtilityCatalog.GetMethod(method));
        Assert.AreEqual(model.Revision, facts.Models.Single().Revision);
    }

    private static IReadOnlyList<string> Arguments(string method, Dictionary<string, string> parameters)
        => ImageUtilityAiService.BuildNativeArguments(method, "C:\\native", "C:\\image inputs\\input.png", "C:\\outputs\\result.png", parameters);
}
