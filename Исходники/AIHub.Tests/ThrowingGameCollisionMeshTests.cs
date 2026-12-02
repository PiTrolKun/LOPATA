using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCollisionMeshTests
{
    [DataRow(384, 4, 384)]
    [DataRow(512, 5, 512)]
    [DataRow(1024, 9, 1024)]
    [DataRow(ThrowingGameTopCollisionSettings.OriginalDensity, 9, 1090)]
    [TestMethod]
    public void MeshUsesTheSelectedDensityOrEveryOriginalSample(int density, int columns, int rows)
    {
        const int width = 9;
        const int height = 1090;
        var source = new ThrowingGameCollisionHeightmap(width, height, new float[width * height], 1, 2);
        var mesh = source.Build(new(Density: density));

        Assert.AreEqual(columns * rows, mesh.Vertices.Length);
        Assert.AreEqual((columns - 1) * (rows - 1) * 2, mesh.TriangleCount);
        Assert.IsTrue(mesh.TryGetHeight(-.5, -1, out var firstHeight));
        Assert.IsTrue(mesh.TryGetHeight(.5, 1, out var lastHeight));
        Assert.AreEqual(0d, firstHeight);
        Assert.AreEqual(0d, lastHeight);
    }

    [TestMethod]
    public void ColliderUsesOriginalElevationsAndDistinguishesLowAndHighPaths()
    {
        const int side = 5;
        var samples = new float[side * side];
        samples[12] = .375f;
        var source = new ThrowingGameCollisionHeightmap(side, side, samples, 2, 2);
        var mesh = source.Build(new());

        foreach (var vertex in mesh.Vertices)
        {
            var column = (int)Math.Round(vertex.U * (side - 1));
            var row = (int)Math.Round(vertex.V * (side - 1));
            Assert.AreEqual((double)samples[row * side + column], vertex.Y);
        }

        Assert.IsTrue(mesh.TryGetHeight(0, 0, out var peak));
        Assert.AreEqual(.375, peak, 1e-12);
        Assert.IsTrue(Touches(mesh, .2));
        Assert.IsFalse(Touches(mesh, .6));

        var raised = source.Build(new(HeightFactor: 2));
        Assert.IsTrue(raised.TryGetHeight(0, 0, out var exaggerated));
        Assert.AreEqual(.75, exaggerated, 1e-12);
        Assert.IsTrue(Touches(raised, .6));

        static bool Touches(ThrowingGameCollisionMesh collider, double apex)
        {
            for (var sample = 1; sample < 100; sample++)
            {
                var t = sample / 100d;
                var trajectory = .025 + (apex - .025) * 4 * t * (1 - t);
                if (collider.TryGetHeight(t * 2 - 1, 0, out var surface) && trajectory <= surface) return true;
            }

            return false;
        }
    }

    [TestMethod]
    public void MeshLeavesInteriorHolesOpenAtBothReferenceAndLowerDensities()
    {
        const int side = 65;
        var samples = new float[side * side];
        samples[32 * side + 32] = float.NaN;
        var source = new ThrowingGameCollisionHeightmap(side, side, samples, 2, 2);
        foreach (var density in new[] { 256, ThrowingGameTopCollisionSettings.MinimumDensity })
        {
            var mesh = source.Build(new(Density: density));
            Assert.IsFalse(mesh.TryGetHeight(0, 0, out _));
            Assert.IsTrue(mesh.TryGetHeight(.5, .5, out var plane));
            Assert.AreEqual(0d, plane, 1e-12);
            foreach (var vertex in mesh.Vertices) Assert.IsTrue(double.IsFinite(vertex.Y));
        }
    }

    [TestMethod]
    public void ReferenceCellRetainsOnlyTheTriangleWithThreeValidCorners()
    {
        var source = new ThrowingGameCollisionHeightmap(2, 2, [float.NaN, 4, 2, 3], 1, 1);
        var mesh = source.Build(new());
        Assert.AreEqual(1, mesh.TriangleCount);
        Assert.IsFalse(mesh.TryGetHeight(-.4, -.4, out _));
        Assert.IsTrue(mesh.TryGetHeight(.25, .25, out var height));
        Assert.AreEqual(3d, height, 1e-12);
    }

    [DataRow(129, 1d)]
    [DataRow(257, 10d)]
    [TestMethod]
    public void StitchedSurfaceClosesAThinCrackBeforeScaling(int side, double unit)
    {
        var samples = new float[side * side];
        var middle = side / 2;
        for (var row = 0; row < side; row++)
        for (var col = 0; col < side; col++)
            samples[row * side + col] = (float)((col < middle ? .10 : .11) * unit);

        var crackWidth = (side - 1) / 128;
        RemoveRectangle(samples, side, middle, side / 4, crackWidth, side / 2);
        var original = samples.ToArray();

        var stitched = ThrowingGameCollisionGapStitcher.Stitch(
            side, side, samples, null, 2 * unit, 2 * unit, CancellationToken.None);
        Assert.IsGreaterThan(0, stitched);
        var firstFilledSample = (.10 + .01 / (crackWidth + 1)) * unit;
        Assert.AreEqual(firstFilledSample, (double)samples[middle * side + middle], 1e-6 * unit);
        for (var i = 0; i < samples.Length; i++)
            if (float.IsFinite(original[i])) Assert.AreEqual(original[i], samples[i]);

        var source = new ThrowingGameCollisionHeightmap(side, side, samples, 2 * unit, 2 * unit);
        var flat = source.Build(new(HeightFactor: .25, Density: ThrowingGameTopCollisionSettings.OriginalDensity));
        var raised = source.Build(new(HeightFactor: 2, Density: ThrowingGameTopCollisionSettings.OriginalDensity));
        CollectionAssert.AreEqual(flat.Indices.ToArray(), raised.Indices.ToArray());
        Assert.IsTrue(flat.TryGetHeight(0, 0, out var flatHeight));
        Assert.IsTrue(raised.TryGetHeight(0, 0, out var raisedHeight));
        Assert.AreEqual(flatHeight * 8, raisedHeight, 1e-9 * unit);
        Assert.IsTrue(source.Build(new(Density: 64)).TryGetHeight(0, 0, out _));
        Assert.AreEqual(flat.Vertices.Length, raised.Vertices.Length);
        for (var i = 0; i < flat.Vertices.Length; i++)
        {
            var vertex = flat.Vertices[i];
            Assert.AreEqual(vertex with { Y = vertex.Y * 8 }, raised.Vertices[i]);
        }
    }

    [TestMethod]
    public void StitchingPreservesTheOuterBoundarySkyAndBroadHoles()
    {
        const int side = 129;
        var samples = new float[side * side];
        var sky = new byte[samples.Length];
        RemoveRectangle(samples, side, 12, 0, 2, 30);
        RemoveRectangle(samples, side, 35, 35, 24, 24);
        RemoveRectangle(samples, side, 82, 35, 2, 30);
        RemoveRectangle(samples, side, 82, 84, 2, 30);
        for (var row = 35; row < 65; row++)
            Array.Fill(sky, (byte)1, row * side + 82, 2);

        var stitched = ThrowingGameCollisionGapStitcher.Stitch(side, side, samples, sky, 2, 2, CancellationToken.None);

        Assert.IsGreaterThan(0, stitched, "The nearby unmasked interior crack should be filled.");
        Assert.IsTrue(float.IsNaN(samples[15 * side + 12]), "Keep the notch connected to the outer edge.");
        Assert.IsTrue(float.IsNaN(samples[47 * side + 47]), "Keep the center of an obvious broad hole.");
        Assert.IsTrue(float.IsNaN(samples[50 * side + 82]), "Keep the excluded sky even within the surface.");
        Assert.AreEqual(0f, samples[99 * side + 82]);
    }

    [TestMethod]
    public void StitchingLeavesAGapBetweenSurfacesWithAnExtremeHeightJump()
    {
        const int side = 129;
        var samples = new float[side * side];
        for (var row = 0; row < side; row++)
            Array.Fill(samples, .7f, row * side + 65, side - 65);
        RemoveRectangle(samples, side, 63, 32, 2, 64);

        ThrowingGameCollisionGapStitcher.Stitch(side, side, samples, null, 2, 2, CancellationToken.None);

        Assert.IsTrue(float.IsNaN(samples[64 * side + 64]));
        Assert.AreEqual(0f, samples[64 * side + 62]);
        Assert.AreEqual(.7f, samples[64 * side + 65]);
    }

    private static void RemoveRectangle(float[] samples, int stride, int left, int top, int width, int height)
    {
        for (var row = top; row < top + height; row++)
            Array.Fill(samples, float.NaN, row * stride + left, width);
    }
}
