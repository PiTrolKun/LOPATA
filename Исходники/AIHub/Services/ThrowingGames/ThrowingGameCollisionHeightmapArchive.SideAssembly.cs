using System.IO;
using System.IO.Compression;
using System.Windows.Media.Media3D;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameSideDepth(
    int ModelWidth, int ModelHeight, int Left, int Top, int Width, int Height, float[] Values,
    byte[]? Support, byte[]? Obstacles, double Fx, double Fy, double Cx, double Cy)
{
    internal int Index(double u, double v) =>
        Math.Min(Height - 1, (int)(v * Height)) * Width + Math.Min(Width - 1, (int)(u * Width));

    internal bool IsSupport(int index) =>
        Values[index] > 0 && float.IsFinite(Values[index]) && Support?[index] == 1 && Obstacles?[index] != 1;

    internal Point3D CameraPoint(double u, double v, double z) =>
        new((CameraU(u) - Cx) * z / Fx, ((Top + v * Height) / ModelHeight - Cy) * z / Fy, z);

    internal double CameraU(double u) => (Left + u * Width) / ModelWidth;

    internal double CropV(double v) => (v * ModelHeight - Top) / Height;
}

internal static partial class ThrowingGameCollisionHeightmapArchive
{
    internal static ThrowingGameSideDepth? TryReadSideDepth(ThrowingGameTerrainResult terrain, CancellationToken token)
    {
        if (terrain.Camera.View != ThrowingGamePerspective.Side) return null;
        try
        {
            var path = ThrowingGameCollisionMesh.ArchivePath(terrain);
            SafeUpdatePath.RejectLinks(path);
            using var file = File.OpenRead(path);
            if (file.Length > 128L * 1024 * 1024) return null;
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            if (archive.GetEntry("depth.npy") is null || archive.GetEntry("intrinsics.npy") is null) return null;

            var source = ReadIntegers(archive, "source_size.npy", 2);
            var original = ReadIntegers(archive, "native_crop.npy", 4);
            var model = ReadIntegers(archive, "model_size.npy", 2);
            var crop = ReadIntegers(archive, "model_crop.npy", 4);
            var summary = terrain.Summary;
            if (source[0] != summary.SourceWidth || source[1] != summary.SourceHeight
                || !ValidCrop(source, original) || !ValidCrop(model, crop) || model.Any(side => side > MaxSide)
                || summary.Crop is not [var left, var top, var width, var height]
                || original[0] != left || original[1] != top || original[2] - original[0] != width
                || original[3] - original[1] != height || width != summary.Width || height != summary.Height)
                return null;

            for (var edge = 0; edge < crop.Length; edge++)
            {
                var axis = edge % 2;
                var tolerance = .5 / source[axis] + .5 / model[axis] + 1e-9;
                if (Math.Abs((double)original[edge] / source[axis] - (double)crop[edge] / model[axis]) > tolerance)
                    return null;
            }

            using var intrinsic = new BinaryReader(OpenArray(archive, "intrinsics.npy", "<f4", [3, 3], 9 * sizeof(float)));
            var matrix = Enumerable.Range(0, 9).Select(_ => intrinsic.ReadSingle()).ToArray();
            if (!matrix.All(float.IsFinite) || matrix[0] <= 0 || matrix[4] <= 0
                || matrix[1] != 0 || matrix[3] != 0 || matrix[6] != 0 || matrix[7] != 0 || matrix[8] != 1)
                return null;

            width = crop[2] - crop[0];
            height = crop[3] - crop[1];
            var depth = ReadHeights(archive, width, height, token, "depth.npy");
            return new(model[0], model[1], crop[0], crop[1], width, height, depth,
                ReadMask(archive, "support.npy", width, height, token),
                ReadMask(archive, "obstacle.npy", width, height, token), matrix[0], matrix[4], matrix[2], matrix[5]);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
