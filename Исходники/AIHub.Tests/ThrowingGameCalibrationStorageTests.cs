using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCalibrationStorageTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CalibrationRoundTripsForBothViewsWithoutCollisionGeometry(bool overhead)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(files.File("profile"), () => new());
        var store = new ThrowingGameProjects(storage);
        var project = CreateProject(store, files, overhead ? ThrowingGamePerspective.Top : ThrowingGamePerspective.Side);
        var scene = await store.GetCollisionSceneAsync(project, default);
        var pose = new ThrowingGameCalibrationPose(0, 1, -180, 45, 180);
        Assert.IsNull(await store.LoadCalibrationAsync(scene, default));
        await store.SaveCalibrationAsync(scene, pose, default);

        var reopened = new ThrowingGameProjects(storage);
        Assert.AreEqual(pose, await reopened.LoadCalibrationAsync(scene, default));
        if (overhead)
        {
            pose = pose with { Gravity = new(21, -17) };
            await store.SaveCalibrationAsync(scene, pose, default);
            Assert.AreEqual(pose, await reopened.LoadCalibrationAsync(scene, default));
        }
        var path = Directory.EnumerateFiles(files.Root, "*.calibration", SearchOption.AllDirectories).Single();
        using var binary = new BinaryReader(File.OpenRead(path));
        const string magic = "LOPATAGUN-COLLISION/1\n";
        Assert.AreEqual(magic, Encoding.UTF8.GetString(binary.ReadBytes(magic.Length)));
        var length = binary.ReadInt32();
        using var document = JsonDocument.Parse(binary.ReadBytes(length));
        var header = document.RootElement;
        var provenance = header.GetProperty("provenance");
        Assert.AreEqual("LOPATA", provenance.GetProperty("program").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(provenance.GetProperty("programVersion").GetString()));
        Assert.AreEqual(overhead ? "throwing-games/collision/top" : "throwing-games/collision/side",
            provenance.GetProperty("scenario").GetString());
        Assert.AreEqual("not-applicable", provenance.GetProperty("modelHistory").GetString());
        Assert.AreNotEqual(default(DateTimeOffset), provenance.GetProperty("createdUtc").GetDateTimeOffset());
        var storedScene = header.GetProperty("scene");
        Assert.AreEqual(scene.SourceHash, storedScene.GetProperty("sourceHash").GetString());
        Assert.IsFalse(storedScene.TryGetProperty("sourcePath", out _));
        var storedPose = header.GetProperty("value");
        Assert.AreEqual(-180d, storedPose.GetProperty("rotationX").GetDouble());
        Assert.AreEqual(overhead, storedPose.TryGetProperty("gravity", out var gravity));
        if (overhead)
        {
            Assert.AreEqual(21d, gravity.GetProperty("pitch").GetDouble());
            Assert.AreEqual(-17d, gravity.GetProperty("roll").GetDouble());
        }
        Assert.AreEqual(binary.BaseStream.Length, binary.BaseStream.Position);
    }

    [TestMethod]
    public async Task CalibrationIsBoundToTheCurrentSceneAndInvalidSavesKeepTheLastPose()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = CreateProject(store, files, ThrowingGamePerspective.Top);
        var scene = await store.GetCollisionSceneAsync(project, default);
        var pose = new ThrowingGameCalibrationPose(.39, .72, 25, -30, 5);
        await store.SaveCalibrationAsync(scene, pose, default);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SaveCalibrationAsync(scene,
            pose with { FootU = double.NaN }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SaveCalibrationAsync(scene,
            pose with { RotationZ = 181 }, default));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SaveCalibrationAsync(scene,
            pose with { Gravity = new(0, 76) }, default));
        Assert.AreEqual(pose, await store.LoadCalibrationAsync(scene, default));

        project = store.SaveWorld(project, project.WorldSettings, null, scene.Layout with { ViewX = .1, ViewWidth = .8 });
        var revised = await store.GetCollisionSceneAsync(project, default);
        Assert.AreEqual(scene.SourceHash, revised.SourceHash);
        Assert.IsNull(await store.LoadCalibrationAsync(revised, default));
        Assert.IsNull(await store.LoadCalibrationAsync(scene, default));
        var stale = await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveCalibrationAsync(scene, new(), default));
        Assert.AreEqual("ThrowingGames.Collision.SceneChanged", stale.Message);

        project = store.SaveWorld(project, project.WorldSettings, null, scene.Layout);
        Assert.AreEqual(scene, await store.GetCollisionSceneAsync(project, default));
        Assert.AreEqual(pose, await store.LoadCalibrationAsync(scene, default));
    }

    private static ThrowingGameProject CreateProject(ThrowingGameProjects store, VideoPreparationTests.TestFiles files,
        ThrowingGamePerspective perspective)
    {
        var image = files.File("calibration-scene.png");
        using (var bitmap = new SKBitmap(80, 60))
        {
            bitmap.Erase(SKColors.SlateBlue);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = File.Create(image);
            png.SaveTo(stream);
        }
        return store.SaveWorld(store.Create("Calibration"), new(perspective), image);
    }
}
