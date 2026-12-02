using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameLauncherContact(Point3D Point, Vector3D Normal,
    ThrowingGameProjectilePart Part, bool Tip);

internal sealed partial class ThrowingGameCollisionMesh
{
    private const int LauncherTileSize = 12;
    private static readonly ConditionalWeakTable<ThrowingGameCollisionMesh, LauncherTiles> LauncherGrid = new();

    internal ThrowingGameLauncherContact? HitLauncherPrism(ThrowingGameLauncherPrism prism,
        Matrix3D localToScene, Matrix3D sceneToLocal)
    {
        var bounds = Rect3D.Empty;
        foreach (var vertex in prism.Vertices) bounds.Union(localToScene.Transform(vertex));
        if (bounds.Y > MaxHeight || bounds.Y + bounds.SizeY < MinHeight
            || bounds.X > SpanX / 2 || bounds.X + bounds.SizeX < -SpanX / 2
            || bounds.Z > SpanZ / 2 || bounds.Z + bounds.SizeZ < -SpanZ / 2) return null;

        var firstX = Math.Max(0, CellAt(_columns, bounds.X, SpanX) - 1);
        var lastX = CellAt(_columns, bounds.X + bounds.SizeX, SpanX);
        var firstZ = Math.Max(0, CellAt(_rows, bounds.Z, SpanZ) - 1);
        var lastZ = CellAt(_rows, bounds.Z + bounds.SizeZ, SpanZ);
        var tiles = LauncherGrid.GetValue(this, mesh => new(mesh));
        for (var tileZ = firstZ / LauncherTileSize; tileZ <= lastZ / LauncherTileSize; tileZ++)
        for (var tileX = firstX / LauncherTileSize; tileX <= lastX / LauncherTileSize; tileX++)
        {
            var range = tiles.Height[tileZ * tiles.Columns + tileX];
            if (range.Maximum < bounds.Y || range.Minimum > bounds.Y + bounds.SizeY) continue;

            var x0 = Math.Max(firstX, tileX * LauncherTileSize);
            var x1 = Math.Min(lastX, (tileX + 1) * LauncherTileSize - 1);
            var z0 = Math.Max(firstZ, tileZ * LauncherTileSize);
            var z1 = Math.Min(lastZ, (tileZ + 1) * LauncherTileSize - 1);
            for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var cell = z * (_columns.Length - 1) + x;
                for (var index = _cellOffsets[cell]; index < _cellOffsets[cell + 1]; index += 3)
                {
                    var a = Point(_vertices[_indices[index]]);
                    var b = Point(_vertices[_indices[index + 1]]);
                    var c = Point(_vertices[_indices[index + 2]]);
                    if (Math.Max(a.Y, Math.Max(b.Y, c.Y)) < bounds.Y
                        || Math.Min(a.Y, Math.Min(b.Y, c.Y)) > bounds.Y + bounds.SizeY) continue;
                    if (!prism.ClipTriangle(sceneToLocal.Transform(a), sceneToLocal.Transform(b),
                        sceneToLocal.Transform(c), out var contact)) continue;
                    var normal = Vector3D.CrossProduct(b - a, c - a);
                    if (normal.LengthSquared < 1e-18) continue;
                    normal.Normalize();
                    return new(localToScene.Transform(contact), normal, prism.Part, contact.Y <= .044);
                }
            }
        }
        return null;
    }

    private sealed class LauncherTiles
    {
        internal LauncherTiles(ThrowingGameCollisionMesh mesh)
        {
            var cols = mesh._columns.Length - 1;
            var rows = mesh._rows.Length - 1;
            Columns = (cols + LauncherTileSize - 1) / LauncherTileSize;
            Height = new (double Minimum, double Maximum)[Columns * ((rows + LauncherTileSize - 1) / LauncherTileSize)];
            Array.Fill(Height, (double.PositiveInfinity, double.NegativeInfinity));
            for (var z = 0; z < rows; z++)
            for (var x = 0; x < cols; x++)
            {
                var cell = z * cols + x;
                ref var range = ref Height[z / LauncherTileSize * Columns + x / LauncherTileSize];
                for (var index = mesh._cellOffsets[cell]; index < mesh._cellOffsets[cell + 1]; index++)
                {
                    var y = mesh._vertices[mesh._indices[index]].Y;
                    range.Minimum = Math.Min(range.Minimum, y);
                    range.Maximum = Math.Max(range.Maximum, y);
                }
            }
        }

        internal int Columns { get; }
        internal (double Minimum, double Maximum)[] Height { get; }
    }
}
