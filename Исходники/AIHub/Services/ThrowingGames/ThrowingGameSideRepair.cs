using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameSideRepairLayer { Middle = 2, Background = 3 }

internal sealed record ThrowingGameSideRepairResult(string Id, string Fingerprint, ThrowingGameSideRepairLayer Layer, string Path);

internal sealed record ThrowingGameSideRepairs(string? Middle = null, string? Background = null)
{
    internal ThrowingGameSideRepairs With(ThrowingGameSideRepairLayer layer, string path) =>
        layer == ThrowingGameSideRepairLayer.Middle ? this with { Middle = path } : this with { Background = path };
}

internal static class ThrowingGameSideRepair
{
    internal static string Fingerprint(ThrowingGameCollisionScene scene, ThrowingGameSideSceneAssembly assembly)
    {
        var layout = scene.Layout;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"side-repair/1|{scene.SourceHash}|{layout.ViewX:R}|{layout.ViewY:R}|{layout.ViewWidth:R}|{layout.ViewHeight:R}|{assembly.Data.Width}|{assembly.Data.Height}|")));
        hash.AppendData(assembly.Owners);
        if (assembly.Data.Middle is { } middle) hash.AppendData(middle);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static byte[] HoleCells(ThrowingGameSideSceneAssembly assembly, ThrowingGameSideRepairLayer layer)
    {
        var owners = assembly.Owners;
        var target = (byte)layer;
        var holes = new byte[owners.Length];
        if (Array.IndexOf(owners, target) < 0) return holes;
        if (layer == ThrowingGameSideRepairLayer.Background)
        {
            for (var index = 0; index < owners.Length; index++)
                if (owners[index] is 1 or 2) holes[index] = 1;
            return holes;
        }

        var (width, height) = (assembly.Data.Width, assembly.Data.Height);
        // The middle layer is a cutout. Fill where marked mid-layer pixels or a span between its visible edges indicate a hidden continuation.
        for (var row = 0; row < height; row++) MarkSpan(row * width, 1, width);
        for (var column = 0; column < width; column++) MarkSpan(column, width, height);
        for (var index = 0; index < owners.Length; index++)
            if (owners[index] == 1 && assembly.Data.Middle[index] != 0) holes[index] = 1;
        return holes;

        void MarkSpan(int start, int stride, int count)
        {
            var before = -1;
            for (var i = 0; i < count; i++)
            {
                var cell = start + i * stride;
                if (owners[cell] == target)
                {
                    if (before >= 0)
                        for (var fill = before + stride; fill < cell; fill += stride) holes[fill] = 1;
                    before = cell;
                }
                else if (owners[cell] != 1) before = -1;
            }
        }
    }

    internal static (BitmapSource Reference, byte[] Mask) Prepare(BitmapSource frame, ThrowingGameSideSceneAssembly assembly,
        ThrowingGameSideRepairLayer layer, CancellationToken token)
    {
        const int longestSide = 1280;
        var scale = Math.Min(1, longestSide / (double)Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1) frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        var source = new int[width * height];
        new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(source, width * 4, 0);
        var mask = new byte[source.Length];
        var cells = HoleCells(assembly, layer);
        var (gridWidth, gridHeight) = (assembly.Data.Width, assembly.Data.Height);
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = (2 * y + 1) * gridHeight / (2 * height) * gridWidth;
            for (var x = 0; x < width; x++)
            {
                var cell = row + (2 * x + 1) * gridWidth / (2 * width);
                var index = y * width + x;
                mask[index] = cells[cell];
                if (mask[index] != 0) source[index] = unchecked((int)0xffff00ff);
                else if (assembly.Owners[cell] != (byte)layer) source[index] = unchecked((int)0xff5d626c);
            }
        }
        return (Bitmap(source, width, height), mask);
    }

    internal static BitmapSource? Extract(BitmapSource image, byte[] mask, int width, int height, CancellationToken token)
    {
        var sourceWidth = image.PixelWidth;
        var sourceHeight = image.PixelHeight;
        var source = new int[sourceWidth * sourceHeight];
        new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(source, sourceWidth * 4, 0);
        var result = new int[mask.Length];
        var required = 0;
        var copied = 0;
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = (2 * y + 1) * sourceHeight / (2 * height) * sourceWidth;
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                if (mask[index] == 0) continue;
                required++;
                var pixel = source[row + (2 * x + 1) * sourceWidth / (2 * width)];
                if ((pixel >>> 24) < 230 || ((pixel >> 16 & 255) > 225 && (pixel >> 8 & 255) < 36 && (pixel & 255) > 225)) continue;
                result[index] = pixel | unchecked((int)0xff000000);
                copied++;
            }
        }
        return required > 0 && copied >= .75 * required ? Bitmap(result, width, height) : null;
    }

    private static BitmapSource Bitmap(int[] pixels, int width, int height)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }
}
