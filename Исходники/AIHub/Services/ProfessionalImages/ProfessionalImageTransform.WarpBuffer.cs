using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal static partial class ProfessionalImageTransform
{
    // A stroke owns one working raster. Reads remain stable while each stamp is computed.
    internal sealed class WarpBuffer
    {
        private byte[] _scratch = [];
        private byte[]? _scratchCoverage;
        private readonly byte[]? _coverage;
        private readonly ProfessionalImageLayerPixels? _baseline;

        internal ProfessionalImageLayerPixels Layer { get; }
        internal bool HasChanges { get; private set; }
        internal byte[]? Coverage => _coverage;
        internal bool HasFeatheredEdge => _coverage is not null && Array.Exists(_coverage, alpha => alpha is > 0 and < 255);

        internal WarpBuffer(ProfessionalImageLayerPixels layer, ProfessionalImageLayerPixels? baseline = null)
        {
            Layer = layer with { Raster = layer.Raster with { Pixels = (byte[])layer.Raster.Pixels.Clone() } };
            _baseline = baseline;
            if (layer.Replace is { } mask)
            {
                _coverage = new byte[mask.Length];
                for (var index = 0; index < _coverage.Length; index++)
                    if (mask[index]) _coverage[index] = 255;
            }
        }

        internal ProfessionalImageLayerPixels ToLayer(byte[]? below = null)
        {
            if (_coverage is null) return Layer;
            var mask = LayerMask.Build(_coverage.Length, bits =>
            {
                for (var index = 0; index < bits.Length; index++) bits[index] = _coverage[index] != 0;
            });
            if (!HasFeatheredEdge) return Layer with { Replace = mask };
            var pixels = (byte[])Layer.Raster.Pixels.Clone();
            var empty = new byte[4];
            for (var index = 0; index < _coverage.Length; index++)
            {
                var alpha = _coverage[index];
                if (alpha is 0 or 255) continue;
                var offset = index * 4;
                var pixel = pixels.AsSpan(offset, 4);
                Mix(below is null ? empty : below.AsSpan(offset, 4), pixel, alpha / 255d, pixel);
            }
            return Layer with { Replace = mask, Raster = Layer.Raster with { Pixels = pixels } };
        }

        internal ProfessionalImageRegion? Drag(double fromX, double fromY, double x, double y, int radius, double pressure,
            ProfessionalImageWarpMode mode, int canvasWidth, LayerMask? selection)
        {
            var dx = x - fromX;
            var dy = y - fromY;
            var distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < .01) return null;
            var step = Math.Max(1, radius * .3);
            var stamps = Math.Clamp((int)Math.Ceiling(distance / step), 1, 32);
            var scale = Math.Min(1d / stamps, step / distance);
            ProfessionalImageRegion? dirty = null;
            for (var i = 0; i < stamps; i++)
            {
                var t = (i + .5) / stamps;
                if (Stamp(fromX + t * dx, fromY + t * dy, radius, pressure, mode, canvasWidth, selection,
                    dx * scale, dy * scale) is not { } next) continue;
                dirty = dirty is null ? next : Union(dirty, next);
            }
            return dirty;

            static ProfessionalImageRegion Union(ProfessionalImageRegion a, ProfessionalImageRegion b)
            {
                var left = Math.Min(a.X, b.X);
                var top = Math.Min(a.Y, b.Y);
                return new(left, top, Math.Max(a.X + a.Width, b.X + b.Width) - left,
                    Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
            }
        }

        internal ProfessionalImageRegion? Stamp(double cx, double cy, int radius, double pressure, ProfessionalImageWarpMode mode,
            int canvasWidth, LayerMask? selection, double moveX = 0, double moveY = 0)
        {
            var stamp = new ProfessionalImageRegion((int)Math.Floor(cx) - radius, (int)Math.Floor(cy) - radius,
                radius * 2 + 1, radius * 2 + 1);
            if (stamp.Intersect(Layer.Position) is not { } affected || pressure == 0 ||
                MovesWithPointer(mode) && moveX == 0 && moveY == 0) return null;
            if (mode == ProfessionalImageWarpMode.SideShift) (moveX, moveY) = (moveY, -moveX);
            var raster = Layer.Raster;
            var count = affected.Width * affected.Height;
            if (_scratch.Length < count * 4) _scratch = new byte[count * 4];
            if (_coverage is not null && (_scratchCoverage is null || _scratchCoverage.Length < count))
                _scratchCoverage = new byte[count];
            var changed = false;
            var initialX = affected.X - Layer.Position.X;
            var initialY = affected.Y - Layer.Position.Y;
            var radiusSquared = (double)radius * radius;

            for (var row = 0; row < affected.Height; row++)
            {
                var y = affected.Y + row;
                var first = (initialY + row) * raster.Width + initialX;
                var scratchStart = row * affected.Width;
                raster.Pixels.AsSpan(first * 4, affected.Width * 4).CopyTo(_scratch.AsSpan(scratchStart * 4));
                if (_scratchCoverage is not null)
                    _coverage!.AsSpan(first, affected.Width).CopyTo(_scratchCoverage.AsSpan(scratchStart));
                for (var column = 0; column < affected.Width; column++)
                {
                    var x = affected.X + column;
                    var index = first + column;
                    var scratchIndex = scratchStart + column;
                    if (selection is not null && !selection[y * canvasWidth + x]) continue;
                    var dx = x + .5 - cx;
                    var dy = y + .5 - cy;
                    var distance = dx * dx + dy * dy;
                    if (distance >= radiusSquared) continue;
                    var falloff = 1 - Math.Sqrt(distance) / radius;
                    var influence = pressure * falloff * falloff * (3 - 2 * falloff);
                    var dest = _scratch.AsSpan(scratchIndex * 4, 4);
                    if (mode == ProfessionalImageWarpMode.Smooth)
                        SmoothPixel(raster, _coverage, initialX + column, initialY + row, influence, dest);
                    else if (mode == ProfessionalImageWarpMode.Restore)
                        RestorePixel(raster, index, scratchIndex, influence, dest);
                    else
                        DistortPixel(raster, dx, dy, falloff, influence, scratchIndex, dest);
                    var coverageChanged = _coverage is not null && _scratchCoverage![scratchIndex] != _coverage[index];
                    changed |= coverageChanged || (_coverage is null || _scratchCoverage![scratchIndex] != 0) &&
                        !dest.SequenceEqual(raster.Pixels.AsSpan(index * 4, 4));
                }
            }
            if (!changed) return null;

            for (var row = 0; row < affected.Height; row++)
            {
                var first = (initialY + row) * raster.Width + initialX;
                var scratchStart = row * affected.Width;
                _scratch.AsSpan(scratchStart * 4, affected.Width * 4).CopyTo(raster.Pixels.AsSpan(first * 4));
                if (_scratchCoverage is not null)
                    _scratchCoverage.AsSpan(scratchStart, affected.Width).CopyTo(_coverage!.AsSpan(first));
            }
            HasChanges = true;
            return affected;

            void DistortPixel(LayerSource source, double dx, double dy, double falloff, double influence, int scratchIndex, Span<byte> dest)
            {
                var factor = mode switch
                {
                    ProfessionalImageWarpMode.Inflate => 1 - pressure * falloff * falloff,
                    ProfessionalImageWarpMode.Deflate => 1 + pressure * falloff * falloff,
                    ProfessionalImageWarpMode.Attract => 1 + pressure * falloff,
                    _ => 1
                };
                if (mode is ProfessionalImageWarpMode.Twirl or ProfessionalImageWarpMode.TwirlReverse)
                {
                    var direction = mode == ProfessionalImageWarpMode.Twirl ? 1 : -1;
                    var (sine, cosine) = Math.SinCos(direction * pressure * falloff * falloff * 2.5);
                    (dx, dy) = (dx * cosine + dy * sine, dy * cosine - dx * sine);
                }
                var u = Math.Clamp(cx + dx * factor - influence * moveX - Layer.Position.X - .5, 0, source.Width - 1);
                var v = Math.Clamp(cy + dy * factor - influence * moveY - Layer.Position.Y - .5, 0, source.Height - 1);
                if (_scratchCoverage is not null)
                    _scratchCoverage[scratchIndex] = SampleReplacement(source, _coverage!, u, v, dest);
                else
                    Sample(source.Pixels, source.Width, source.Height, u, v, dest);
            }
        }

        private void RestorePixel(LayerSource raster, int index, int scratchIndex, double influence, Span<byte> dest)
        {
            if (_baseline is null) return;
            var original = _baseline.Raster.Pixels.AsSpan(index * 4, 4);
            var current = raster.Pixels.AsSpan(index * 4, 4);
            if (_scratchCoverage is null) { Mix(current, original, influence, dest); return; }
            var a = _coverage![index] * (1 - influence);
            var b = (_baseline.Replace is { } mask && !mask[index] ? 0 : 255) * influence;
            _scratchCoverage[scratchIndex] = (byte)Math.Round(a + b);
            if (a + b > 0) Mix(current, original, b / (a + b), dest);
            else dest.Clear();
        }
    }
}
