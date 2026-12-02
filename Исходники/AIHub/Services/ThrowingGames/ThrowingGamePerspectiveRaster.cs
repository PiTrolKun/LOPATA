using System.IO;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ProfessionalImages;
using Lopata.Updates;
using Point = System.Windows.Point;

namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameTilt(double Horizontal, double Vertical)
{
    internal const double Limit = 60;
    internal const double ManualLimit = 15;

    [JsonIgnore]
    public double Degrees => Math.Sqrt(Horizontal * Horizontal + Vertical * Vertical);

    internal bool IsValid => double.IsFinite(Degrees) && Degrees <= Limit + 1e-8;
    internal bool RequiresAi => Degrees > ManualLimit + 1e-8;

    internal static ThrowingGameTilt FromDirection(double horizontal, double vertical)
    {
        var distance = Math.Sqrt(horizontal * horizontal + vertical * vertical);
        if (distance == 0) return default;
        var degrees = Math.Round(Math.Min(1, distance) * Limit, 1);
        var scale = degrees / distance;
        return new(horizontal * scale, vertical * scale);
    }
}

internal readonly record struct ThrowingGameImagePoint(double X, double Y);

internal sealed record ThrowingGameHorizon(ThrowingGameImagePoint First, ThrowingGameImagePoint Second, ThrowingGameImagePoint Third)
{
    [JsonIgnore]
    internal bool IsValid
    {
        get
        {
            var points = new[] { First, Second, Third };
            return points.All(point => point.X is >= 0 and <= 1 && point.Y is >= 0 and <= 1)
                && points.Distinct().Count() == 3 && points.Max(point => point.X) - points.Min(point => point.X) >= 0.08;
        }
    }

    internal (double Slope, double CenterY) Fit()
    {
        var points = new[] { First, Second, Third };
        var meanX = points.Average(point => point.X);
        var meanY = points.Average(point => point.Y);
        var slope = points.Sum(point => (point.X - meanX) * (point.Y - meanY))
            / points.Sum(point => (point.X - meanX) * (point.X - meanX));
        return (slope, meanY + slope * (0.5 - meanX));
    }
}

internal static class ThrowingGamePerspectiveRaster
{
    internal static BitmapSource ReadImage(string path, int? maximumPreviewSide = null)
    {
        SafeUpdatePath.RejectLinks(path);
        using var stream = File.OpenRead(path);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var (width, height) = (frame.PixelWidth, frame.PixelHeight);
        if (maximumPreviewSide is null && !ProfessionalImageCanvas.SupportedSize(width, height))
            throw new InvalidDataException("Generation.InvalidInput");

        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (maximumPreviewSide is { } side && Math.Max(width, height) > side)
        {
            if (width >= height) bitmap.DecodePixelWidth = side;
            else bitmap.DecodePixelHeight = side;
        }
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    internal static BitmapSource Render(BitmapSource source, ThrowingGameTilt tilt, CancellationToken token,
        ThrowingGameHorizon? horizon = null) => Render(source, tilt, token, horizon, fitScene: false);

    internal static BitmapSource CropGameFrame(BitmapSource source, ThrowingGameLayout layout)
    {
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var left = Math.Clamp((int)Math.Floor(layout.ViewX * width), 0, width - 1);
        var top = Math.Clamp((int)Math.Floor(layout.ViewY * height), 0, height - 1);
        var right = Math.Clamp((int)Math.Ceiling((layout.ViewX + layout.ViewWidth) * width), left + 1, width);
        var bottom = Math.Clamp((int)Math.Ceiling((layout.ViewY + layout.ViewHeight) * height), top + 1, height);
        if (left == 0 && top == 0 && right == width && bottom == height) return source;
        var cropped = new CroppedBitmap(source, new Int32Rect(left, top, right - left, bottom - top));
        cropped.Freeze();
        return cropped;
    }

    internal static BitmapSource RenderGuide(BitmapSource source, ThrowingGameTilt tilt, CancellationToken token) =>
        Render(source, tilt, token, null, fitScene: true);

    private static BitmapSource Render(BitmapSource source, ThrowingGameTilt tilt, CancellationToken token,
        ThrowingGameHorizon? horizon, bool fitScene)
    {
        token.ThrowIfCancellationRequested();
        if (!tilt.IsValid || horizon is { IsValid: false }) throw new ArgumentException("Generation.InvalidInput");
        if (tilt.Degrees < 1e-8) return source;

        int width = source.PixelWidth, height = source.PixelHeight;
        if (!ProfessionalImageCanvas.SupportedSize(width, height))
            throw new InvalidDataException("Generation.InvalidInput");
        var pixels = source.Format == PixelFormats.Pbgra32 ? source
            : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var stride = checked(width * 4);
        var input = new byte[checked(stride * height)];
        var output = new byte[input.Length];
        pixels.CopyPixels(input, stride, 0);
        var map = CreateMap(tilt, horizon, fitScene);
        var background = fitScene ? EdgeColor(input, width, height, stride) : new byte[4];
        double halfWidth = (width - 1) / 2d, halfHeight = (height - 1) / 2d;
        for (var row = 0; row < height; row++)
        {
            token.ThrowIfCancellationRequested();
            var y = height == 1 ? 0 : row / halfHeight - 1;
            for (var column = 0; column < width; column++)
            {
                var x = width == 1 ? 0 : column / halfWidth - 1;
                var point = map.Project(x, y);
                var destination = row * stride + column * 4;
                if (fitScene && (point.X is < -1 or > 1 || point.Y is < -1 or > 1))
                {
                    background.CopyTo(output.AsSpan(destination, 4));
                    continue;
                }
                var sourceX = Math.Clamp((point.X + 1) * halfWidth, 0, width - 1);
                var sourceY = Math.Clamp((point.Y + 1) * halfHeight, 0, height - 1);
                var left = (int)sourceX;
                var top = (int)sourceY;
                var right = Math.Min(left + 1, width - 1);
                var bottom = Math.Min(top + 1, height - 1);
                var fx = sourceX - left;
                var fy = sourceY - top;
                int upperLeft = top * stride + left * 4, upperRight = top * stride + right * 4;
                int lowerLeft = bottom * stride + left * 4, lowerRight = bottom * stride + right * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    var upper = input[upperLeft + channel] * (1 - fx) + input[upperRight + channel] * fx;
                    var lower = input[lowerLeft + channel] * (1 - fx) + input[lowerRight + channel] * fx;
                    output[destination + channel] = (byte)Math.Round(upper * (1 - fy) + lower * fy);
                }
            }
        }
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, output, stride);
        result.Freeze();
        return result;
    }

    private static byte[] EdgeColor(byte[] pixels, int width, int height, int stride)
    {
        var sums = new int[3];
        var count = 0;
        for (var x = 0; x < width; x += Math.Max(1, width / 32))
        {
            Sample(x * 4);
            Sample((height - 1) * stride + x * 4);
        }
        for (var y = 0; y < height; y += Math.Max(1, height / 32))
        {
            Sample(y * stride);
            Sample(y * stride + (width - 1) * 4);
        }
        return [(byte)(sums[0] / count), (byte)(sums[1] / count), (byte)(sums[2] / count), 255];

        void Sample(int position)
        {
            for (var channel = 0; channel < 3; channel++)
                sums[channel] += pixels[position + channel];
            count++;
        }
    }

    private static PerspectiveMap CreateMap(ThrowingGameTilt tilt, ThrowingGameHorizon? horizon, bool fitScene)
    {
        var angle = tilt.Degrees * Math.PI / 180;
        var cos = Math.Cos(angle);
        var depth = Math.Sin(angle) / 2;
        var (slope, centerY) = horizon?.Fit() ?? (0, .5);
        var axis = Math.Atan(slope);
        var (sinAxis, cosAxis) = Math.SinCos(axis);
        var x = (tilt.Horizontal * cosAxis - tilt.Vertical * sinAxis) / tilt.Degrees;
        var y = (tilt.Horizontal * sinAxis + tilt.Vertical * cosAxis) / tilt.Degrees;
        var pivotY = Math.Clamp(centerY * 2 - 1, -.8, .8);
        var a = x * x + y * y * cos;
        var b = x * y * (1 - cos);
        var d = y * y + x * x * cos;
        var kx = x * depth;
        var ky = y * depth;
        // Keep the original frame for manual cropping, or fit the projected source inside the AI canvas.
        var scale = fitScene ? double.PositiveInfinity : 1d;
        for (var cx = -1; cx <= 1; cx += 2)
        for (var cornerY = -1; cornerY <= 1; cornerY += 2)
        {
            if (fitScene)
            {
                var qx = (d * cx - b * cornerY) / cos;
                var qy = (a * cornerY - b * cx) / cos;
                var depthAtCorner = 1 - kx * qx - ky * qy;
                scale = Math.Min(scale, depthAtCorner / Math.Max(Math.Abs(qx), Math.Abs(qy)));
                continue;
            }
            var cy = cornerY - pivotY;
            var ny = b * cx + d * cy;
            var availableY = ny >= 0 ? 1 - pivotY : 1 + pivotY;
            var minimum = Math.Max(Math.Abs(a * cx + b * cy), Math.Abs(ny) / availableY);
            scale = Math.Max(scale, minimum - kx * cx - ky * cy);
        }
        return new(a, b, d, kx, ky, scale, pivotY);
    }

    private readonly record struct PerspectiveMap(double A, double B, double D, double X, double Y, double Scale, double PivotY)
    {
        internal Point Project(double x, double y)
        {
            y -= PivotY;
            var divisor = Scale + X * x + Y * y;
            if (divisor <= 0) return new(double.PositiveInfinity, double.PositiveInfinity);
            return new((A * x + B * y) / divisor, PivotY + (B * x + D * y) / divisor);
        }
    }
}
