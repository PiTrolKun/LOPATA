using System.IO;
using System.Numerics;

namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameCollisionVertex(double X, double Y, double Z, double U, double V);

internal sealed class ThrowingGameCollisionHeightmap(int width, int height, float[] heights, double spanX, double spanZ,
    int stitchedSamples = 0, byte[]? corrections = null)
{
    internal int Width => width;
    internal int Height => height;
    internal int StitchedSamples => stitchedSamples;
    internal ReadOnlySpan<float> Heights => heights;
    internal ReadOnlySpan<byte> Corrections => corrections;

    internal ThrowingGameCollisionMesh Build(ThrowingGameTopCollisionSettings settings, CancellationToken token = default) =>
        ThrowingGameCollisionMesh.Build(width, height, heights, spanX, spanZ, settings, token);
}

internal sealed partial class ThrowingGameCollisionMesh
{
    [Flags]
    private enum Corners : byte
    {
        None = 0,
        Northwest = 1,
        Southwest = 2,
        Southeast = 4,
        Northeast = 8,
        All = Northwest | Southwest | Southeast | Northeast
    }

    private readonly ThrowingGameCollisionVertex[] _vertices;
    private readonly int[] _indices;
    private readonly int[] _cellOffsets;
    private readonly int[] _columns;
    private readonly int[] _rows;

    private ThrowingGameCollisionMesh(ThrowingGameCollisionVertex[] vertices, int[] indices, int[] cellOffsets,
        int[] columns, int[] rows, double spanX, double spanZ, double minHeight, double maxHeight)
    {
        _vertices = vertices;
        _indices = indices;
        _cellOffsets = cellOffsets;
        _columns = columns;
        _rows = rows;
        SpanX = spanX;
        SpanZ = spanZ;
        MinHeight = minHeight;
        MaxHeight = maxHeight;
    }

    internal double SpanX { get; }
    internal double SpanZ { get; }
    internal double MinHeight { get; }
    internal double MaxHeight { get; }
    internal ReadOnlySpan<ThrowingGameCollisionVertex> Vertices => _vertices;
    internal ReadOnlySpan<int> Indices => _indices;
    internal int TriangleCount => _indices.Length / 3;
    internal int LongestSampleAxis => Math.Max(_columns.Length, _rows.Length);

    internal static string ArchivePath(ThrowingGameTerrainResult terrain) =>
        Path.Combine(Path.GetDirectoryName(terrain.HeightPath)!, "geometry.npz");

    internal static ThrowingGameCollisionHeightmap Read(ThrowingGameTerrainResult terrain, CancellationToken token = default) =>
        ThrowingGameCollisionHeightmapArchive.Read(terrain, token);

    internal static ThrowingGameCollisionMesh Build(int width, int height, ReadOnlySpan<float> heights, double spanX, double spanZ,
        ThrowingGameTopCollisionSettings settings, CancellationToken token)
    {
        if (width < 2 || height < 2 || (long)width * height != heights.Length || !double.IsFinite(spanX)
            || !double.IsFinite(spanZ) || spanX <= 0 || spanZ <= 0 || !settings.IsValid)
            throw new ArgumentException("ThrowingGames.Collision.Top.Unavailable");

        var longest = Math.Max(width, height);
        var ratio = settings.Density is ThrowingGameTopCollisionSettings.OriginalDensity
            ? 1d : Math.Min(1d, (settings.Density - 1d) / (longest - 1));
        var columns = SampleCoordinates(width, ratio);
        var rows = SampleCoordinates(height, ratio);
        var modelIndices = new int[columns.Length * rows.Length];
        var cells = new Corners[(columns.Length - 1) * (rows.Length - 1)];
        var cellOffsets = new int[cells.Length + 1];
        var vertexCount = 0;
        var indexCount = 0;
        var cell = 0;

        // Count the accepted faces and vertices first so the original grid needs only exact output arrays.
        for (var row = 0; row + 1 < rows.Length; row++)
        {
            token.ThrowIfCancellationRequested();
            var top = rows[row];
            var bottom = rows[row + 1];
            for (var column = 0; column + 1 < columns.Length; column++)
            {
                var left = columns[column];
                var right = columns[column + 1];
                var corners = GetCellCorners(heights, width, left, top, right, bottom);
                cells[cell] = corners;
                cellOffsets[cell++] = indexCount;
                if (corners == Corners.None) continue;

                indexCount += corners == Corners.All ? 6 : 3;
                var a = row * columns.Length + column;
                var b = a + columns.Length;
                RegisterVertex(corners, Corners.Northwest, a);
                RegisterVertex(corners, Corners.Southwest, b);
                RegisterVertex(corners, Corners.Southeast, b + 1);
                RegisterVertex(corners, Corners.Northeast, a + 1);
            }
        }
        cellOffsets[cell] = indexCount;

        var geometry = new ThrowingGameCollisionVertex[vertexCount];
        var meshIndices = new int[indexCount];
        var minHeight = vertexCount == 0 ? 0 : double.PositiveInfinity;
        var maxHeight = vertexCount == 0 ? 0 : double.NegativeInfinity;
        for (var row = 0; row < rows.Length; row++)
        {
            token.ThrowIfCancellationRequested();
            var z = rows[row];
            var v = z / (height - 1d);
            for (var column = 0; column < columns.Length; column++)
            {
                var vertex = modelIndices[row * columns.Length + column] - 1;
                if (vertex < 0) continue;
                var x = columns[column];
                var u = x / (width - 1d);
                var elevation = heights[z * width + x] * settings.HeightFactor;
                geometry[vertex] = new((u - .5) * spanX, elevation, (v - .5) * spanZ, u, v);
                minHeight = Math.Min(minHeight, elevation);
                maxHeight = Math.Max(maxHeight, elevation);
            }
        }

        cell = 0;
        for (var row = 0; row + 1 < rows.Length; row++)
        {
            token.ThrowIfCancellationRequested();
            for (var column = 0; column + 1 < columns.Length; column++, cell++)
            {
                var corners = cells[cell];
                if (corners == Corners.None) continue;
                var target = cellOffsets[cell];
                var a = row * columns.Length + column;
                var b = a + columns.Length;
                if (corners == Corners.All)
                {
                    meshIndices[target] = meshIndices[target + 3] = modelIndices[a] - 1;
                    meshIndices[target + 1] = modelIndices[b] - 1;
                    meshIndices[target + 2] = meshIndices[target + 4] = modelIndices[b + 1] - 1;
                    meshIndices[target + 5] = modelIndices[a + 1] - 1;
                    continue;
                }

                WriteVertex(corners, Corners.Northwest, a, ref target);
                WriteVertex(corners, Corners.Southwest, b, ref target);
                WriteVertex(corners, Corners.Southeast, b + 1, ref target);
                WriteVertex(corners, Corners.Northeast, a + 1, ref target);
            }
        }

        return new(geometry, meshIndices, cellOffsets, columns, rows, spanX, spanZ, minHeight, maxHeight);

        void RegisterVertex(Corners corners, Corners corner, int sample)
        {
            if ((corners & corner) != 0 && modelIndices[sample] == 0) modelIndices[sample] = ++vertexCount;
        }

        void WriteVertex(Corners corners, Corners corner, int sample, ref int target)
        {
            if ((corners & corner) != 0) meshIndices[target++] = modelIndices[sample] - 1;
        }
    }

    internal bool TryGetHeight(double x, double z, out double height)
    {
        height = default;
        var u = x / SpanX + .5;
        var v = z / SpanZ + .5;
        if (!(u is >= 0 and <= 1) || !(v is >= 0 and <= 1)) return false;
        var sampleX = u * _columns[^1];
        var sampleY = v * _rows[^1];
        var column = FindCell(_columns, sampleX);
        var row = FindCell(_rows, sampleY);
        const double edgeTolerance = 1e-9;
        var firstColumn = column > 0 && Math.Abs(sampleX - _columns[column]) <= edgeTolerance ? column - 1 : column;
        var firstRow = row > 0 && Math.Abs(sampleY - _rows[row]) <= edgeTolerance ? row - 1 : row;
        for (var y = firstRow; y <= row; y++)
        for (var i = firstColumn; i <= column; i++)
        {
            var cell = y * (_columns.Length - 1) + i;
            for (var index = _cellOffsets[cell]; index < _cellOffsets[cell + 1]; index += 3)
            {
                var a = _vertices[_indices[index]];
                var b = _vertices[_indices[index + 1]];
                var c = _vertices[_indices[index + 2]];
                if (Interpolate(u, v, a, b, c, out height)) return true;
            }
        }

        return false;
    }

    private static bool Interpolate(double u, double v, ThrowingGameCollisionVertex a, ThrowingGameCollisionVertex b,
        ThrowingGameCollisionVertex c, out double height)
    {
        height = default;
        var area = (b.V - c.V) * (a.U - c.U) + (c.U - b.U) * (a.V - c.V);
        var first = ((b.V - c.V) * (u - c.U) + (c.U - b.U) * (v - c.V)) / area;
        var second = ((c.V - a.V) * (u - c.U) + (a.U - c.U) * (v - c.V)) / area;
        var third = 1 - first - second;
        const double tolerance = 1e-9;
        if (first < -tolerance || second < -tolerance || third < -tolerance) return false;
        height = first * a.Y + second * b.Y + third * c.Y;
        return true;
    }

    private static int FindCell(int[] samples, double coordinate)
    {
        // Round only for finding an exact boundary. A coordinate may arrive a few ULPs to either side.
        var candidate = Math.Round(coordinate);
        var sample = Math.Abs(coordinate - candidate) <= 1e-9 ? (int)candidate : (int)Math.Floor(coordinate);
        var index = Array.BinarySearch(samples, sample);
        return index < 0 ? ~index - 1 : Math.Min(index, samples.Length - 2);
    }

    private static int[] SampleCoordinates(int original, double ratio)
    {
        var count = Math.Max(2, (int)Math.Round((original - 1) * ratio, MidpointRounding.AwayFromZero) + 1);
        var samples = new int[count];
        for (var index = 0; index < count; index++)
            samples[index] = (int)Math.Round((double)index * (original - 1) / (count - 1), MidpointRounding.AwayFromZero);
        return samples;
    }

    private static bool FiniteCell(ReadOnlySpan<float> heights, int width, int left, int top, int right, int bottom)
    {
        for (var y = top; y <= bottom; y++)
        for (var x = left; x <= right; x++)
            if (!float.IsFinite(heights[y * width + x])) return false;
        return true;
    }

    private static Corners GetCellCorners(ReadOnlySpan<float> heights, int width, int left, int top, int right, int bottom)
    {
        // Every original sample below a simplified cell must belong to the surface.
        if (right - left > 1 || bottom - top > 1)
            return FiniteCell(heights, width, left, top, right, bottom) ? Corners.All : Corners.None;

        var corners =
            (float.IsFinite(heights[top * width + left]) ? Corners.Northwest : Corners.None) |
            (float.IsFinite(heights[bottom * width + left]) ? Corners.Southwest : Corners.None) |
            (float.IsFinite(heights[bottom * width + right]) ? Corners.Southeast : Corners.None) |
            (float.IsFinite(heights[top * width + right]) ? Corners.Northeast : Corners.None);
        return BitOperations.PopCount((uint)corners) >= 3 ? corners : Corners.None;
    }
}
