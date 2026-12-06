using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AIHub.Services.VideoEditor;

internal static class VideoMotionSmoothing
{
    internal const string Preset = "MotionSmooth";
    internal const string Revision = "1";
    private const int AnalysisSize = 640;
    private const int GridStep = 12;
    private const int PatchRadius = 3;

    internal static Task RenderAsync(string outgoing, string incoming, string directory, int frames,
        Action<double> progress, CancellationToken token) => Task.Run(() =>
    {
        var first = Read(outgoing);
        var last = Read(incoming);
        if (first.Width != last.Width || first.Height != last.Height || frames < 2)
            throw new InvalidDataException("VideoEditor.GlSettingsInvalid");

        var from = LumaPyramid(first);
        var to = LumaPyramid(last);
        var work = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) };
        var forward = Estimate(from, to, work);
        var backward = Estimate(to, from, work);
        // A vector that cannot track its patch back is likely an occlusion or a false match.
        var outgoingMotion = Reliable(forward, backward);
        var incomingMotion = Reliable(backward, forward);
        var scaleX = from[0].Width / (float)first.Width;
        var scaleY = from[0].Height / (float)first.Height;
        var output = new byte[first.Pixels.Length];

        for (var index = 0; index < frames; index++)
        {
            token.ThrowIfCancellationRequested();
            var file = Path.Combine(directory, "frame-" + index.ToString("D3", CultureInfo.InvariantCulture) + ".png");
            if (index == 0 || index == frames - 1)
                File.Copy(index == 0 ? outgoing : incoming, file);
            else
            {
                var elapsed = index / (float)(frames - 1);
                Parallel.For(0, first.Height, work, y =>
                {
                    for (var x = 0; x < first.Width; x++)
                    {
                        var a = Origin(outgoingMotion, x * scaleX, y * scaleY, elapsed);
                        var b = Origin(incomingMotion, x * scaleX, y * scaleY, 1 - elapsed);
                        var aSample = Locate(first, a.X / scaleX, a.Y / scaleY);
                        var bSample = Locate(last, b.X / scaleX, b.Y / scaleY);
                        var offset = (y * first.Width + x) * 4;
                        for (var channel = 0; channel < 3; channel++)
                            output[offset + channel] = (byte)(
                                (1 - elapsed) * Sample(first, aSample, channel) + elapsed * Sample(last, bSample, channel) + .5f);
                        output[offset + 3] = 255;
                    }
                });
                var bitmap = BitmapSource.Create(first.Width, first.Height, 96, 96, PixelFormats.Bgra32, null, output, first.Width * 4);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                encoder.Save(stream);
            }
            progress((index + 1d) / frames);
        }
    }, token);

    private static Frame Read(string path)
    {
        using var stream = File.OpenRead(path);
        var source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return new(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
    }

    private static Gray[] LumaPyramid(Frame frame)
    {
        var pixels = new byte[frame.Width * frame.Height];
        for (var index = 0; index < pixels.Length; index++)
        {
            var offset = index * 4;
            pixels[index] = (byte)((29 * frame.Pixels[offset] + 150 * frame.Pixels[offset + 1] + 77 * frame.Pixels[offset + 2]) >> 8);
        }
        var fine = new Gray(frame.Width, frame.Height, pixels);
        while (Math.Max(fine.Width, fine.Height) > AnalysisSize) fine = Half(fine);
        var medium = Half(fine);
        return [fine, medium, Half(medium)];
    }

    private static Gray Half(Gray source)
    {
        var width = (source.Width + 1) / 2;
        var height = (source.Height + 1) / 2;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            pixels[y * width + x] = (byte)((source.At(x * 2, y * 2) + source.At(x * 2 + 1, y * 2)
                + source.At(x * 2, y * 2 + 1) + source.At(x * 2 + 1, y * 2 + 1) + 2) / 4);
        return new(width, height, pixels);
    }

    private static Field Estimate(Gray[] from, Gray[] to, ParallelOptions work)
    {
        var columns = (from[0].Width - 1 + GridStep - 1) / GridStep + 1;
        var rows = (from[0].Height - 1 + GridStep - 1) / GridStep + 1;
        var field = new Field(columns, rows, new Motion[columns * rows]);
        Parallel.For(0, rows, work, row =>
        {
            for (var col = 0; col < columns; col++)
            {
                var x = Math.Min(col * GridStep, from[0].Width - 1);
                var y = Math.Min(row * GridStep, from[0].Height - 1);
                var coarse = Match(from[2], to[2], x / 4, y / 4, 0, 0, 8);
                var refined = Match(from[1], to[1], x / 2, y / 2, (int)coarse.X * 2, (int)coarse.Y * 2, 3);
                field.Vectors[row * columns + col] = Match(from[0], to[0], x, y, (int)refined.X * 2, (int)refined.Y * 2, 2);
            }
        });
        return field;
    }

    private static Motion Match(Gray from, Gray to, int x, int y, int dx, int dy, int radius)
    {
        const int side = 2 * PatchRadius + 1;
        Span<byte> patch = stackalloc byte[side * side];
        for (var row = 0; row < side; row++)
        for (var col = 0; col < side; col++)
            patch[row * side + col] = from.At(x + col - PatchRadius, y + row - PatchRadius);

        var best = new Motion(dx, dy, 255);
        var bestCost = int.MaxValue;
        for (var v = dy - radius; v <= dy + radius; v++)
        for (var u = dx - radius; u <= dx + radius; u++)
        {
            var targetX = x + u;
            var targetY = y + v;
            if ((uint)targetX >= (uint)to.Width || (uint)targetY >= (uint)to.Height) continue;
            var penalty = 5 * (Math.Abs(u - dx) + Math.Abs(v - dy)) + Math.Abs(u) + Math.Abs(v);
            var difference = 0;
            for (var row = 0; row < side && difference + penalty < bestCost; row++)
            for (var col = 0; col < side; col++)
                difference += Math.Abs(patch[row * side + col] - to.At(targetX + col - PatchRadius, targetY + row - PatchRadius));
            var cost = difference + penalty;
            if (cost >= bestCost) continue;
            bestCost = cost;
            best = new(u, v, difference / (float)patch.Length);
        }
        return best;
    }

    private static Field Reliable(Field forward, Field backward)
    {
        var vectors = new Motion[forward.Vectors.Length];
        for (var index = 0; index < vectors.Length; index++)
        {
            var vector = forward.Vectors[index];
            var reverse = At(backward, index % forward.Columns * GridStep + vector.X, index / forward.Columns * GridStep + vector.Y);
            var disagreement = Math.Abs(vector.X + reverse.X) + Math.Abs(vector.Y + reverse.Y);
            var reliability = Math.Clamp((52 - vector.Error) / 32, 0, 1) * Math.Clamp((10 - disagreement) / 7, 0, 1);
            vectors[index] = new(vector.X * reliability, vector.Y * reliability, 0);
        }
        return new(forward.Columns, forward.Rows, vectors);
    }

    private static (float X, float Y) Origin(Field field, float x, float y, float amount)
    {
        var initial = At(field, x, y);
        var moved = At(field, x - amount * initial.X, y - amount * initial.Y);
        return (x - amount * moved.X, y - amount * moved.Y);
    }

    private static (float X, float Y) At(Field field, float x, float y)
    {
        x = Math.Clamp(x / GridStep, 0, field.Columns - 1);
        y = Math.Clamp(y / GridStep, 0, field.Rows - 1);
        var left = (int)x;
        var top = (int)y;
        var right = Math.Min(left + 1, field.Columns - 1);
        var bottom = Math.Min(top + 1, field.Rows - 1);
        var a = field.Vectors[top * field.Columns + left];
        var b = field.Vectors[top * field.Columns + right];
        var c = field.Vectors[bottom * field.Columns + left];
        var d = field.Vectors[bottom * field.Columns + right];
        return (Interpolate(a.X, b.X, c.X, d.X, x - left, y - top), Interpolate(a.Y, b.Y, c.Y, d.Y, x - left, y - top));
    }

    private static Pixel Locate(Frame frame, float x, float y)
    {
        x = Math.Clamp(x, 0, frame.Width - 1);
        y = Math.Clamp(y, 0, frame.Height - 1);
        var left = (int)x;
        var top = (int)y;
        return new((top * frame.Width + left) * 4, left == frame.Width - 1 ? 0 : 4,
            top == frame.Height - 1 ? 0 : frame.Width * 4, x - left, y - top);
    }

    private static float Sample(Frame frame, Pixel p, int channel)
    {
        var index = p.Offset + channel;
        return Interpolate(frame.Pixels[index], frame.Pixels[index + p.Right], frame.Pixels[index + p.Down],
            frame.Pixels[index + p.Down + p.Right], p.X, p.Y);
    }

    private static float Interpolate(float a, float b, float c, float d, float x, float y) =>
        (a + (b - a) * x) * (1 - y) + (c + (d - c) * x) * y;

    private sealed record Frame(int Width, int Height, byte[] Pixels);
    private sealed record Field(int Columns, int Rows, Motion[] Vectors);
    private readonly record struct Motion(float X, float Y, float Error);
    private readonly record struct Pixel(int Offset, int Right, int Down, float X, float Y);
    private sealed record Gray(int Width, int Height, byte[] Pixels)
    {
        internal byte At(int x, int y) => Pixels[Math.Clamp(y, 0, Height - 1) * Width + Math.Clamp(x, 0, Width - 1)];
    }
}
