using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VisualScenario;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ThrowingGamePerspectiveLiveTests
{
    [TestMethod]
    [TestCategory("LiveModel")]
    public async Task InstalledTurboProducesACompletePerspectiveOnAnIsolatedStand()
    {
        var outputRoot = Environment.GetEnvironmentVariable("LOPATA_PERSPECTIVE_STAND_ROOT");
        if (string.IsNullOrWhiteSpace(outputRoot))
            Assert.Inconclusive("Set an explicit isolated directory for installed-model tests.");

        var baseline = Environment.GetEnvironmentVariable("LOPATA_PERSPECTIVE_STAND_BASELINE") == "1";
        var side = Environment.GetEnvironmentVariable("LOPATA_PERSPECTIVE_STAND_SIDE") == "1";
        var reportedRun = Environment.GetEnvironmentVariable("LOPATA_PERSPECTIVE_STAND_REPORTED_RUN") == "1";
        var maximumSide = Environment.GetEnvironmentVariable("LOPATA_PERSPECTIVE_STAND_MAX_SIDE") == "1024" ? 1024 : 512;
        var folder = Path.Combine(outputRoot, (baseline ? "baseline-" : "guide-") + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var sourcePath = Path.Combine(folder, "source.png");
        var supplied = Environment.GetEnvironmentVariable("LOPATA_PERSPECTIVE_STAND_SOURCE");
        if (supplied is null) WriteTestScene(sourcePath);
        else
        {
            using var codec = SKCodec.Create(supplied);
            Assert.IsNotNull(codec);
            var (width, height) = ImageGenerationDimensions.Fit(codec.Info.Width, codec.Info.Height, maximumSide, maximumSide);
            ImageRasterScaler.SavePng(supplied, sourcePath, width, height, new Dictionary<string, string>(), CancellationToken.None);
        }

        using var isolated = ManagedWorkStorage.Use(new ManagedWorkStorage(folder, () => new()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(7));
        var jobId = Guid.NewGuid().ToString("N");
        var projectId = Guid.NewGuid().ToString("N");
        var tilt = reportedRun ? new ThrowingGameTilt(3.4, 59.6) : new ThrowingGameTilt(25.4, 44.8);
        var job = new BackgroundOperationState
        {
            Id = jobId, Project = projectId, Kind = ThrowingGamePerspectiveWork.BackgroundKind, Title = "Stand perspective",
            Input = JsonSerializer.SerializeToElement(new
            {
                Id = jobId, ProjectId = projectId, SourcePath = sourcePath,
                SourceHash = await ThrowingGameExpansion.HashAsync(sourcePath, timeout.Token),
                Tilt = tilt, EngineSetId = EngineSetSelection.ActiveId, Seed = reportedRun ? 1417202088 : 1100752112,
                SubmittedAt = DateTimeOffset.UtcNow, View = side ? ThrowingGamePerspective.Side : ThrowingGamePerspective.Top,
                RecipeVersion = baseline ? 0 : side ? ThrowingGamePerspectiveWork.DirectionalRecipe : ThrowingGamePerspectiveWork.FullFrameRecipe
            })
        };
        var work = new ThrowingGamePerspectiveWork(new VisualComponents(new StorageSettingsStore().Read(), 1));
        await work.RestoreAsync(job, timeout.Token);
        var result = ThrowingGamePerspectiveWork.TryGetResult(job with { Phase = BackgroundOperationPhase.Completed });
        Assert.IsNotNull(result);
        StringAssert.Contains(PngTextMetadata.Read(result.Path)["LOPATA.Provenance"], VisualComponents.Turbo);
        var runtime = Path.Combine(Path.GetDirectoryName(result.Path)!, "runtime");
        var turn = ImageGenerationSessionStore.Load(runtime).Turns.Single();
        CollectionAssert.AreEqual(new[] { sourcePath }, turn.Request.ReferenceImages);
        Assert.IsNotNull(turn.Results.Single().Runtime);
        using var finalPixels = SKBitmap.Decode(result.Path);
        Assert.IsNotNull(finalPixels);
        Assert.IsTrue(finalPixels.Width <= maximumSide && finalPixels.Height <= maximumSide);
        var nativeResult = turn.Results.Single();
        using var nativePixels = SKBitmap.Decode(ImageGenerationSessionStore.ResultPath(turn.Request, nativeResult.Index));
        Assert.IsNotNull(nativePixels);
        Assert.AreEqual((nativePixels.Width, nativePixels.Height), (finalPixels.Width, finalPixels.Height));
        Assert.IsTrue(nativePixels.Pixels.AsSpan().SequenceEqual(finalPixels.Pixels),
            "The perspective editor must receive the finished native raster.");
        if (!baseline && !side)
        {
            var initialization = turn.Request.Initialization;
            Assert.IsNotNull(initialization);
            Assert.AreEqual(.82, initialization.Strength);
            using var initialPixels = SKBitmap.Decode(initialization.ImagePath);
            Assert.IsNotNull(initialPixels);
            Assert.AreEqual((initialPixels.Width, initialPixels.Height), (finalPixels.Width, finalPixels.Height));
            Assert.IsFalse(initialPixels.Pixels.AsSpan().SequenceEqual(finalPixels.Pixels),
                "The finished image must contain the actual Turbo edit.");
            if (reportedRun) AssertFilledMargins(initialPixels, finalPixels);
        }
        else Assert.IsNull(turn.Request.Initialization);
        File.Copy(result.Path, Path.Combine(folder, "stand-result.png"));
    }

    private static void AssertFilledMargins(SKBitmap initial, SKBitmap result)
    {
        var padding = initial.GetPixel(initial.Width / 20, initial.Height / 20);
        var paddedTiles = 0;
        var filledTiles = 0;
        for (var row = 1; row < 19; row++)
        for (var column = 1; column < 19; column++)
        {
            int left = column * initial.Width / 20, right = (column + 1) * initial.Width / 20 - 1;
            int top = row * initial.Height / 20, bottom = (row + 1) * initial.Height / 20 - 1;
            var corners = new[] { (left, top), (right, top), (left, bottom), (right, bottom) };
            if (corners.Any(point => initial.GetPixel(point.Item1, point.Item2) != padding)) continue;
            paddedTiles++;
            var light = corners.Select(point => result.GetPixel(point.Item1, point.Item2))
                .Select(pixel => .21 * pixel.Red + .72 * pixel.Green + .07 * pixel.Blue).ToArray();
            if (light.Max() - light.Min() > 5) filledTiles++;
        }
        Assert.IsTrue(paddedTiles > 0 && filledTiles >= .30 * paddedTiles,
            $"Expected scene details in the former flat margin. Detailed tiles: {filledTiles}/{paddedTiles}.");
    }

    private static void WriteTestScene(string path)
    {
        using var image = new SKBitmap(512, 512);
        using var canvas = new SKCanvas(image);
        using var paint = new SKPaint { IsAntialias = true };
        canvas.Clear(new SKColor(118, 142, 93));
        paint.Color = new(207, 193, 171);
        canvas.DrawRect(55, 55, 402, 402, paint);
        paint.Color = new(177, 167, 149);
        paint.StrokeWidth = 2;
        for (var line = 55; line < 457; line += 29)
        {
            canvas.DrawLine(line, 55, line, 457, paint);
            canvas.DrawLine(55, line, 457, line, paint);
        }
        var landmarks = new (float X, float Y, SKColor Color)[]
        {
            (170, 166, new(209, 46, 45)), (322, 169, new(47, 95, 222)),
            (172, 323, new(27, 172, 165)), (324, 323, new(225, 168, 40))
        };
        foreach (var (x, y, color) in landmarks)
        {
            paint.Color = new(107, 100, 85);
            canvas.DrawRect(x + 5, y + 6, 64, 64, paint);
            paint.Color = color;
            canvas.DrawRect(x, y, 62, 62, paint);
            paint.Color = new(50, 47, 43);
            canvas.DrawLine(x + 8, y + 31, x + 54, y + 31, paint);
        }
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        using var output = File.Create(path);
        encoded.SaveTo(output);
    }
}
