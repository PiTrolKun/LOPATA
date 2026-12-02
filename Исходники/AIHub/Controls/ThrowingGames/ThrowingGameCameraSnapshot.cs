using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal static class ThrowingGameCameraSnapshot
{
    private const int MaximumSide = 480;

    internal static (BitmapSource Bitmap, string Encoded)? Take(FrameworkElement viewport)
    {
        var size = viewport.RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return null;
        var scale = Math.Min(1, MaximumSide / Math.Max(size.Width, size.Height));
        var width = Math.Max(1, (int)Math.Round(size.Width * scale));
        var height = Math.Max(1, (int)Math.Round(size.Height * scale));
        var frame = new RenderTargetBitmap(width, height,
            96 * width / size.Width, 96 * height / size.Height, PixelFormats.Pbgra32);
        frame.Render(viewport);
        frame.Freeze();
        using var buffer = new MemoryStream();
        foreach (var quality in new[] { 87, 68 })
        {
            buffer.SetLength(0);
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            encoder.Save(buffer);
            var encoded = Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length);
            if (encoded.Length <= ThrowingGameCameraThumbnails.MaximumEncodedLength) return (frame, encoded);
        }
        return null;
    }

    internal static BitmapSource? Read(string? encoded)
    {
        if (encoded is null) return null;
        try
        {
            using var buffer = new MemoryStream(Convert.FromBase64String(encoded), writable: false);
            var frame = new JpegBitmapDecoder(buffer, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            if (width is <= 0 or > MaximumSide || height is <= 0 or > MaximumSide) return null;
            var bitmap = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
            var stride = width * 3;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
            source.Freeze();
            return source;
        }
        catch (Exception error) when (error is FileFormatException or IOException or FormatException or NotSupportedException
            or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
