using System.IO;
using System.Text;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.ThrowingGames;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCollisionStorageTests
{
    [TestMethod]
    public async Task SideMasksPersistSeparatelyAndOnlyMiddleAffectsCollision()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var work = new ManagedWorkStorage(files.File("profile"), () => new());
        var store = new ThrowingGameProjects(work);
        var project = NewProject(store, files, ThrowingGamePerspective.Side);
        var scene = await store.GetCollisionSceneAsync(project, default);
        var data = SideData();
        await store.SaveSideCollisionAsync(scene, data, default);

        var reopened = new ThrowingGameProjects(work);
        var saved = await reopened.LoadSideCollisionAsync(scene, default);
        Assert.IsNotNull(saved);
        Assert.AreEqual((3, 3), (saved.Width, saved.Height));
        Assert.AreEqual(data.Settings, saved.Settings);
        CollectionAssert.AreEqual(data.Foreground, saved.Foreground);
        CollectionAssert.AreEqual(data.Middle, saved.Middle);
        CollectionAssert.AreEqual(data.Background, saved.Background);
        Assert.IsNull(saved.FloorOverrides);
        Assert.IsNull(saved.ObstacleOverrides);
        Assert.IsFalse(saved.IsSolid(0, 0), "Only the foreground is marked here.");
        Assert.IsTrue(saved.IsSolid(.5, .5), "All three planes may overlap.");
        Assert.IsFalse(saved.IsSolid(1, 1), "Only the background is marked here.");
        Assert.IsFalse(saved.IsSolid(double.NaN, .5));

        var changedDistances = saved with { Settings = new(8, .25) };
        for (var y = 0; y < 3; y++)
        for (var x = 0; x < 3; x++)
            Assert.AreEqual(saved.IsSolid((x + .5) / 3, (y + .5) / 3),
                changedDistances.IsSolid((x + .5) / 3, (y + .5) / 3));

        var invalid = data with { Middle = [2, 0, 0, 0, 0, 0, 0, 0, 0] };
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveSideCollisionAsync(scene, invalid, default));
        CollectionAssert.AreEqual(data.Middle, (await store.LoadSideCollisionAsync(scene, default))!.Middle);

        var maskFile = Directory.EnumerateFiles(files.Root, "*.side", SearchOption.AllDirectories).Single();
        var damaged = File.ReadAllBytes(maskFile);
        Assert.IsFalse(Encoding.UTF8.GetString(damaged).Contains("\"overrideMasks\"", StringComparison.Ordinal));
        damaged[^1] ^= 1;
        File.WriteAllBytes(maskFile, damaged);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadSideCollisionAsync(scene, default));
    }

    [TestMethod]
    public async Task SideFloorAndObstacleOverridesRoundTripIndependentlyAndRejectOverlappingRoles()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = NewProject(store, files, ThrowingGamePerspective.Side);
        var scene = await store.GetCollisionSceneAsync(project, default);
        byte[] floor = [0, 0, 0, 0, 1, 0, 0, 0, 0];
        byte[] obstacles = [0, 0, 0, 0, 0, 0, 0, 0, 1];
        var data = SideData();

        foreach (var (floorMask, obstacleMask) in new (byte[]?, byte[]?)[] { (floor, null), (null, obstacles), (floor, obstacles) })
        {
            await store.SaveSideCollisionAsync(scene, data with
                { FloorOverrides = floorMask, ObstacleOverrides = obstacleMask }, default);
            var saved = await store.LoadSideCollisionAsync(scene, default);
            Assert.IsNotNull(saved);
            if (floorMask is null) Assert.IsNull(saved.FloorOverrides);
            else CollectionAssert.AreEqual(floorMask, saved.FloorOverrides);
            if (obstacleMask is null) Assert.IsNull(saved.ObstacleOverrides);
            else CollectionAssert.AreEqual(obstacleMask, saved.ObstacleOverrides);
            CollectionAssert.AreEqual(data.Middle, saved.Middle);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveSideCollisionAsync(scene,
            data with { FloorOverrides = floor, ObstacleOverrides = floor }, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveSideCollisionAsync(scene,
            data with { FloorOverrides = [0, 1] }, default));
        var after = await store.LoadSideCollisionAsync(scene, default);
        Assert.IsNotNull(after);
        CollectionAssert.AreEqual(floor, after.FloorOverrides);
        CollectionAssert.AreEqual(obstacles, after.ObstacleOverrides);
    }

    [TestMethod]
    public async Task SidePlacementAndClosedEdgesPersistAndResetWithoutOverwritingWorldLayoutOrMasks()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var work = new ManagedWorkStorage(files.File("profile"), () => new());
        var store = new ThrowingGameProjects(work);
        var project = NewProject(store, files, ThrowingGamePerspective.Side);
        var scene = await store.GetCollisionSceneAsync(project, default);
        var datum = SideData();
        var original = datum with
        {
            Settings = datum.Settings with { Ground = new(.125, .75, .875, .875) },
            FloorOverrides = [0, 0, 0, 0, 1, 0, 0, 0, 0],
            ObstacleOverrides = [0, 0, 0, 0, 0, 0, 0, 0, 1]
        };
        await store.SaveSideCollisionAsync(scene, original, default);
        var file = Directory.EnumerateFiles(files.Root, "*.side", SearchOption.AllDirectories).Single();
        var payloadLength = 5 * ((original.Width * original.Height + 7) / 8);
        var payload = File.ReadAllBytes(file)[^payloadLength..];
        var reopened = new ThrowingGameProjects(work);
        var old = await reopened.LoadSideCollisionAsync(scene, default);
        Assert.IsNotNull(old);
        Assert.IsNull(old.Settings.Placement);
        Assert.IsFalse(old.Settings.CloseFloorEdges);
        Assert.IsFalse(File.ReadAllText(file).Contains("\"closeFloorEdges\"", StringComparison.Ordinal));

        var placement = new ThrowingGameSideObjectPlacement(Shovel: new(.25, .75), Enemy: new(1, 0));
        var revised = original with { Settings = original.Settings with { Placement = placement, CloseFloorEdges = true } };
        await store.SaveSideCollisionAsync(scene, revised, default);
        var saved = await reopened.LoadSideCollisionAsync(scene, default);
        Assert.IsNotNull(saved);
        Assert.AreEqual(placement, saved.Settings.Placement);
        Assert.IsTrue(saved.Settings.CloseFloorEdges);
        Assert.AreEqual(original.Settings.Ground, saved.Settings.Ground);
        CollectionAssert.AreEqual(payload, File.ReadAllBytes(file)[^payloadLength..]);
        Assert.AreEqual(scene.Layout, reopened.Load(project.Id).WorldLayout);
        Assert.AreEqual(scene, await reopened.GetCollisionSceneAsync(project, default));

        var invalid = revised with { Settings = revised.Settings with { Placement = new(Enemy: new(1.5, 0)) } };
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveSideCollisionAsync(scene, invalid, default));
        Assert.AreEqual(revised.Settings, (await reopened.LoadSideCollisionAsync(scene, default))?.Settings);

        await store.SaveSideCollisionAsync(scene, saved with
            { Settings = saved.Settings with { Placement = null, CloseFloorEdges = false } }, default);
        Assert.AreEqual(original.Settings, (await reopened.LoadSideCollisionAsync(scene, default))?.Settings);
        Assert.IsFalse(File.ReadAllText(file).Contains("\"closeFloorEdges\"", StringComparison.Ordinal));
        CollectionAssert.AreEqual(payload, File.ReadAllBytes(file)[^payloadLength..]);
    }

    [TestMethod]
    public async Task SideDepthPersistsWithAndWithoutAuthoredPointsAndOldPointsDefaultToTheMiddlePlane()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var work = new ManagedWorkStorage(files.File("profile"), () => new());
        var store = new ThrowingGameProjects(work);
        var project = NewProject(store, files, ThrowingGamePerspective.Side);
        var scene = await store.GetCollisionSceneAsync(project, default);
        var original = SideData();
        var oldPlacement = new ThrowingGameSideObjectPlacement(Shovel: new(.25, .75), Enemy: new(.75, .5));
        await store.SaveSideCollisionAsync(scene, original with { Settings = original.Settings with { Placement = oldPlacement } }, default);
        var file = Directory.EnumerateFiles(files.Root, "*.side", SearchOption.AllDirectories).Single();
        var oldHeader = File.ReadAllText(file);
        Assert.IsFalse(oldHeader.Contains("\"shovelDepth\"", StringComparison.Ordinal));
        Assert.IsFalse(oldHeader.Contains("\"enemyDepth\"", StringComparison.Ordinal));
        var reopened = new ThrowingGameProjects(work);
        Assert.AreEqual(oldPlacement, (await reopened.LoadSideCollisionAsync(scene, default))?.Settings.Placement);

        var withPoints = oldPlacement with { ShovelDepth = .375, EnemyDepth = -.625 };
        var depthOnly = new ThrowingGameSideObjectPlacement(ShovelDepth: -.5, EnemyDepth: 1);
        foreach (var placement in new[] { withPoints, depthOnly })
        {
            await store.SaveSideCollisionAsync(scene,
                original with { Settings = original.Settings with { Placement = placement } }, default);
            var data = await reopened.LoadSideCollisionAsync(scene, default);
            Assert.IsNotNull(data);
            Assert.AreEqual(placement, data.Settings.Placement);
            CollectionAssert.AreEqual(original.Middle, data.Middle);
        }

        var invalid = depthOnly with { EnemyDepth = -1.5 };
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.SaveSideCollisionAsync(scene, original with { Settings = original.Settings with { Placement = invalid } }, default));
        Assert.AreEqual(depthOnly, (await reopened.LoadSideCollisionAsync(scene, default))?.Settings.Placement);
        Assert.AreEqual(scene.Layout, reopened.Load(project.Id).WorldLayout);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ObjectZonesRoundTripWithTheSourceAndKeepPartialZonesInBothViews(bool top)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var work = new ManagedWorkStorage(files.File("profile"), () => new());
        var store = new ThrowingGameProjects(work);
        var project = NewProject(store, files, top ? ThrowingGamePerspective.Top : ThrowingGamePerspective.Side);
        var scene = await store.GetCollisionSceneAsync(project, default);
        Assert.IsNull(await store.LoadObjectZonesAsync(scene, default));
        Assert.IsTrue(ThrowingGameObjectZone.TryCreate(ThrowingGameZonePurpose.ShovelMovement, ThrowingGameZoneShape.Rectangle,
            [new(.125, .125), new(.375, .5)], 1, out var shovel));
        Assert.IsTrue(ThrowingGameObjectZone.TryCreate(ThrowingGameZonePurpose.EnemyMovement, ThrowingGameZoneShape.Polygon,
            [new(.5, .25), new(.875, .125), new(.625, .75)], 1, out var enemy));

        await store.SaveObjectZonesAsync(scene, ThrowingGameObjectZones.Empty.WithZone(shovel), default);
        var reopened = new ThrowingGameProjects(work);
        var partial = await reopened.LoadObjectZonesAsync(scene, default);
        Assert.IsNotNull(partial);
        Assert.IsFalse(partial.IsComplete);
        CollectionAssert.AreEqual(shovel.Vertices, partial.Zones.Single().Vertices);
        await reopened.SaveObjectZonesAsync(scene, partial.WithZone(enemy), default);
        var complete = await store.LoadObjectZonesAsync(scene, default);
        Assert.IsNotNull(complete);
        Assert.IsTrue(complete.IsComplete);
        Assert.AreEqual(enemy.Shape, complete.Zones.Single(zone => zone.Purpose == enemy.Purpose).Shape);
        CollectionAssert.AreEqual(enemy.Vertices, complete.Zones.Single(zone => zone.Purpose == enemy.Purpose).Vertices);
        var document = Directory.EnumerateFiles(files.Root, "*.zones", SearchOption.AllDirectories).Single();
        StringAssert.Contains(File.ReadAllText(document), "throwing-games/object-zones");
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            store.SaveObjectZonesAsync(scene, new([shovel, shovel]), default));
        Assert.IsTrue((await store.LoadObjectZonesAsync(scene, default))?.IsComplete == true);

        project = store.SaveWorld(project, project.WorldSettings, null, scene.Layout with { ViewX = .1, ViewWidth = .8 });
        var changed = await store.GetCollisionSceneAsync(project, default);
        Assert.IsNull(await store.LoadObjectZonesAsync(changed, default));
        Assert.IsNull(await store.LoadObjectZonesAsync(scene, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveObjectZonesAsync(scene, complete, default));
        project = store.SaveWorld(project, project.WorldSettings, null, scene.Layout);
        Assert.AreEqual(scene, await store.GetCollisionSceneAsync(project, default));
        Assert.IsTrue((await store.LoadObjectZonesAsync(scene, default))?.IsComplete == true);
    }

    [TestMethod]
    public async Task ChangingTheSavedLayoutKeepsOldMasksButRejectsTheirApplicationToTheNewScene()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = NewProject(store, files, ThrowingGamePerspective.Side);
        var scene = await store.GetCollisionSceneAsync(project, default);
        await store.SaveSideCollisionAsync(scene, SideData(), default);

        project = store.SaveWorld(project, project.WorldSettings, null, project.WorldLayout with { ViewX = .1, ViewWidth = .8 });
        var revised = await store.GetCollisionSceneAsync(project, default);
        Assert.AreEqual(scene.SourceHash, revised.SourceHash);
        Assert.IsNull(await store.LoadSideCollisionAsync(revised, default));
        Assert.IsNull(await store.LoadCompatibleSideCollisionAsync(revised, default));
        Assert.IsNull(await store.LoadSideCollisionAsync(scene, default));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveSideCollisionAsync(scene, SideData(), default));
        Assert.AreEqual("ThrowingGames.Collision.SceneChanged", error.Message);

        project = store.SaveWorld(project, project.WorldSettings, null, scene.Layout);
        Assert.AreEqual(scene, await store.GetCollisionSceneAsync(project, default));
        Assert.IsTrue((await store.LoadSideCollisionAsync(scene, default))!.IsSolid(.5, .5));
    }

    [TestMethod]
    public async Task MarkerChangesKeepPaintedLayersAndGroundWithoutReapplyingTheOldObjectPosition()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = NewProject(store, files, ThrowingGamePerspective.Side);
        var original = await store.GetCollisionSceneAsync(project, default);
        var data = SideData();
        var oldPlacement = new ThrowingGameSideObjectPlacement(new(.25, .75), new(.7, .8), .4, -.6);
        var settings = data.Settings with { Placement = oldPlacement, Ground = new(.1, .8, .9, .8), CloseFloorEdges = true };
        await store.SaveSideCollisionAsync(original, data with { Settings = settings }, default);

        project = store.SaveWorld(project, project.WorldSettings, null, project.WorldLayout with { ShovelX = .4 });
        var current = await store.GetCollisionSceneAsync(project, default);
        Assert.IsNull(await store.LoadSideCollisionAsync(current, default));
        Assert.IsNull(await store.LoadCompatibleSideCollisionAsync(original, default));
        var recovered = await store.LoadCompatibleSideCollisionAsync(current, default);
        Assert.IsNotNull(recovered);
        CollectionAssert.AreEqual(data.Foreground, recovered.Foreground);
        CollectionAssert.AreEqual(data.Middle, recovered.Middle);
        CollectionAssert.AreEqual(data.Background, recovered.Background);
        Assert.AreEqual(settings with { Placement = oldPlacement with { Shovel = null, ShovelDepth = 0 } }, recovered.Settings);
        Assert.IsNull(await store.LoadSideCollisionAsync(current, default), "Opening compatible data must leave the saved project untouched.");
    }

    [STATestMethod]
    public async Task AcceptedRefinementChangesTheCollisionSourceAndPreservesTheOriginalScene()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = NewProject(store, files, ThrowingGamePerspective.Side);
        var original = await store.GetCollisionSceneAsync(project, default);
        await store.SaveSideCollisionAsync(original, SideData(), default);

        var editor = store.OpenSceneRefinement(project, original.SourcePath);
        var objectImage = files.File("object.png");
        WritePng(objectImage, SKColors.Orange, 9, 6);
        var imageStore = new ProfessionalImageStore(editor.RootFolder);
        imageStore.ImportLayer(editor, objectImage);
        project = store.SaveWorld(project, project.WorldSettings with { RefineWithAi = true }, null);
        var refined = await store.GetCollisionSceneAsync(project, default);
        Assert.AreNotEqual(original.SourcePath, refined.SourcePath);
        Assert.AreNotEqual(original.SourceHash, refined.SourceHash);
        Assert.IsNull(await store.LoadSideCollisionAsync(refined, default));
        Assert.IsNull(await store.LoadSideCollisionAsync(original, default));
        await store.SaveSideCollisionAsync(refined, SideData() with { Settings = new(2, 4) }, default);
        Assert.AreEqual(new ThrowingGameSideCollisionSettings(2, 4), (await store.LoadSideCollisionAsync(refined, default))!.Settings);

        project = store.SaveWorld(project, project.WorldSettings with { RefineWithAi = false }, null);
        Assert.AreEqual(original, await store.GetCollisionSceneAsync(project, default));
        Assert.AreEqual(SideData().Settings, (await store.LoadSideCollisionAsync(original, default))!.Settings);
    }

    [TestMethod]
    public async Task TopSettingsFollowTheNumericTerrainAndCalibrationAndCarryTerrainProvenance()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = NewProject(store, files, ThrowingGamePerspective.Top);
        var scene = await store.GetCollisionSceneAsync(project, default);
        Assert.AreEqual(new ThrowingGameTerrainCamera(ThrowingGamePerspective.Top, 90), scene.Camera);
        var directory = Path.Combine(store.TerrainDirectory(project.Id), new string('a', 64), new string('b', 64));
        Directory.CreateDirectory(directory);
        var heightPath = Path.Combine(directory, "height.png");
        WritePng(heightPath, SKColors.Black);
        var provenance = new OutputProvenance
        {
            Scenario = "throwing-games/terrain", CreatedUtc = DateTimeOffset.UtcNow, ModelHistory = "recorded-version",
            Models = [new("fixture", "Model fixture", "fixed", "geometry")]
        };
        PngMetadataWriter.Write(heightPath, new Dictionary<string, string> { ["LOPATA.Provenance"] = provenance.Json() }, default);
        var terrain = new ThrowingGameTerrainResult(project.Id, scene.SourcePath, scene.Layout, scene.Camera, null,
            heightPath, Path.Combine(directory, "distance.png"),
            new(32, 20, 32, 20, [0, 0, 32, 20], false, [null, null], [null, null], null, .1, 0, [], 90, null, false, false), null);
        var geometry = ThrowingGameCollisionMesh.ArchivePath(terrain);
        File.WriteAllText(geometry, "numeric terrain test fixture");

        var settings = new ThrowingGameTopCollisionSettings(1.5, 384);
        await store.SaveTopCollisionAsync(scene, terrain, settings, default);
        Assert.AreEqual(settings, await store.LoadTopCollisionAsync(scene, terrain with { OperationId = "retry" }, default));
        Assert.IsNull(await store.LoadTopCollisionAsync(scene, terrain with { Scale = new(0, 0, 1, 0, 4) }, default));
        var saved = Directory.EnumerateFiles(files.Root, "*.top", SearchOption.AllDirectories).Single();
        StringAssert.Contains(Encoding.UTF8.GetString(File.ReadAllBytes(saved)), "\"modelHistory\": \"recorded-version\"");
        StringAssert.Contains(Encoding.UTF8.GetString(File.ReadAllBytes(saved)), "\"revision\": \"fixed\"");

        File.AppendAllText(geometry, "changed heights");
        Assert.IsNull(await store.LoadTopCollisionAsync(scene, terrain, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveTopCollisionAsync(scene,
            terrain with { HeightPath = files.File("outside.png") }, settings, default));
    }

    private static ThrowingGameSideCollisionData SideData() => new(3, 3,
        [1, 0, 0, 0, 1, 0, 0, 0, 0], [0, 0, 0, 0, 1, 0, 0, 0, 0], [0, 0, 0, 0, 1, 0, 0, 0, 1], new(.8, 3));

    private static ThrowingGameProject NewProject(ThrowingGameProjects store, VideoPreparationTests.TestFiles files,
        ThrowingGamePerspective perspective)
    {
        var image = files.File("scene.png");
        WritePng(image, SKColors.SlateBlue);
        return store.SaveWorld(store.Create("Collision"), new(perspective), image);
    }

    private static void WritePng(string path, SKColor color, int width = 32, int height = 20)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        png.SaveTo(stream);
    }
}
