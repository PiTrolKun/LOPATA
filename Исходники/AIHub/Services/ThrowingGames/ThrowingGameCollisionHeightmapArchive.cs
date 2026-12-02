using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameCollisionHeightmapArchive
{
    private const int MaxSide = 2048;
    private const string Invalid = "ThrowingGames.Collision.Top.Unavailable";
    internal const string ExportedMaskName = "exported-overlay.mask";

    internal static byte[]? ExportAcceptedMask(ThrowingGameTerrainResult terrain, CancellationToken token)
    {
        var path = ThrowingGameCollisionMesh.ArchivePath(terrain);
        SafeUpdatePath.RejectLinks(path);
        using var file = File.OpenRead(path);
        if (file.Length > 128L * 1024 * 1024) throw new InvalidDataException(Invalid);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        var model = ReadIntegers(archive, "model_size.npy", 2);
        var crop = ReadIntegers(archive, "model_crop.npy", 4);
        if (!ValidCrop(model, crop) || model.Any(side => side > MaxSide)) throw new InvalidDataException(Invalid);
        return ThrowingGameAcceptedObjectMask.Read(terrain, model, crop, token);
    }

    internal static ThrowingGameCollisionHeightmap Read(ThrowingGameTerrainResult terrain, CancellationToken token)
    {
        var path = ThrowingGameCollisionMesh.ArchivePath(terrain);
        SafeUpdatePath.RejectLinks(path);
        using var file = File.OpenRead(path);
        if (file.Length > 128L * 1024 * 1024) throw new InvalidDataException(Invalid);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        var source = ReadIntegers(archive, "source_size.npy", 2);
        var original = ReadIntegers(archive, "native_crop.npy", 4);
        var model = ReadIntegers(archive, "model_size.npy", 2);
        var crop = ReadIntegers(archive, "model_crop.npy", 4);
        var summary = terrain.Summary;
        if (source[0] != summary.SourceWidth || source[1] != summary.SourceHeight
            || !ValidCrop(source, original) || !ValidCrop(model, crop) || model.Any(side => side > MaxSide)
            || summary.Crop is not [var left, var top, var cropWidth, var cropHeight]
            || original[0] != left || original[1] != top || original[2] - original[0] != cropWidth
            || original[3] - original[1] != cropHeight || cropWidth != summary.Width || cropHeight != summary.Height)
            throw new InvalidDataException(Invalid);

        for (var edge = 0; edge < crop.Length; edge++)
        {
            var axis = edge % 2;
            var tolerance = .5 / source[axis] + .5 / model[axis] + 1e-9;
            if (Math.Abs((double)original[edge] / source[axis] - (double)crop[edge] / model[axis]) > tolerance)
                throw new InvalidDataException(Invalid);
        }

        var width = crop[2] - crop[0];
        var height = crop[3] - crop[1];
        if (width < 2 || height < 2) throw new InvalidDataException(Invalid);
        var values = ReadHeights(archive, width, height, token);
        var spanX = 1d;
        if (summary.Metric)
        {
            var scale = terrain.Scale ?? throw new InvalidDataException(Invalid);
            var lineX = (scale.X2 - scale.X1) * source[0];
            var lineY = (scale.Y2 - scale.Y1) * source[1];
            spanX = scale.Meters * cropWidth / Math.Sqrt(lineX * lineX + lineY * lineY);
        }

        var spanZ = spanX * cropHeight / cropWidth;
        if (!double.IsFinite(spanX) || !double.IsFinite(spanZ) || spanX <= 0 || spanZ <= 0)
            throw new InvalidDataException(Invalid);
        var sky = ReadMask(archive, "sky.npy", width, height, token);
        var originalValues = values.ToArray();
        var support = ReadMask(archive, "support.npy", width, height, token);
        var obstacle = ReadMask(archive, "obstacle.npy", width, height, token);
        var added = ThrowingGameExportPlayer.IsPackaged
            ? ReadExportedMask(terrain.HeightPath, width * height)
            : ThrowingGameAcceptedObjectMask.Read(terrain, model, crop, token);
        var observed = support is not null || added is not null
            ? ReadObservedElevation(archive, model, crop, width, height, token) : null;
        var stitched = ThrowingGameCollisionSupportRepair.Repair(width, height, values, sky, support, obstacle, observed, spanX, spanZ, token);
        stitched += ThrowingGameCollisionGapStitcher.Stitch(width, height, values, sky, spanX, spanZ, token);
        var raised = ThrowingGameCollisionObjectRelief.Apply(width, height, values, sky, added, observed, spanX, spanZ, token);
        byte[]? corrections = null;
        if (stitched > 0 || raised > 0)
        {
            corrections = new byte[values.Length];
            for (var index = 0; index < values.Length; index++)
            {
                if (!float.IsFinite(values[index]) || values[index] == originalValues[index]) continue;
                corrections[index] = added is not null && added[index] != 0 ? (byte)2 : (byte)1;
            }
        }
        return new(width, height, values, spanX, spanZ, stitched, corrections);
    }

    private static byte[]? ReadExportedMask(string heightPath, int length)
    {
        var path = Path.Combine(Path.GetDirectoryName(heightPath)!, ExportedMaskName);
        if (!File.Exists(path)) return null;
        SafeUpdatePath.RejectLinks(path);
        using var file = File.OpenRead(path);
        if (file.Length != length) throw new InvalidDataException(Invalid);
        var mask = new byte[length];
        file.ReadExactly(mask);
        return mask;
    }

    private static bool ValidCrop(int[] size, int[] crop) => crop[2] > crop[0] && crop[3] > crop[1]
        && crop[2] <= size[0] && crop[3] <= size[1];

    private static int[] ReadIntegers(ZipArchive archive, string name, int count)
    {
        using var input = OpenArray(archive, name, "<i8", [count], count * sizeof(long));
        var values = new int[count];
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        for (var index = 0; index < count; index++)
        {
            input.ReadExactly(buffer);
            var value = BinaryPrimitives.ReadInt64LittleEndian(buffer);
            if (value is < 0 or > int.MaxValue) throw new InvalidDataException(Invalid);
            values[index] = (int)value;
        }

        return values;
    }

    private static float[] ReadHeights(ZipArchive archive, int width, int height, CancellationToken token, string name = "height.npy")
    {
        var values = new float[width * height];
        using var input = OpenArray(archive, name, "<f4", [height, width], values.Length * sizeof(float));
        for (var row = 0; row < height; row++)
        {
            token.ThrowIfCancellationRequested();
            var heights = values.AsSpan(row * width, width);
            var bytes = MemoryMarshal.AsBytes(heights);
            input.ReadExactly(bytes);
            if (!BitConverter.IsLittleEndian)
            {
                for (var column = 0; column < width; column++)
                    heights[column] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(column * sizeof(float))..]);
            }

            if (heights.Contains(float.PositiveInfinity) || heights.Contains(float.NegativeInfinity))
                throw new InvalidDataException(Invalid);
        }

        return values;
    }

    private static byte[]? ReadMask(ZipArchive archive, string name, int width, int height, CancellationToken token)
    {
        if (archive.GetEntry(name) is null) return null;
        var mask = new byte[width * height];
        using var input = OpenArray(archive, name, "|b1", [height, width], mask.Length);
        for (var row = 0; row < height; row++)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(mask.AsSpan(row * width, width));
        }
        return mask;
    }

    private static float[]? ReadObservedElevation(ZipArchive archive, int[] model, int[] crop, int width, int height, CancellationToken token)
    {
        if (archive.GetEntry("depth.npy") is null || archive.GetEntry("intrinsics.npy") is null ||
            archive.GetEntry("normal.npy") is null || archive.GetEntry("datum.npy") is null) return null;
        using var intrinsic = new BinaryReader(OpenArray(archive, "intrinsics.npy", "<f4", [3, 3], 9 * sizeof(float)));
        var matrix = Enumerable.Range(0, 9).Select(_ => intrinsic.ReadSingle()).ToArray();
        if (!matrix.All(float.IsFinite) || matrix[0] <= 0 || matrix[4] <= 0 ||
            matrix[1] != 0 || matrix[3] != 0 || matrix[6] != 0 || matrix[7] != 0 || matrix[8] != 1) return null;
        using var normal = new BinaryReader(OpenArray(archive, "normal.npy", "<f8", [3], 3 * sizeof(double)));
        using var level = new BinaryReader(OpenArray(archive, "datum.npy", "<f8", [], sizeof(double)));
        var nx = normal.ReadDouble() / matrix[0];
        var ny = normal.ReadDouble() / matrix[4];
        var nz = normal.ReadDouble();
        var datum = level.ReadDouble();
        if (!double.IsFinite(nx + ny + nz + datum)) return null;
        var elevations = ReadHeights(archive, width, height, token, "depth.npy");
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var vertical = ((crop[1] + y + .5) / model[1] - matrix[5]) * ny + nz;
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                var horizontal = ((crop[0] + x + .5) / model[0] - matrix[2]) * nx;
                var heightValue = (float)(elevations[index] * (horizontal + vertical) - datum);
                elevations[index] = float.IsFinite(heightValue) ? heightValue : float.NaN;
            }
        }
        return elevations;
    }

    private static Stream OpenArray(ZipArchive archive, string name, string type, int[] size, int bytes)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException(Invalid);
        if (entry.Length < bytes || entry.Length > bytes + 4096 + 12) throw new InvalidDataException(Invalid);
        var input = entry.Open();
        try
        {
            Span<byte> headerStart = stackalloc byte[12];
            input.ReadExactly(headerStart[..10]);
            if (headerStart[0] != 0x93 || !headerStart[1..6].SequenceEqual("NUMPY"u8)
                || headerStart[6] is < 1 or > 3 || headerStart[7] != 0)
                throw new InvalidDataException(Invalid);
            var startLength = headerStart[6] == 1 ? 10 : 12;
            if (startLength == 12) input.ReadExactly(headerStart[10..]);
            var length = startLength == 10
                ? BinaryPrimitives.ReadUInt16LittleEndian(headerStart[8..])
                : BinaryPrimitives.ReadInt32LittleEndian(headerStart[8..]);
            if (length is < 1 or > 4096 || startLength + (long)length + bytes != entry.Length)
                throw new InvalidDataException(Invalid);
            var header = new byte[length];
            input.ReadExactly(header);
            var match = ArrayHeader().Match(Encoding.UTF8.GetString(header));
            if (!match.Success || match.Groups[1].Value != type) throw new InvalidDataException(Invalid);
            var items = match.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (items.Length != size.Length || items.Where((item, index) =>
                    !int.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out var dimension) || dimension != size[index]).Any())
                throw new InvalidDataException(Invalid);
            return input;
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    [GeneratedRegex(@"^\{\s*'descr'\s*:\s*'([^']+)'\s*,\s*'fortran_order'\s*:\s*False\s*,\s*'shape'\s*:\s*\(([0-9,\s]*)\)\s*,?\s*\}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ArrayHeader();
}
