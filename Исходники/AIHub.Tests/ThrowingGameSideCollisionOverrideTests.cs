using System.IO.Compression;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using static AIHub.Tests.ThrowingGameCollisionStageTests;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSideCollisionOverrideTests
{
    [TestMethod]
    public void WhereTheMiddleOwnsThePixelGroundAndObstacleRolesOverrideDefaultCollision()
    {
        const int size = 20;
        var floor = new byte[size * size];
        var obstacles = new byte[size * size];
        var middle = new byte[size * size];
        var foreground = new byte[size * size];
        for (var x = 1; x <= 8; x++)
            Set(middle, floor, x, 12);
        Set(middle, floor, 13, 4);
        foreground[4 * size + 13] = 1;
        Set(middle, obstacles, 10, 14);
        Set(middle, obstacles, 11, 14);
        foreground[14 * size + 11] = 1;
        middle[13 * size + 9] = 1;
        var data = new ThrowingGameSideCollisionData(size, size, foreground, middle, new byte[size * size], new(),
            floor, obstacles);

        var inferred = ThrowingGameSideSceneAssembly.Build(data, null, default);
        Assert.AreEqual(new ThrowingGameSideGround(.05, .6, .45, .6), inferred.Ground);
        Assert.AreEqual(0, inferred.Obstacles[12 * size + 5]);
        Assert.AreEqual(1, inferred.Obstacles[14 * size + 10]);
        Assert.AreEqual(0, inferred.Obstacles[14 * size + 11]);
        Assert.AreEqual(1, inferred.Owners[4 * size + 13]);

        var manual = new ThrowingGameSideGround(0, .55, 1, .55);
        var assembled = ThrowingGameSideSceneAssembly.Build(data with { Settings = new(1, 1, manual) }, null, default);
        Assert.AreEqual(manual, assembled.Ground);
        Assert.AreEqual(0, assembled.Obstacles[13 * size + 9]);
        Assert.AreEqual(1, assembled.Obstacles[14 * size + 10]);
        var surface = ThrowingGameCalibrationTrialSurface.Side(data, 1, 1, assembly: assembled);
        Assert.IsNotNull(surface.Contact(new Point3D(.025, -.225, 0), .01));
        Assert.IsNull(surface.Contact(new Point3D(.075, -.225, 0), .01));

        static void Set(byte[] middle, byte[] role, int x, int y) => middle[y * size + x] = role[y * size + x] = 1;
    }

    [TestMethod]
    public void MarkedFloorsUseNumericDepthAndMarkedObstaclesWinOverArchiveSupport()
    {
        using var files = new VideoPreparationTests.TestFiles();
        const int size = 40;
        const int archiveSupport = 36 * size + 8;
        const int markedFloor = 26 * size + 6;
        var empty = new byte[size * size];
        var middle = Enumerable.Repeat((byte)1, size * size).ToArray();
        var floor = new byte[size * size];
        var obstacles = new byte[size * size];
        obstacles[archiveSupport] = 1;
        for (var y = 26; y <= 35; y++)
        for (var x = 6; x <= 30; x++)
            floor[y * size + x] = 1;
        using (var archive = ZipFile.Open(files.File("geometry.npz"), ZipArchiveMode.Create))
        {
            WriteArray(archive, "source_size", "<i8", "(2,)", writer => WriteInts(writer, size, size));
            WriteArray(archive, "native_crop", "<i8", "(4,)", writer => WriteInts(writer, 0, 0, size, size));
            WriteArray(archive, "model_size", "<i8", "(2,)", writer => WriteInts(writer, size, size));
            WriteArray(archive, "model_crop", "<i8", "(4,)", writer => WriteInts(writer, 0, 0, size, size));
            WriteArray(archive, "intrinsics", "<f4", "(3, 3)", writer =>
            {
                foreach (var value in new[] { 1f, 0, .5f, 0, 1, .5f, 0, 0, 1 }) writer.Write(value);
            });
            WriteArray(archive, "depth", "<f4", "(40, 40)", writer =>
            {
                // The marked floor is Y = .24 in calibrated camera space. The middle depth median is 2.
                for (var i = 0; i < floor.Length; i++)
                    writer.Write(floor[i] == 1 ? .24f / ((i / size + .5f) / size - .5f) : 2f);
            });
            WriteArray(archive, "support", "|b1", "(40, 40)", writer => writer.Write(obstacles));
            WriteArray(archive, "obstacle", "|b1", "(40, 40)", writer => writer.Write(floor));
        }

        var terrain = new ThrowingGameTerrainResult(Guid.NewGuid().ToString("N"), files.File("scene.png"), new(),
            new(ThrowingGamePerspective.Side, null), null, files.File("height.png"), files.File("distance.png"),
            new(size, size, size, size, [0, 0, size, size], false, [], [], null, .02, 0, [], null, null, false, false), null);
        var data = new ThrowingGameSideCollisionData(size, size, empty, middle, empty, new());
        var baseline = ThrowingGameSideSceneAssembly.Build(data, terrain, default);
        Assert.IsTrue(baseline.UsesDepth);
        Assert.AreEqual(0, baseline.Obstacles[archiveSupport]);
        Assert.AreEqual(1, baseline.Obstacles[markedFloor]);

        var result = ThrowingGameSideSceneAssembly.Build(data with
            { FloorOverrides = floor, ObstacleOverrides = obstacles }, terrain, default);
        Assert.AreEqual(1, result.Obstacles[archiveSupport]);
        Assert.AreEqual(0, result.Obstacles[markedFloor]);
        Assert.IsNotNull(result.Ground);
        Assert.AreEqual(0d, result.Ground.X1, 1e-6);
        Assert.AreEqual(1d, result.Ground.X2, 1e-6);
        Assert.AreEqual(.62, result.Ground.At(.5), 1e-6);
    }
}
