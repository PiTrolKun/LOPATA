using AIHub.Services.ImageLayers;
using Rect = System.Windows.Rect;

namespace AIHub.Services.ProfessionalImages;

internal enum ProfessionalImageWarpMode { Inflate, Deflate, Attract, Twirl, Shift, SideShift, TwirlReverse, Smooth, Restore }

internal static partial class ProfessionalImageTransform
{
    internal static bool MovesWithPointer(ProfessionalImageWarpMode mode) =>
        mode is ProfessionalImageWarpMode.Shift or ProfessionalImageWarpMode.SideShift;

    internal static ProfessionalImageRegion Bounds(ProfessionalImageRegion size, double angle) =>
        Bounds(new Rect(size.X, size.Y, size.Width, size.Height), angle);

    private static ProfessionalImageRegion Bounds(Rect size, double angle)
    {
        var radians = angle * Math.PI / 180;
        var cosine = Math.Abs(Math.Cos(radians));
        var sine = Math.Abs(Math.Sin(radians));
        var halfWidth = (size.Width * cosine + size.Height * sine) / 2;
        var halfHeight = (size.Width * sine + size.Height * cosine) / 2;
        var x = size.X + size.Width / 2d;
        var y = size.Y + size.Height / 2d;
        var left = (int)Math.Floor(x - halfWidth + 1e-8);
        var top = (int)Math.Floor(y - halfHeight + 1e-8);
        var right = (int)Math.Ceiling(x + halfWidth - 1e-8);
        var bottom = (int)Math.Ceiling(y + halfHeight - 1e-8);
        return new(left, top, right - left, bottom - top);
    }

    internal static ProfessionalImageLayerPixels Transform(ProfessionalImageLayerPixels source, ProfessionalImageRegion target,
        double angle, int width, int height)
        => Transform(source, new Rect(target.X, target.Y, target.Width, target.Height), angle, width, height);

    private static ProfessionalImageLayerPixels Transform(ProfessionalImageLayerPixels source, Rect target,
        double angle, int width, int height)
    {
        var (raster, replace, bounds) = Rasterize(source.Raster, source.Replace, target, angle, width, height);
        return source with { Raster = raster, Replace = replace, Position = bounds, Content = bounds };
    }

    internal static ProfessionalImageLayerPixels[] TransformLayers(IReadOnlyList<ProfessionalImageLayerPixels> layers,
        ProfessionalImageRegion initial, ProfessionalImageRegion target, double angle, int width, int height)
    {
        if (angle == 0 && initial.Width == target.Width && initial.Height == target.Height &&
            layers.All(layer => layer.Position.Translate(target.X - initial.X, target.Y - initial.Y).Fits(width, height)))
            return layers.Select(layer => ProfessionalImageLayerMovement.Translate(layer, target.X - initial.X, target.Y - initial.Y)).ToArray();
        var scaleX = target.Width / (double)initial.Width;
        var scaleY = target.Height / (double)initial.Height;
        var radians = angle * Math.PI / 180;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        return layers.Select(layer =>
        {
            var bounds = layer.Position;
            var scaledWidth = bounds.Width * scaleX;
            var scaledHeight = bounds.Height * scaleY;
            var dx = (bounds.X - initial.X + bounds.Width / 2d) * scaleX - target.Width / 2d;
            var dy = (bounds.Y - initial.Y + bounds.Height / 2d) * scaleY - target.Height / 2d;
            var centerX = target.X + target.Width / 2d + cosine * dx - sine * dy;
            var centerY = target.Y + target.Height / 2d + sine * dx + cosine * dy;
            return Transform(layer, new Rect(centerX - scaledWidth / 2d, centerY - scaledHeight / 2d, scaledWidth, scaledHeight),
                angle, width, height);
        }).ToArray();
    }

    internal static (LayerSource Raster, LayerMask? Replace, ProfessionalImageRegion Bounds) Rasterize(
        LayerSource raster, LayerMask? sourceMask, ProfessionalImageRegion target, double angle, int width, int height) =>
        Rasterize(raster, sourceMask, new Rect(target.X, target.Y, target.Width, target.Height), angle, width, height);

    private static (LayerSource Raster, LayerMask? Replace, ProfessionalImageRegion Bounds) Rasterize(
        LayerSource raster, LayerMask? sourceMask, Rect target, double angle, int width, int height)
    {
        var bounds = Bounds(target, angle).Intersect(new(0, 0, width, height))
            ?? throw new InvalidOperationException("ProfessionalImage.TransformOutside");
        if (angle == 0 && target.X == bounds.X && target.Y == bounds.Y && target.Width == bounds.Width && target.Height == bounds.Height &&
            target.Width == raster.Width && target.Height == raster.Height)
            return (raster, sourceMask, bounds);
        var pixels = new byte[checked(bounds.Width * bounds.Height * 4)];
        var radians = angle * Math.PI / 180;
        var cosine = Math.Cos(radians);
        var sine = Math.Sin(radians);
        var centerX = target.X + target.Width / 2d;
        var centerY = target.Y + target.Height / 2d;
        var replace = sourceMask is null ? null : new System.Collections.BitArray(bounds.Width * bounds.Height);
        for (var y = 0; y < bounds.Height; y++)
            for (var x = 0; x < bounds.Width; x++)
            {
                var dx = x + bounds.X + .5 - centerX;
                var dy = y + bounds.Y + .5 - centerY;
                var u = ((cosine * dx + sine * dy) / target.Width + .5) * raster.Width - .5;
                var v = ((cosine * dy - sine * dx) / target.Height + .5) * raster.Height - .5;
                var index = y * bounds.Width + x;
                if (u < -.5 || v < -.5 || u >= raster.Width - .5 || v >= raster.Height - .5) continue;
                if (replace is not null)
                    replace[index] = CopyMasked(raster.Pixels, sourceMask!, raster.Width, u, v, pixels.AsSpan(index * 4, 4));
                else Sample(raster.Pixels, raster.Width, raster.Height, u, v, pixels.AsSpan(index * 4, 4));
            }
        var mask = replace is null ? null : LayerMask.Build(replace.Length, bits => bits.Or(replace));
        return (new(raster.Name, [], bounds.Width, bounds.Height, pixels), mask, bounds);
    }

    internal static ProfessionalImageLayerPixels PadForWarp(ProfessionalImageLayerPixels layer, int width, int height)
    {
        var canvas = new ProfessionalImageRegion(0, 0, width, height);
        if (layer.Position == canvas) return layer with { Content = canvas };
        var raster = layer.Raster;
        var pixels = new byte[checked(width * height * 4)];
        for (var row = 0; row < raster.Height; row++)
            raster.Pixels.AsSpan(row * raster.Width * 4, raster.Width * 4)
                .CopyTo(pixels.AsSpan(((row + layer.Position.Y) * width + layer.Position.X) * 4));
        var replace = layer.Replace is { } mask ? LayerMask.Build(width * height, bits =>
        {
            for (var y = 0; y < raster.Height; y++)
                for (var x = 0; x < raster.Width; x++)
                    bits[(y + layer.Position.Y) * width + x + layer.Position.X] = mask[y * raster.Width + x];
        }) : null;
        return layer with { Raster = new(raster.Name, [], width, height, pixels), Replace = replace, Position = canvas, Content = canvas };
    }

    internal static ProfessionalImageLayerPixels Warp(ProfessionalImageLayerPixels layer, double cx, double cy,
        int radius, double pressure, ProfessionalImageWarpMode mode, int canvasWidth, LayerMask? selection)
    {
        var buffer = new WarpBuffer(layer);
        return buffer.Stamp(cx, cy, radius, pressure, mode, canvasWidth, selection) is null ? layer : buffer.ToLayer();
    }

    private static bool CopyMasked(byte[] pixels, LayerMask mask, int width, double x, double y, Span<byte> dest)
    {
        var index = (int)Math.Floor(y + .5) * width + (int)Math.Floor(x + .5);
        if (mask[index]) { pixels.AsSpan(index * 4, 4).CopyTo(dest); return true; }
        dest.Clear();
        return false;
    }

    private static void Sample(byte[] pixels, int width, int height, double x, double y, Span<byte> dest)
    {
        x = Math.Clamp(x, 0, width - 1);
        y = Math.Clamp(y, 0, height - 1);
        var x0 = (int)x;
        var y0 = (int)y;
        var tx = x - x0;
        var ty = y - y0;
        var tl = (y0 * width + x0) * 4;
        var tr = x0 + 1 < width ? tl + 4 : tl;
        var bl = y0 + 1 < height ? tl + width * 4 : tl;
        var br = y0 + 1 < height ? tr + width * 4 : tr;
        var a = pixels[tl + 3] * (1 - tx) * (1 - ty);
        var b = pixels[tr + 3] * tx * (1 - ty);
        var c = pixels[bl + 3] * (1 - tx) * ty;
        var d = pixels[br + 3] * tx * ty;
        var alpha = a + b + c + d;
        dest[3] = (byte)Math.Round(alpha);
        if (dest[3] == 0) { dest.Clear(); return; }
        for (var channel = 0; channel < 3; channel++)
            dest[channel] = (byte)Math.Clamp(Math.Round((pixels[tl + channel] * a + pixels[tr + channel] * b +
                pixels[bl + channel] * c + pixels[br + channel] * d) / alpha), 0, 255);
    }
}
