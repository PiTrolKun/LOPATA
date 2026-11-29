using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageTransformTests
{
    [TestMethod]
    public void RasterRotationAndNonUniformStretchUseTheSameCenter()
    {
        var colors = new byte[] { 0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255 };
        var source = new LayerSource("pixels", [], 3, 1, colors);
        var target = new ProfessionalImageRegion(1, 2, 3, 1);
        var (rotation, _, bounds) = ProfessionalImageTransform.Rasterize(source, null, target, 90, 6, 6);
        Assert.AreEqual(new ProfessionalImageRegion(2, 1, 1, 3), bounds);
        CollectionAssert.AreEqual(colors, rotation.Pixels);

        var mask = LayerMask.Build(3, bits => { bits[0] = true; bits[2] = true; });
        var (stretch, stretchedMask, stretchedBounds) = ProfessionalImageTransform.Rasterize(source, mask, new(0, 0, 6, 2), 0, 6, 6);
        Assert.AreEqual(new ProfessionalImageRegion(0, 0, 6, 2), stretchedBounds);
        Assert.IsNotNull(stretchedMask);
        Assert.AreEqual(8, stretchedMask.Count);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255 }, stretch.Pixels[..4]);
        CollectionAssert.AreEqual(new byte[4], stretch.Pixels[8..12]);
        CollectionAssert.AreEqual(new byte[] { 255, 0, 0, 255 }, stretch.Pixels[20..24]);
    }

    [TestMethod]
    public void GroupRotationRepositionsEveryLayerAroundTheSharedCenter()
    {
        var first = Solid("left", new(9, 13, 2, 2));
        var second = Solid("right", new(17, 13, 2, 2));
        var initial = new ProfessionalImageRegion(9, 13, 10, 2);
        var rotated = ProfessionalImageTransform.TransformLayers([first, second], initial, initial, 90, 32, 32);
        CollectionAssert.AreEqual(new[] { new ProfessionalImageRegion(13, 9, 2, 2), new(13, 17, 2, 2) },
            rotated.Select(layer => layer.Position).ToArray());
        CollectionAssert.AreEqual(first.Raster.Pixels, rotated[0].Raster.Pixels);
        CollectionAssert.AreEqual(second.Raster.Pixels, rotated[1].Raster.Pixels);

        static ProfessionalImageLayerPixels Solid(string id, ProfessionalImageRegion area)
        {
            var pixels = Enumerable.Repeat((byte)255, 16).ToArray();
            return new(new(id, id), new(id, [], 2, 2, pixels), null, area, area);
        }
    }

    [TestMethod]
    public void WarpPreviewUpdatesOnlyTheBrushRegionAndMatchesFullComposition()
    {
        const int width = 112, height = 80;
        var canvas = new ProfessionalImageRegion(0, 0, width, height);
        var foundation = Solid("base", canvas, 18, 255);
        var edited = Solid("edited", canvas, 0, 255);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                edited.Raster.Pixels[(y * width + x) * 4] = (byte)(x * 2);
        edited = edited with { Replace = LayerMask.Area(width, height, new System.Drawing.Rectangle(12, 10, 88, 60)) };
        var front = Solid("front", new(40, 26, 28, 18), 220, 125);
        var version = new ProfessionalImageVersion("test", null, "test", DateTimeOffset.Now, new("asset", width, height));
        var movement = new ProfessionalImageLayerMovement(version, [front, edited, foundation]);
        var buffer = new ProfessionalImageTransform.WarpBuffer(edited);
        var preview = Read(ProfessionalImageStore.PreviewLayerMove(movement, edited, canvas));
        foreach (var (x, y) in new[] { (48, 34), (53, 38), (99, 70) })
        {
            var dirty = buffer.Stamp(x, y, 12, .65, ProfessionalImageWarpMode.Deflate, width, null);
            if (dirty is null) continue;
            Assert.IsTrue(dirty.Width <= 25 && dirty.Height <= 25);
            var part = ProfessionalImageWarpPreview.RenderRegion(movement, buffer, dirty);
            for (var row = 0; row < dirty.Height; row++)
                part.AsSpan(row * dirty.Width * 4, dirty.Width * 4)
                    .CopyTo(preview.AsSpan(((dirty.Y + row) * width + dirty.X) * 4));
            var below = buffer.HasFeatheredEdge ? ProfessionalImageWarpPreview.RenderBelow(movement, buffer) : null;
            CollectionAssert.AreEqual(Read(ProfessionalImageStore.PreviewLayerMove(movement, buffer.ToLayer(below), canvas)), preview);
        }
        Assert.IsTrue(buffer.HasChanges);
        Assert.IsTrue(buffer.HasFeatheredEdge);

        byte[] Read(System.Windows.Media.Imaging.BitmapSource bitmap)
        {
            var bytes = new byte[width * height * 4];
            bitmap.CopyPixels(bytes, width * 4, 0);
            return bytes;
        }

        static ProfessionalImageLayerPixels Solid(string id, ProfessionalImageRegion area, byte color, byte alpha)
        {
            var pixels = new byte[area.Width * area.Height * 4];
            for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = color; pixels[i + 3] = alpha; }
            return new(new(id, id, null, area.X, area.Y), new(id, [], area.Width, area.Height, pixels), null, area, area);
        }
    }

    [TestMethod]
    public void BrushModesMovePixelsInDifferentDirectionsAndRespectTheMask()
    {
        const int side = 20;
        var raster = new LayerSource("gradient", [], side, side, new byte[side * side * 4]);
        for (var y = 0; y < side; y++)
            for (var x = 0; x < side; x++)
            {
                var index = (y * side + x) * 4;
                raster.Pixels[index] = (byte)(y * 12);
                raster.Pixels[index + 1] = (byte)(x * 12);
                raster.Pixels[index + 3] = 255;
            }
        var bounds = new ProfessionalImageRegion(0, 0, side, side);
        var layer = new ProfessionalImageLayerPixels(new("leaf", "leaf", null, 0, 0), raster, null, bounds, bounds);
        var allowed = LayerMask.Build(side * side, bits =>
        {
            bits.SetAll(true);
            bits[10 * side + 7] = false;
        });
        var inflate = Stamp(ProfessionalImageWarpMode.Inflate);
        var deflate = Stamp(ProfessionalImageWarpMode.Deflate);
        var attract = Stamp(ProfessionalImageWarpMode.Attract);
        var twirl = Stamp(ProfessionalImageWarpMode.Twirl);
        var reverse = Stamp(ProfessionalImageWarpMode.TwirlReverse);
        Assert.IsTrue(inflate.PixelAt(7, 9)[1] > layer.PixelAt(7, 9)[1]);
        Assert.IsTrue(deflate.PixelAt(7, 9)[1] < layer.PixelAt(7, 9)[1]);
        Assert.IsTrue(attract.PixelAt(7, 9)[1] < deflate.PixelAt(7, 9)[1]);
        Assert.IsTrue(twirl.PixelAt(7, 9)[0] > layer.PixelAt(7, 9)[0]);
        Assert.IsTrue(reverse.PixelAt(7, 9)[0] < layer.PixelAt(7, 9)[0]);
        foreach (var edited in new[] { inflate, deflate, attract, twirl, reverse })
        {
            Assert.IsTrue(edited.PixelAt(0, 0).SequenceEqual(layer.PixelAt(0, 0)));
            Assert.IsTrue(edited.PixelAt(7, 10).SequenceEqual(layer.PixelAt(7, 10)));
        }

        var shift = new ProfessionalImageTransform.WarpBuffer(layer);
        Assert.IsNull(shift.Drag(7.5, 10.5, 7.5, 10.5, 6, 1, ProfessionalImageWarpMode.Shift, side, allowed));
        Assert.IsNotNull(shift.Drag(7.5, 10.5, 12.5, 10.5, 6, 1, ProfessionalImageWarpMode.Shift, side, allowed));
        Assert.IsTrue(shift.Layer.PixelAt(10, 10)[1] < layer.PixelAt(10, 10)[1]);
        Assert.IsTrue(shift.Layer.PixelAt(7, 10).SequenceEqual(layer.PixelAt(7, 10)));
        Assert.IsTrue(shift.Layer.PixelAt(0, 0).SequenceEqual(layer.PixelAt(0, 0)));

        var sideways = new ProfessionalImageTransform.WarpBuffer(layer);
        Assert.IsNotNull(sideways.Drag(7.5, 10.5, 12.5, 10.5, 6, 1, ProfessionalImageWarpMode.SideShift, side, allowed));
        Assert.IsTrue(sideways.Layer.PixelAt(10, 10)[0] > layer.PixelAt(10, 10)[0]);

        var restore = new ProfessionalImageTransform.WarpBuffer(shift.ToLayer(), layer);
        Assert.IsNotNull(restore.Stamp(10.5, 10.5, 6, 1, ProfessionalImageWarpMode.Restore, side, allowed));
        Assert.IsTrue(restore.Layer.PixelAt(10, 10).SequenceEqual(layer.PixelAt(10, 10)));
        Assert.IsTrue(restore.Layer.PixelAt(12, 10)[1] > shift.Layer.PixelAt(12, 10)[1]);

        ProfessionalImageLayerPixels Stamp(ProfessionalImageWarpMode mode) =>
            ProfessionalImageTransform.Warp(layer, 10.5, 10.5, 8, .65, mode, side, allowed);
    }

    [TestMethod]
    public void SmoothingSoftensColorWithoutChangingOpacity()
    {
        byte[] pixels =
        [
             80, 0, 0, 120,  80, 0, 0, 120,  80, 0, 0, 120,
             80, 0, 0, 120, 140, 0, 0, 120,  80, 0, 0, 120,
             80, 0, 0, 120,  80, 0, 0, 120,  80, 0, 0, 120
        ];
        var bounds = new ProfessionalImageRegion(0, 0, 3, 3);
        var layer = new ProfessionalImageLayerPixels(new("leaf", "leaf", null, 0, 0),
            new("noise", [], 3, 3, pixels), null, bounds, bounds);
        var smoothed = ProfessionalImageTransform.Warp(layer, 1.5, 1.5, 3, 1, ProfessionalImageWarpMode.Smooth, 3, null);

        Assert.IsTrue(smoothed.PixelAt(1, 1)[0] is > 80 and < 140);
        Assert.AreEqual(120, (int)smoothed.PixelAt(1, 1)[3]);
    }
}
