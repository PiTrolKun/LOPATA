using AIHub.Services.ThrowingGames;
using static AIHub.Services.ThrowingGames.ThrowingGameZonePurpose;
using static AIHub.Services.ThrowingGames.ThrowingGameZoneShape;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameObjectZonesTests
{
    [TestMethod]
    public void TwoPointShapesUsePhysicalDimensionsAcrossAnUnevenFootprint()
    {
        const double ratio = 2;
        ThrowingGameZonePoint[] corners = [new(.25, .35), new(.65, .65)];
        Assert.IsTrue(ThrowingGameObjectZone.TryCreate(ShovelMovement, Rectangle, corners, ratio, out var rectangle));
        Assert.AreEqual(new ThrowingGameZonePoint(.65, .35), rectangle.Vertices[1]);
        Assert.AreEqual(new ThrowingGameZonePoint(.25, .65), rectangle.Vertices[3]);
        Assert.AreEqual(6, rectangle.Triangulate().Length);

        Assert.IsTrue(ThrowingGameObjectZone.TryCreate(ShovelMovement, Square, corners, ratio, out var square));
        Assert.AreEqual(corners[0], square.Vertices[0]);
        Assert.AreEqual(corners[1], square.Vertices[2]);
        var sides = square.Vertices.Select((point, index) => PhysicalLength(point, square.Vertices[(index + 1) % 4])).ToArray();
        foreach (var side in sides) Assert.AreEqual(sides[0], side, 1e-12);
        Assert.AreEqual(6, square.Triangulate().Length);

        var center = new ThrowingGameZonePoint(.5, .5);
        Assert.IsTrue(ThrowingGameObjectZone.TryCreate(EnemySpawn, Circle, [center, new(.625, .5)], ratio, out var circle));
        foreach (var point in circle.Vertices) Assert.AreEqual(.25, PhysicalLength(center, point), 1e-12);
        Assert.AreEqual((circle.Vertices.Length - 2) * 3, circle.Triangulate().Length);
        Assert.IsFalse(ThrowingGameObjectZone.TryCreate(EnemySpawn, Circle, [new(.1, .1), new(.4, .1)], ratio, out _));
        Assert.IsFalse(ThrowingGameObjectZone.TryCreate(ShovelMovement, Rectangle, [new(.2, .2), new(.2, .8)], ratio, out _));

        static double PhysicalLength(ThrowingGameZonePoint first, ThrowingGameZonePoint second) =>
            double.Hypot((second.X - first.X) * ratio, second.Z - first.Z);
    }

    [TestMethod]
    public void ConcaveContourTriangulatesWithoutFillingItsNotchAndRejectsBadBorders()
    {
        ThrowingGameZonePoint[] vertices = [new(0, 0), new(.5, 0), new(1, 0),
            new(1, .4), new(.4, .4), new(.4, 1), new(0, 1)];
        foreach (var path in new[] { vertices, vertices.Reverse().ToArray() })
        {
            Assert.IsTrue(ThrowingGameObjectZone.TryCreate(EnemyMovement, Polygon, path, 1, out var zone));
            var triangles = zone.Triangulate();
            Assert.IsTrue(triangles.Length >= 12);
            var area = 0d;
            foreach (var triangle in triangles.Chunk(3))
            {
                var (a, b, c) = (path[triangle[0]], path[triangle[1]], path[triangle[2]]);
                var cross = (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);
                Assert.IsTrue(cross < 0);
                area -= cross / 2;
                Assert.IsTrue((a.X + b.X + c.X) / 3 <= .4 || (a.Z + b.Z + c.Z) / 3 <= .4);
            }
            Assert.AreEqual(.64, area, 1e-12);
        }

        Assert.IsFalse(ThrowingGameObjectZone.TryCreate(EnemyMovement, Polygon,
            [new(0, 0), new(1, 1), new(0, 1), new(.75, 0)], 1, out _));
        Assert.IsFalse(ThrowingGameObjectZone.TryCreate(EnemyMovement, Polygon,
            [.. vertices, vertices[0]], 1, out _));
        Assert.IsFalse(ThrowingGameObjectZone.TryCreate(EnemyMovement, Polygon,
            [new(0, 0), new(1, 0), new(.5, 0), new(.5, 1), new(0, 1)], 1, out _));
        Assert.IsFalse(ThrowingGameObjectZone.TryCreate(EnemyMovement, Polygon,
            [new(0, 0), new(1, 0), new(double.NaN, 1)], 1, out _));
    }

    [TestMethod]
    public void BothMovementRolesAreRequiredAndSpawnRemainsOptional()
    {
        var empty = ThrowingGameObjectZones.Empty;
        Assert.IsTrue(ThrowingGameObjectZone.TryCreate(ShovelMovement, Rectangle, [new(.1, .1), new(.4, .4)], 1, out var shovel));
        var enemy = shovel with { Purpose = EnemyMovement };
        var spawn = shovel with { Purpose = EnemySpawn };
        Assert.IsFalse(empty.IsComplete);
        var withoutEnemy = empty.WithZone(shovel).WithZone(spawn);
        Assert.IsFalse(withoutEnemy.IsComplete);
        var complete = withoutEnemy.WithZone(enemy);
        Assert.IsTrue(complete.IsComplete);
        Assert.IsTrue(complete.Remove(EnemySpawn).IsComplete);
        Assert.IsFalse(complete.Remove(ShovelMovement).IsComplete);
        Assert.HasCount(3, complete.WithZone(spawn).Zones);
        Assert.IsFalse(new ThrowingGameObjectZones([shovel, enemy, enemy]).IsComplete);
    }
}
