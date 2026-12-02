using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameTrialSurfaceTests
{
    [TestMethod]
    public void TopPicksAcrossTheMeshAndReturnsItsSlopedContactNormal()
    {
        var heights = Enumerable.Range(0, 25).Select(index => (float)(index % 5 - 2)).ToArray();
        var mesh = ThrowingGameCollisionMesh.Build(5, 5, heights, 4, 4, new(), default);
        var surface = ThrowingGameCalibrationTrialSurface.Top(mesh, metric: true);

        Assert.IsTrue(surface.TryPick(.75, .25, out var floor));
        Assert.AreEqual(new Point3D(1, 1, -1), floor);
        Assert.IsTrue(surface.Metric);
        Assert.AreEqual(4d, surface.Scale);

        var contact = surface.Contact(new(0, .2, 0), .3);
        Assert.IsNotNull(contact);
        Assert.AreEqual(-Math.Sqrt(.5), contact.Value.Normal.X, 1e-9);
        Assert.AreEqual(Math.Sqrt(.5), contact.Value.Normal.Y, 1e-9);
        Assert.AreEqual(.3 - .2 * Math.Sqrt(.5), contact.Value.Depth, 1e-9);
    }

    [TestMethod]
    public void TopLaunchReferenceDoesNotFillAHole()
    {
        var heights = Enumerable.Repeat(2f, 25).ToArray();
        for (var row = 1; row <= 3; row++)
        for (var column = 1; column <= 3; column++)
            heights[row * 5 + column] = float.NaN;
        var mesh = ThrowingGameCollisionMesh.Build(5, 5, heights, 4, 4, new(), default);
        var surface = ThrowingGameCalibrationTrialSurface.Top(mesh);

        Assert.IsTrue(surface.HasSurface);
        Assert.IsTrue(surface.TryPick(.5, .5, out var floor));
        Assert.AreEqual(new Point3D(0, 2, 0), floor);
        Assert.IsNull(surface.Contact(new(0, 2.1, 0), .25));
        Assert.IsNotNull(surface.Contact(new(-1.8, 2.1, -1.8), .25));
    }

    [TestMethod]
    public void SideUsesOnlyTheCentralLayerAndPicksTheVisibleShape()
    {
        var decorative = Enumerable.Repeat((byte)1, 25).ToArray();
        var middle = new byte[25];
        for (var row = 3; row <= 4; row++)
        for (var column = 1; column <= 3; column++)
            middle[row * 5 + column] = 1;
        var data = new ThrowingGameSideCollisionData(5, 5, decorative, middle, decorative, new());
        var surface = ThrowingGameCalibrationTrialSurface.Side(data, 5, 5);

        Assert.IsTrue(surface.TryPick(.5, .2, out var floor));
        Assert.AreEqual(-.5, floor.Y, 1e-9);
        Assert.IsTrue(surface.TryAim(.5, .2, out var aim));
        Assert.AreEqual(1.5, aim.Y, 1e-9);
        Assert.IsTrue(surface.IsSide);

        var wall = surface.Contact(new(-1.6, -1, 0), .2);
        Assert.IsNotNull(wall);
        Assert.AreEqual(-1d, wall.Value.Normal.X, 1e-9);
        Assert.AreEqual(.1, wall.Value.Depth, 1e-9);
        Assert.IsNull(surface.Contact(new(2, -.4, 0), .2));
    }

    [TestMethod]
    public void SideWithOnlyDecorationsKeepsTheDropPointAndHasNoContact()
    {
        var data = new ThrowingGameSideCollisionData(2, 2, [1, 1, 1, 1], [0, 0, 0, 0], [1, 1, 1, 1], new());
        var surface = ThrowingGameCalibrationTrialSurface.Side(data, 2, 1);

        Assert.IsFalse(surface.HasSurface);
        Assert.IsTrue(surface.TryPick(.75, .75, out var start));
        Assert.AreEqual(new Point3D(.5, -.25, 0), start);
        Assert.IsNull(surface.Contact(start, .2));
    }
}
