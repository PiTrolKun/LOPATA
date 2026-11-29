using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using SkiaSharp;

namespace AIHub.Services.ProfessionalImages;

internal sealed class ProfessionalImageObjectPlacement
{
    private readonly BitmapSource _basis;
    private readonly LayerMask _selection;
    private readonly LayerMask? _protection;
    private readonly Lazy<BitmapSource> _clearedBasis;

    internal ProfessionalImageRegion SourceRegion { get; }
    internal BitmapSource Cutout { get; }
    internal BitmapSource ClearedBasis => _clearedBasis.Value;

    private ProfessionalImageObjectPlacement(BitmapSource basis, LayerMask selection, LayerMask? protection,
        ProfessionalImageRegion sourceRegion, BitmapSource cutout)
    {
        _basis = basis;
        _selection = selection;
        _protection = protection;
        SourceRegion = sourceRegion;
        Cutout = cutout;
        _clearedBasis = new(() => MakeBitmap(Canvas, RestoreSource(background: null)));
    }

    private ProfessionalImageRegion Canvas => new(0, 0, _basis.PixelWidth, _basis.PixelHeight);

    internal static ProfessionalImageObjectPlacement Prepare(BitmapSource basis, LayerMask selection, LayerMask? protection = null)
    {
        var width = basis.PixelWidth;
        var height = basis.PixelHeight;
        if (!ProfessionalImageCanvas.SupportedSize(width, height) || selection.Length != width * height ||
            protection is not null && protection.Length != selection.Length)
            throw InvalidPlacement();

        var bounds = selection.Bounds(width);
        if (bounds.IsEmpty) throw InvalidPlacement();

        var region = new ProfessionalImageRegion(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        var pixels = ReadPixels(basis, region);
        var visible = false;
        for (var y = 0; y < region.Height; y++)
            for (var x = 0; x < region.Width; x++)
            {
                var canvasIndex = (region.Y + y) * width + region.X + x;
                var offset = (y * region.Width + x) * 4;
                if (!selection[canvasIndex])
                    pixels.AsSpan(offset, 4).Clear();
                else
                {
                    if (protection?[canvasIndex] == true) throw ProtectedPlacement();
                    visible |= pixels[offset + 3] != 0;
                }
            }
        if (!visible) throw InvalidPlacement();
        return new(basis, selection, protection, region, MakeBitmap(region, pixels));
    }

    internal BitmapSource Compose(ProfessionalImageRegion target, BitmapSource? background = null, double angle = 0)
    {
        var canvas = Canvas;
        if (target.MaskSha256 is not null || !ProfessionalImageCanvas.SupportedSize(target.Width, target.Height) ||
            !double.IsFinite(angle) || Math.Abs(angle) > 180 ||
            ProfessionalImageTransform.Bounds(target, angle).Intersect(canvas) is not { } clipped ||
            background is not null && (background.PixelWidth != canvas.Width || background.PixelHeight != canvas.Height))
            throw InvalidPlacement();

        if (target == SourceRegion && background is null && angle == 0) return _basis;

        var overlay = angle == 0 ? ReadScaledCutout(target, clipped) :
            ProfessionalImageTransform.Rasterize(new("cutout", [], Cutout.PixelWidth, Cutout.PixelHeight,
                ReadPixels(Cutout, new(0, 0, Cutout.PixelWidth, Cutout.PixelHeight))),
                null, target, angle, canvas.Width, canvas.Height).Raster.Pixels;
        var pixels = background is null && _clearedBasis.IsValueCreated
            ? ReadPixels(ClearedBasis, canvas) : RestoreSource(background);
        var visible = false;
        for (var y = 0; y < clipped.Height; y++)
            for (var x = 0; x < clipped.Width; x++)
            {
                var offset = (y * clipped.Width + x) * 4;
                if (overlay[offset + 3] == 0) continue;
                var canvasIndex = (clipped.Y + y) * canvas.Width + clipped.X + x;
                if (_protection?[canvasIndex] == true) throw ProtectedPlacement();
                Blend(overlay.AsSpan(offset, 4), pixels.AsSpan(canvasIndex * 4, 4));
                visible = true;
            }
        if (!visible) throw InvalidPlacement();
        return MakeBitmap(canvas, pixels);
    }

    private byte[] RestoreSource(BitmapSource? background)
    {
        var canvas = Canvas;
        var pixels = ReadPixels(_basis, canvas);
        var source = SourceRegion;
        var patch = background is null ? null : ReadPixels(background, source);
        for (var y = 0; y < source.Height; y++)
            for (var x = 0; x < source.Width; x++)
            {
                var canvasIndex = (source.Y + y) * canvas.Width + source.X + x;
                if (!_selection[canvasIndex]) continue;
                var pixel = pixels.AsSpan(canvasIndex * 4, 4);
                if (patch is null) pixel.Clear();
                else patch.AsSpan((y * source.Width + x) * 4, 4).CopyTo(pixel);
            }
        return pixels;
    }

    private byte[] ReadScaledCutout(ProfessionalImageRegion target, ProfessionalImageRegion clipped)
    {
        var input = SourceRegion;
        if (input.Width == target.Width && input.Height == target.Height)
            return ReadPixels(Cutout, clipped.Translate(-target.X, -target.Y));

        var offsetX = target.X - clipped.X;
        var offsetY = target.Y - clipped.Y;
        using var bitmap = new SKBitmap(input.Width, input.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var bytes = ReadPixels(Cutout, new(0, 0, input.Width, input.Height));
        Marshal.Copy(bytes, 0, bitmap.GetPixels(), bytes.Length);
        using var image = SKImage.FromBitmap(bitmap);
        // Resample only the visible portion. The original destination grid still sets the coordinates.
        var info = new SKImageInfo(clipped.Width, clipped.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info) ?? throw InvalidPlacement();
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawImage(image, new SKRect(offsetX, offsetY, offsetX + target.Width, offsetY + target.Height),
            new SKSamplingOptions(SKFilterMode.Linear));
        using var scaled = new SKBitmap(clipped.Width, clipped.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        if (!surface.ReadPixels(scaled.Info, scaled.GetPixels(), scaled.RowBytes, 0, 0)) throw InvalidPlacement();
        return scaled.Bytes;
    }

    internal static void Blend(ReadOnlySpan<byte> foreground, Span<byte> background)
    {
        var alpha = foreground[3];
        if (alpha == 0) return;
        if (alpha == 255 || background[3] == 0)
        {
            foreground.CopyTo(background);
            return;
        }

        var frontWeight = alpha * 255;
        var backWeight = background[3] * (255 - alpha);
        var weight = frontWeight + backWeight;
        for (var channel = 0; channel < 3; channel++)
            background[channel] = (byte)((foreground[channel] * frontWeight + background[channel] * backWeight + weight / 2) / weight);
        background[3] = (byte)((weight + 127) / 255);
    }

    private static byte[] ReadPixels(BitmapSource bitmap, ProfessionalImageRegion region)
    {
        var source = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var stride = checked(region.Width * 4);
        var pixels = new byte[checked(stride * region.Height)];
        source.CopyPixels(new Int32Rect(region.X, region.Y, region.Width, region.Height), pixels, stride, 0);
        return pixels;
    }

    private static BitmapSource MakeBitmap(ProfessionalImageRegion size, byte[] pixels)
    {
        var bitmap = BitmapSource.Create(size.Width, size.Height, 96, 96, PixelFormats.Bgra32, null, pixels, size.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static InvalidDataException InvalidPlacement() => new("ProfessionalImage.MoveObjectInvalid");
    private static InvalidOperationException ProtectedPlacement() => new("ProfessionalImage.MoveObjectProtected");
}
