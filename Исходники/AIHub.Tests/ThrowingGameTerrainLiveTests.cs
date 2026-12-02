using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ThrowingGameTerrainLiveTests
{
    [TestMethod, TestCategory("LiveModel")]
    public async Task AcceptedTerrainSceneRunsThroughTheApplicationServiceAndReopens()
    {
        var stand = Environment.GetEnvironmentVariable("LOPATA_TERRAIN_STAND_ROOT");
        var image = Environment.GetEnvironmentVariable("LOPATA_TERRAIN_STAND_IMAGE");
        if (string.IsNullOrWhiteSpace(stand) || string.IsNullOrWhiteSpace(image))
            Assert.Inconclusive("Set an isolated results directory and the approved calibration image.");

        var folder = Path.Combine(stand, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(folder, () => new()));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var store = new ThrowingGameProjects();
        var layout = new ThrowingGameLayout(
            .3438956197576885, .24790307548928134, .40447343895621446, .5321528424976835,
            .6520037278657941, .6332246039142595, .026271929824561228, .3958527493010278, .47232059645853);
        var camera = new ThrowingGameTerrainCamera(ThrowingGamePerspective.Top, 30, true, 50.115894014585365, 32.99086490407378);
        var scale = new ThrowingGameTerrainScale(875d / 2048, 735d / 2048, 1449d / 2048, 786d / 2048, 1.5);
        var project = store.SaveWorld(store.Create("Terrain test"), new(ThrowingGamePerspective.Top), image, layout);
        var source = store.GetWorldImagePath(project)!;
        var service = new ThrowingGameTerrainWork();
        Assert.IsTrue(await service.PrepareAsync(false, deadline.Token), "Install the declared components before running the physical test.");

        var result = await RunBackgroundAsync(folder, service, project.Id, source, layout, camera, scale, deadline);
        Assert.IsTrue(result.Summary.Metric);
        CollectionAssert.AreEqual(new[] { 704, 508, 829, 1090 }, result.Summary.Crop);
        CollectionAssert.AreEqual(new[] { true, false }, result.Summary.Outcomes.Select(trial => trial.Contact).ToArray());
        Assert.IsTrue(result.Summary.ProbeRadius is > 0);
        Assert.IsTrue(result.Summary.Outcomes[1].Clearance is > 0);
        using var heightFile = File.OpenRead(result.HeightPath);
        using var distanceFile = File.OpenRead(result.DistancePath);
        using var height = SKBitmap.Decode(heightFile);
        using var distance = SKBitmap.Decode(distanceFile);
        Assert.IsNotNull(height);
        Assert.IsNotNull(distance);
        Assert.AreEqual((829, 1090), (height.Width, height.Height));
        Assert.AreEqual((829, 1090), (distance.Width, distance.Height));
        Assert.IsFalse(height.Pixels.AsSpan().SequenceEqual(distance.Pixels));
        foreach (var path in new[] { result.HeightPath, result.DistancePath })
        {
            using var stamp = JsonDocument.Parse(PngTextMetadata.Read(path)["LOPATA.Provenance"]);
            Assert.AreEqual("throwing-games/terrain", stamp.RootElement.GetProperty("Scenario").GetString());
            Assert.IsTrue(stamp.RootElement.GetProperty("Models").GetArrayLength() >= 2);
        }

        var reopened = await new ThrowingGameTerrainWork().FindLatestAsync(project.Id, source, project.WorldLayout, camera, deadline.Token);
        Assert.AreEqual(result.HeightPath, reopened?.HeightPath);
        Assert.AreEqual(scale, reopened?.Scale);
        Assert.IsNull(await service.FindAsync(project.Id, source, layout with { EnemyY = .61 }, camera, scale, deadline.Token));
        Assert.IsNull(await service.FindAsync(project.Id, source, layout, camera, null, deadline.Token));
    }

    private static async Task<ThrowingGameTerrainResult> RunBackgroundAsync(string folder, ThrowingGameTerrainWork service,
        string projectId, string source, ThrowingGameLayout layout, ThrowingGameTerrainCamera camera, ThrowingGameTerrainScale scale,
        CancellationTokenSource deadline)
    {
        var controller = new BackgroundOperationController(new(Path.Combine(folder, "operation.json")));
        var previous = ApplicationBackgroundOperations.Current;
        ApplicationBackgroundOperations.Current = controller;
        controller.Register(ThrowingGameTerrainWork.BackgroundKind, service.RestoreAsync);
        var token = deadline.Token;
        var operation = service.GenerateAsync(projectId, source, layout, camera, scale, token);
        bool WorkerIsRunning() => OwnedProcessRegistry.Shared.GetSnapshot().Any(process => process.Component == "ThrowingGames.Terrain");
        try
        {
            while (!operation.IsCompleted && !WorkerIsRunning()) await Task.Delay(50, token);
            if (operation.IsCompleted)
            {
                await operation;
                Assert.Fail("The worker finished before it could be paused.");
            }
            await controller.PauseAsync();
            Assert.AreEqual(BackgroundOperationPhase.Paused, controller.State?.Phase);
            Assert.IsFalse(WorkerIsRunning(), "Pause must retire the owned worker.");
            await controller.ResumeAsync(token);
            var result = await operation;
            var id = result.OperationId!;
            var state = controller.LoadResult(id) ?? controller.State;
            Assert.IsNotNull(state);
            Assert.AreEqual(result.HeightPath, ThrowingGameTerrainWork.TryGetResult(state)?.HeightPath);
            return result;
        }
        finally
        {
            ApplicationBackgroundOperations.Current = previous;
            if (!operation.IsCompleted) deadline.Cancel();
        }
    }
}
