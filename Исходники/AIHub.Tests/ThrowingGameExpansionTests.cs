using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VisualScenario;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ThrowingGameExpansionTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [TestCategory("LiveModel")]
    public async Task InstalledTurboExtendsTheWorldAndPublishesModelProvenance()
    {
        var outputRoot = Environment.GetEnvironmentVariable("LOPATA_THROWING_EXPANSION_TEST_ROOT");
        if (string.IsNullOrWhiteSpace(outputRoot))
            Assert.Inconclusive("An explicit isolated output directory is required for the real-model test.");

        var folder = Path.Combine(Path.GetFullPath(outputRoot), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "source.png");
        var suppliedSource = Environment.GetEnvironmentVariable("LOPATA_THROWING_EXPANSION_TEST_IMAGE");
        if (string.IsNullOrWhiteSpace(suppliedSource))
            Write(source, Raster(512, 384, (x, y) => (byte)(y < 230 ? 115 + x / 20 : 43 + x / 24)));
        else
            File.Copy(suppliedSource, source);
        var (sourceWidth, sourceHeight) = Dimensions(source);
        var direction = string.IsNullOrWhiteSpace(suppliedSource)
            ? ThrowingGameExpansionDirection.Right : ThrowingGameExpansionDirection.Left;
        var percent = direction == ThrowingGameExpansionDirection.Left ? 100 : 50;
        var finalWidth = sourceWidth + (sourceWidth * percent + 50) / 100;
        var previewFrames = new ConcurrentQueue<(Int32Rect Region, bool IsFinal)>();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(folder, () => new()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var expansion = new ThrowingGameExpansion(new VisualComponents(new StorageSettingsStore().Read(), 1));
        if (!await expansion.PrepareAsync(false, timeout.Token))
            Assert.Inconclusive("The installed Qwen Turbo components and engine 002 are required.");
        var projectId = Guid.NewGuid().ToString("N");
        var previousController = ApplicationBackgroundOperations.Current;
        var controller = new BackgroundOperationController(new BackgroundOperationStore(Path.Combine(folder, "operation.json")));
        controller.Register(ThrowingGameExpansion.BackgroundKind, expansion.RestoreAsync);
        ApplicationBackgroundOperations.Current = controller;
        string result;
        try
        {
            var preview = new PreviewProgress(frame => previewFrames.Enqueue((frame.Region, frame.IsFinal)));
            var run = expansion.ExpandAsync(projectId, source, source, direction, percent, timeout.Token, preview);
            BackgroundOperationState? running;
            while ((running = controller.FindOperation(ThrowingGameExpansion.BackgroundKind))?.Checkpoint is null && !run.IsCompleted)
                await Task.Delay(30, timeout.Token);
            if (run.IsCompleted) await run;
            Assert.IsNotNull(running);
            Assert.IsNotNull(running.Checkpoint);
            await controller.PauseAsync(running.Id).WaitAsync(timeout.Token);
            Assert.AreEqual(BackgroundOperationPhase.Paused, controller.FindOperation(ThrowingGameExpansion.BackgroundKind)?.Phase);
            await controller.ResumeAsync(running.Id, timeout.Token);
            result = await run;
            var completed = controller.LoadResult(running.Id);
            Assert.IsNotNull(completed);
            var recovered = ThrowingGameExpansion.TryGetResult(completed);
            Assert.IsNotNull(recovered);
            Assert.AreEqual(result, recovered.Path);
            Assert.AreEqual(projectId, recovered.ProjectId);
        }
        finally
        {
            ApplicationBackgroundOperations.Current = previousController;
        }
        Assert.AreEqual((finalWidth, sourceHeight), Dimensions(result));
        var oldX = direction == ThrowingGameExpansionDirection.Left ? finalWidth - sourceWidth : 0;
        CollectionAssert.AreEqual(ReadPixels(source, sourceWidth, sourceHeight), ReadPixels(result, sourceWidth, sourceHeight, oldX));
        Assert.IsTrue(previewFrames.Any(frame => !frame.IsFinal), "No preliminary frame arrived from the native image worker.");
        Assert.IsTrue(previewFrames.All(frame => direction == ThrowingGameExpansionDirection.Left
            ? frame.Region.X + frame.Region.Width <= oldX : frame.Region.X >= sourceWidth),
            "A frame would overwrite part of the original picture.");
        TestContext.WriteLine($"Native frames: {previewFrames.Count(frame => !frame.IsFinal)}");
        TestContext.WriteLine($"Completed preview regions: {previewFrames.Count(frame => frame.IsFinal)}");
        var provenance = PngTextMetadata.Read(result)["LOPATA.Provenance"];
        StringAssert.Contains(provenance, VisualComponents.Turbo);
        TestContext.WriteLine(result);
    }

    [STATestMethod]
    public void WishesAreSentOnlyForNewSceneryAndBlankKeepsTheOriginalPrompt()
    {
        var source = Raster(1024, 768, (_, _) => 10);
        var direction = ThrowingGameExpansionDirection.Left;
        var tile = ThrowingGameExpansion.Plan(source, source, direction, 100, 2048).Tiles[0];
        var original = ThrowingGameExpansion.Prompt(tile, direction, 1);
        Assert.AreEqual(original, ThrowingGameExpansion.Prompt(tile, direction, 1, " \n "));
        StringAssert.Contains(original, "Avoid empty wash, blank bands, added fog, fading, borders, text and interface.");
        var wishes = "Добавь лёгкий туман.\nПродолжи тропу через лес.";
        var requested = ThrowingGameExpansion.Prompt(tile, direction, 1, wishes);
        StringAssert.Contains(requested, "Outpaint the gray margin at the left");
        StringAssert.Contains(requested, "Follow these wishes for the new strip only:\n" + wishes);
        StringAssert.Contains(requested, "Keep the painted area in its current position.");
        Assert.IsFalse(requested.Contains("added fog", StringComparison.Ordinal));
    }

    [STATestMethod]
    public void RepeatedRightExpansionUsesTheOriginalSizeNextToTheCurrentEdge()
    {
        var source = Raster(1024, 768, (_, _) => 10);
        var world = Raster(2048, 768, (_, _) => 20);
        var plan = ThrowingGameExpansion.Plan(source, world, ThrowingGameExpansionDirection.Right, 50, 2048);
        Assert.AreEqual(2560, plan.Width);
        Assert.AreEqual(768, plan.Height);
        var tile = plan.Tiles.First();
        Assert.AreEqual(new Int32Rect(1024, 0, 1024, 768), tile.Context);
        Assert.AreEqual(new Int32Rect(2048, 0, 342, 768), tile.Target);
        Assert.AreEqual(new Int32Rect(1366, 0, 1024, 768), plan.Tiles[1].Context);
        Assert.AreEqual(new Int32Rect(2390, 0, 170, 768), plan.Tiles[1].Target);

        var longPlan = ThrowingGameExpansion.Plan(source, world, ThrowingGameExpansionDirection.Right, 250, 2048);
        Assert.AreEqual(4608, longPlan.Width);
        Assert.AreEqual(2560, longPlan.Tiles.Sum(part => part.Target.Width));
        Assert.IsTrue(longPlan.Tiles.All(part => part.Target.Width <= 342));
        var legacyPlan = ThrowingGameExpansion.Plan(source, world, ThrowingGameExpansionDirection.Right, 250, 2048, recipeVersion: 0);
        CollectionAssert.AreEqual(new[] { 1024, 1024, 512 }, legacyPlan.Tiles.Select(part => part.Target.Width).ToArray());
    }

    [STATestMethod]
    [DataRow("Left", 4, 0)]
    [DataRow("Right", 0, 0)]
    [DataRow("Up", 0, 3)]
    [DataRow("Down", 0, 0)]
    public void MergingOutpaintPreservesExistingPixelCoordinatesAndValues(string directionName,
        int offsetX, int offsetY)
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var original = Raster(4, 3, (x, y) => (byte)(1 + x + 4 * y));
        var plan = ThrowingGameExpansion.Plan(original, original, Enum.Parse<ThrowingGameExpansionDirection>(directionName), 100, 2048);
        Assert.AreEqual(offsetX, plan.WorldX);
        Assert.AreEqual(offsetY, plan.WorldY);

        var tile = plan.Tiles.First();
        var buffer = ThrowingGameExpansion.BeginRaster(original, plan);
        var reference = fixture.File("reference.png");
        ThrowingGameExpansion.MakeReference(reference, tile, buffer, plan.Width, tile.Input.Width, tile.Input.Height, CancellationToken.None);
        using (var file = File.OpenRead(reference))
        {
            var rgb = new FormatConvertedBitmap(BitmapDecoder.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0],
                PixelFormats.Bgra32, null, 0);
            var local = new byte[tile.Input.Width * tile.Input.Height * 4];
            rgb.CopyPixels(local, tile.Input.Width * 4, 0);
            var contextX = tile.Context.X - tile.Input.X;
            var contextY = tile.Context.Y - tile.Input.Y;
            Assert.AreEqual(1, (int)local[(contextY * tile.Input.Width + contextX) * 4]);
        }

        var mockResult = fixture.File("generated.png");
        foreach (var part in plan.Tiles)
        {
            Write(mockResult, Raster(part.Input.Width, part.Input.Height, (_, _) => 210));
            ThrowingGameExpansion.PasteGenerated(mockResult, part, buffer, plan.Width, CancellationToken.None);
        }

        for (var y = 0; y < plan.Height; y++)
        for (var x = 0; x < plan.Width; x++)
        {
            var isExisting = x >= offsetX && x < offsetX + 4 && y >= offsetY && y < offsetY + 3;
            var expected = isExisting ? 1 + x - offsetX + 4 * (y - offsetY) : 210;
            Assert.AreEqual(expected, (int)buffer[(y * plan.Width + x) * 4]);
        }
    }

    [STATestMethod]
    public void ExpansionVersionsAndViewportAreSavedAndChangingSourceClearsThem()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var source = fixture.File("first.png");
        var expanded = fixture.File("wider.png");
        var replacement = fixture.File("second.png");
        Write(source, Raster(8, 8, (_, _) => 1));
        Write(expanded, Raster(12, 8, (x, _) => x < 8 ? (byte)1 : (byte)2));
        Write(replacement, Raster(8, 8, (_, _) => 3));
        var store = new ThrowingGameProjects(new ManagedWorkStorage(fixture.File("profile"), () => new()));
        var project = store.Create("Остров");
        var settings = new ThrowingGameWorldSettings(ThrowingGamePerspective.Side, ExpandWorld: true);
        var placement = new ThrowingGameLayout(ViewWidth: .4, ViewHeight: .6, ShovelSize: .12);

        store.SaveWorld(project, settings, source, placement, expanded);
        var saved = store.Load(project.Id);
        Assert.AreEqual(placement, saved.WorldLayout);
        CollectionAssert.AreEqual(File.ReadAllBytes(source), File.ReadAllBytes(store.GetWorldImagePath(saved)!));
        CollectionAssert.AreEqual(File.ReadAllBytes(expanded), File.ReadAllBytes(store.GetExpandedWorldImagePath(saved)!));
        Assert.AreEqual(1L, saved.Scene["world"]!["expansionVersion"]!.GetValue<long>());

        var reopened = store.SaveWorld(saved, settings, replacement);
        Assert.AreEqual(new ThrowingGameLayout(), reopened.WorldLayout);
        Assert.IsNull(store.GetExpandedWorldImagePath(reopened));
    }

    private static BitmapSource Raster(int width, int height, Func<int, int, byte> shade)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var offset = (y * width + x) * 4;
            pixels[offset] = shade(x, y);
            pixels[offset + 3] = 255;
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static void Write(string path, BitmapSource image)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(path);
        png.Save(output);
    }

    private static (int Width, int Height) Dimensions(string path)
    {
        using var stream = File.OpenRead(path);
        var image = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        return (image.PixelWidth, image.PixelHeight);
    }

    private static byte[] ReadPixels(string path, int width, int height, int x = 0)
    {
        using var stream = File.OpenRead(path);
        var source = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var image = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[width * height * 4];
        image.CopyPixels(new Int32Rect(x, 0, width, height), pixels, width * 4, 0);
        return pixels;
    }

    private sealed class PreviewProgress(Action<ThrowingGameExpansionPreview> report) : IProgress<ThrowingGameExpansionPreview>
    {
        public void Report(ThrowingGameExpansionPreview value) => report(value);
    }
}
