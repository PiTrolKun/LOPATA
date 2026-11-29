using AIHub.Controls.ProfessionalImages;
using AIHub.Services.ProfessionalImages;
using SkiaSharp;
using System.Windows.Media.Imaging;
using static AIHub.Services.ProfessionalImages.ProfessionalImageStrokeShape;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageCanvasToolTests
{
    [TestMethod]
    public void PackedShapesAndPencilVariantsUseTheDisplayedGeometry()
    {
        const int side = 32;
        var square = ProfessionalImageStroke.Mask(side, side, [new(2, 2), new(22, 12)], Square, 2);
        Assert.AreEqual(10, square.Bounds(side).Width);
        Assert.AreEqual(10, square.Bounds(side).Height);
        var triangle = ProfessionalImageStroke.Mask(side, side, [new(2, 2), new(22, 22)], Triangle, 2);
        Assert.IsTrue(triangle[15 * side + 11]);
        Assert.IsFalse(triangle[4 * side + 4]);

        var horizontal = ProfessionalImageStroke.Mask(side, side, [new(2, 5), new(24, 22)], HorizontalLine, 2);
        var vertical = ProfessionalImageStroke.Mask(side, side, [new(6, 2), new(24, 24)], VerticalLine, 2);
        var dashed = ProfessionalImageStroke.Mask(side, side, [new(2, 8), new(29, 8)], DashedLine, 1);
        var outline = ProfessionalImageStroke.Mask(side, side, [new(4, 4), new(25, 24)], RectangleOutline, 2);
        Assert.IsTrue(horizontal[5 * side + 16]);
        Assert.IsFalse(horizontal[12 * side + 16]);
        Assert.IsTrue(vertical[16 * side + 6]);
        Assert.IsFalse(vertical[16 * side + 12]);
        Assert.IsTrue(dashed[8 * side + 3]);
        Assert.IsFalse(dashed[8 * side + 6]);
        Assert.IsTrue(outline[4 * side + 9]);
        Assert.IsFalse(outline[12 * side + 12]);

        foreach (var shape in new[] { Ellipse, Circle, ProfessionalImageStrokeShape.Rectangle, Square,
            RoundedRectangle, Triangle, Diamond, Hexagon, Line, RectangleOutline, EllipseOutline })
        {
            using var path = ProfessionalImageStroke.DragPath(shape, new(2, 3), new(20, 14));
            var guide = ProfessionalImageView.PathPreview(path, 2, 3, 10, 20);
            Assert.IsNotNull(guide);
            Assert.IsTrue(guide.Bounds.Width > 0);
            Assert.AreEqual(10 + 2 * path.Bounds.Right, guide.Bounds.Right, .2, shape.ToString());
        }
        var blockBrush = ProfessionalImageStroke.Mask(side, side, [new(4, 4), new(12, 12)], SquareBrush, 4);
        Assert.IsTrue(blockBrush[2 * side + 2]);
        Assert.IsTrue(blockBrush[7 * side + 7]);
        Assert.IsFalse(blockBrush[4 * side + 11]);
        var polygon = ProfessionalImageStroke.Mask(side, side, [new(3, 3), new(12, 3), new(7, 12)], PolygonLasso, 1);
        Assert.IsTrue(polygon[6 * side + 7]);
        Assert.IsFalse(polygon[11 * side + 11]);
    }

    [TestMethod]
    public void PipetteAveragesVisiblePixelsAndClipsItsSampleAtTheEdge()
    {
        var bitmap = BitmapSource.Create(3, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null,
            new byte[] { 0, 0, 255, 255, 255, 0, 0, 255, 0, 255, 0, 0 }, 12);
        Assert.AreEqual(System.Windows.Media.Colors.Red, ProfessionalImageView.SampleInk(bitmap, 0, 0, 1));
        Assert.AreEqual(System.Windows.Media.Color.FromRgb(128, 0, 128), ProfessionalImageView.SampleInk(bitmap, 0, 0, 3));
        Assert.AreEqual(System.Windows.Media.Color.FromRgb(128, 0, 128), ProfessionalImageView.SampleInk(bitmap, 1, 0, 5));
        Assert.IsNull(ProfessionalImageView.SampleInk(bitmap, 2, 0, 1));
    }

    [TestMethod]
    public void LassoEllipseAndBrushUseImagePixelsAndSupportSelectionModes()
    {
        const int side = 18;
        var lasso = ProfessionalImageStroke.Mask(side, side, [new(2, 2), new(12, 2), new(2, 12)],
            ProfessionalImageStrokeShape.Lasso, 1);
        var ellipse = ProfessionalImageStroke.Mask(side, side, [new(3, 3), new(11, 11)],
            ProfessionalImageStrokeShape.Ellipse, 1);
        var brush = ProfessionalImageStroke.Mask(side, side, [new(3.5f, 3.5f), new(14.5f, 3.5f)],
            ProfessionalImageStrokeShape.Brush, 3);
        Assert.IsTrue(lasso[4 * side + 4]);
        Assert.IsFalse(lasso[11 * side + 11]);
        Assert.IsTrue(ellipse[7 * side + 7]);
        Assert.IsFalse(ellipse[3 * side + 3]);
        Assert.IsTrue(brush[3 * side + 14]);
        Assert.IsFalse(brush[8 * side + 9]);

        var expanded = ProfessionalImageStroke.Combine(brush, lasso, ProfessionalImageSelectionMode.Add);
        Assert.IsTrue(expanded[3 * side + 14]);
        Assert.IsTrue(expanded[6 * side + 3]);
        var reduced = ProfessionalImageStroke.Combine(brush, lasso, ProfessionalImageSelectionMode.Subtract);
        Assert.IsFalse(reduced[3 * side + 4]);
        Assert.IsTrue(reduced[6 * side + 3]);
        var overlap = ProfessionalImageStroke.Combine(brush, lasso, ProfessionalImageSelectionMode.Intersect);
        Assert.IsTrue(overlap[3 * side + 4]);
        Assert.IsFalse(overlap[3 * side + 14]);
    }
}
