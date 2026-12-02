using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGamePartMeshTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EveryPrimitiveHasUnitBoundsAndFacesThatAgreeWithTheirNormals(bool perFace)
    {
        foreach (var shape in Enum.GetValues<ThrowingGamePartShape>())
        {
            var geometry = ThrowingGamePartMesh.Geometry(shape, perFace);
            Assert.AreEqual(new Rect3D(-.5, -.5, -.5, 1, 1, 1), geometry.Bounds, shape.ToString());
            Assert.AreEqual(geometry.Positions.Count, geometry.TextureCoordinates.Count, shape.ToString());
            foreach (var uv in geometry.TextureCoordinates)
                Assert.IsTrue(uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1, $"Invalid texture coordinate {uv} for {shape}.");
            for (var index = 0; index < geometry.TriangleIndices.Count; index += 3)
            {
                var a = geometry.TriangleIndices[index];
                var b = geometry.TriangleIndices[index + 1];
                var c = geometry.TriangleIndices[index + 2];
                var face = Vector3D.CrossProduct(geometry.Positions[b] - geometry.Positions[a],
                    geometry.Positions[c] - geometry.Positions[a]);
                var smooth = geometry.Normals[a] + geometry.Normals[b] + geometry.Normals[c];
                Assert.IsTrue(Vector3D.DotProduct(face, smooth) > 0, $"Incorrect winding in {shape} at triangle {index / 3}.");
            }
        }
    }

    [TestMethod]
    public void EachFlatFaceUsesTheFullImageAreaOrItsOwnAtlasRegion()
    {
        Check(ThrowingGamePartShape.Box, 6);
        Check(ThrowingGamePartShape.Wedge, 5);

        static void Check(ThrowingGamePartShape shape, int expectedFaces)
        {
            var repeated = FaceRegions(ThrowingGamePartMesh.Geometry(shape, true)).ToArray();
            var wrapped = FaceRegions(ThrowingGamePartMesh.Geometry(shape)).ToArray();
            Assert.AreEqual(expectedFaces, repeated.Length);
            Assert.AreEqual(expectedFaces, wrapped.Distinct().Count());
            Assert.IsTrue(repeated.All(region => region == (0d, 0d, 1d, 1d)));
            Assert.IsTrue(wrapped.All(region => region.MaxU - region.MinU < .5 && region.MaxV - region.MinV < .5));
        }

        static IEnumerable<(double MinU, double MinV, double MaxU, double MaxV)> FaceRegions(MeshGeometry3D geometry) =>
            geometry.Normals.Select((normal, index) => (Normal: normal, Uv: geometry.TextureCoordinates[index]))
                .GroupBy(vertex => vertex.Normal)
                .Select(face => (face.Min(vertex => vertex.Uv.X), face.Min(vertex => vertex.Uv.Y),
                    face.Max(vertex => vertex.Uv.X), face.Max(vertex => vertex.Uv.Y)));
    }

    [TestMethod]
    public void CurvedFacesDuplicateSeamPositionsWithoutSpanningTheTexture()
    {
        Check(ThrowingGamePartShape.Sphere, 21);
        Check(ThrowingGamePartShape.Cylinder, 2);

        static void Check(ThrowingGamePartShape shape, int seamVertices)
        {
            var geometry = ThrowingGamePartMesh.Geometry(shape);
            var vertices = geometry.Positions.Select((position, index) =>
                (Position: position, Normal: geometry.Normals[index], Uv: geometry.TextureCoordinates[index])).ToArray();
            var left = vertices.Where(vertex => vertex.Uv.X == 0).ToArray();
            var right = vertices.Where(vertex => vertex.Uv.X == 1).ToArray();
            Assert.AreEqual(seamVertices, left.Length);
            Assert.AreEqual(seamVertices, right.Length);
            foreach (var vertex in left)
                Assert.IsTrue(right.Any(other => other.Position == vertex.Position && other.Normal == vertex.Normal
                    && other.Uv.Y == vertex.Uv.Y));

            var triangles = geometry.TriangleIndices;
            for (var index = 0; index < triangles.Count; index += 3)
            {
                var a = vertices[triangles[index]].Uv.X;
                var b = vertices[triangles[index + 1]].Uv.X;
                var c = vertices[triangles[index + 2]].Uv.X;
                Assert.IsTrue(Math.Max(a, Math.Max(b, c)) - Math.Min(a, Math.Min(b, c)) < .25,
                    $"A {shape} triangle crosses the U seam.");
            }
        }
    }

    [TestMethod]
    public void TransformScalesThenRotatesAroundTheCenterAndTranslatesInMetres()
    {
        var primitive = new ThrowingGamePartPrimitive(SizeX: 2, SizeY: 3, SizeZ: 5, X: 4, Y: 7, Z: -9,
            RotateX: 90, RotateY: 90, RotateZ: 90);
        var transform = ThrowingGamePartMesh.Transform(primitive);
        var center = transform.Transform(new Point3D());
        var x = transform.Transform(new Point3D(.5, 0, 0));
        var y = transform.Transform(new Point3D(0, .5, 0));
        var z = transform.Transform(new Point3D(0, 0, .5));

        Check(new(4, 7, -9), center);
        Check(new(4, 7, -10), x);
        Check(new(4, 8.5, -9), y);
        Check(new(6.5, 7, -9), z);
    }

    private static void Check(Point3D expected, Point3D actual) => Assert.IsTrue((actual - expected).Length < 1e-10,
        $"Expected {expected} and received {actual}.");
}
