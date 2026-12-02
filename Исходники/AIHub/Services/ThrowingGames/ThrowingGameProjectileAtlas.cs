using System.Windows.Media;
using System.Windows.Media.Imaging;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Vector = System.Windows.Vector;

namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameProjectileAtlas
{
    internal const int Version = 1;
    private static readonly ThrowingGameProjectileAtlas Blade = new(ThrowingGameProjectileGeometry.Blade, .045, .92);
    private static readonly ThrowingGameProjectileAtlas Shaft = new(ThrowingGameProjectileGeometry.Shaft, .04, .62);
    private static readonly ThrowingGameProjectileAtlas Grip = new(ThrowingGameProjectileGeometry.Grip, .69, .95);
    private static readonly ThrowingGameProjectileAtlas[] Metal = [Blade];
    private static readonly ThrowingGameProjectileAtlas[] Wood = [Shaft, Grip];
    private readonly double[] _perimeter;
    private readonly Rect _part;
    private readonly Rect _front;
    private readonly Rect _back;
    private readonly Rect _rim;
    private readonly Point[][] _faces;

    private ThrowingGameProjectileAtlas(ThrowingGameProjectileHull hull, double top, double bottom)
    {
        var points = hull.Outline;
        var span = bottom - top;
        var x = points.Min(point => point.X);
        var y = points.Min(point => point.Y);
        _part = new(x, y, points.Max(point => point.X) - x, points.Max(point => point.Y) - y);
        _perimeter = new double[points.Length + 1];
        for (var index = 0; index < points.Length; index++)
            _perimeter[index + 1] = _perimeter[index] + (points[(index + 1) % points.Length] - points[index]).Length;
        var rimHeight = Math.Clamp(.88 * hull.Thickness / _perimeter[^1], .026, span * .27);
        _rim = new(.06, bottom - rimHeight, .88, rimHeight);
        var faceHeight = _rim.Top - .028 - top;
        _front = new(.06, top, .405, faceHeight);
        _back = new(.535, top, .405, faceHeight);
        _faces = [points.Select(point => Face(point, back: false)).ToArray(), points.Select(point => Face(point, back: true)).ToArray()];
    }

    internal static ThrowingGameProjectileAtlas For(ThrowingGameProjectileHull hull) =>
        ReferenceEquals(hull, ThrowingGameProjectileGeometry.Blade) ? Blade :
        ReferenceEquals(hull, ThrowingGameProjectileGeometry.Shaft) ? Shaft : Grip;

    internal Point Face(Point point, bool back)
    {
        var chart = back ? _back : _front;
        var u = (point.X - _part.X) / _part.Width;
        return new(chart.X + (back ? 1 - u : u) * chart.Width,
            chart.Y + (1 - (point.Y - _part.Y) / _part.Height) * chart.Height);
    }

    internal Point Rim(int vertex, bool back) =>
        new(_rim.X + _perimeter[vertex] / _perimeter[^1] * _rim.Width, back ? _rim.Bottom : _rim.Top);

    internal static bool IsSurface(Point point, bool wood)
    {
        foreach (var chart in wood ? Wood : Metal)
        {
            if (chart._rim.Contains(point) || chart._front.Contains(point) && Contains(chart._faces[0], point)
                || chart._back.Contains(point) && Contains(chart._faces[1], point)) return true;
        }
        return false;
    }

    internal static BitmapSource Guide(int size, bool wood, CancellationToken token)
    {
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < size; x++)
            {
                var index = (y * size + x) * 4;
                var surface = IsSurface(new((x + .5) / size, (y + .5) / size), wood);
                var shade = (byte)(((x / 8 + y / 8) & 1) * 10);
                pixels[index] = !surface ? (byte)205 : (byte)((wood ? 88 : 168) + shade);
                pixels[index + 1] = !surface ? (byte)20 : (byte)((wood ? 135 : 160) + shade);
                pixels[index + 2] = !surface ? (byte)245 : (byte)((wood ? 181 : 157) + shade);
                pixels[index + 3] = 255;
            }
        }
        var bitmap = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr32, null, pixels, size * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static bool Contains(IReadOnlyList<Point> polygon, Point point)
    {
        var positive = false;
        var negative = false;
        for (var index = 0; index < polygon.Count; index++)
        {
            var origin = polygon[index];
            var side = Vector.CrossProduct(polygon[(index + 1) % polygon.Count] - origin, point - origin);
            positive |= side > 1e-10;
            negative |= side < -1e-10;
            if (positive && negative) return false;
        }
        return true;
    }
}
