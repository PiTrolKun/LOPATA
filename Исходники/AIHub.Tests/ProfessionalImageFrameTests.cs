using System.Windows;
using AIHub.Controls.ProfessionalImages;
using AIHub.Services.ProfessionalImages;
using Grip = AIHub.Controls.ProfessionalImages.ProfessionalImageView.FrameGrip;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageFrameTests
{
    [TestMethod]
    public void DrawUsesSourceCoordinatesAndCanStartOutsideTheImage()
    {
        var region = ProfessionalImageView.ChangeFrame(null, Grip.New, new(-45.7, -36.1), new(62.6, 87.2), null);

        Assert.AreEqual(new ProfessionalImageRegion(-46, -37, 109, 125), region);
        Assert.IsFalse(region!.Fits(100, 100));
    }

    [TestMethod]
    public void CornerResizeKeepsTheOppositeCornerAndMayCrossTheImageEdge()
    {
        var original = new ProfessionalImageRegion(4, 6, 72, 60);
        var enlarged = ProfessionalImageView.ChangeFrame(original, Grip.Left | Grip.Top, new(4, 6), new(-24, -44), null);
        var reduced = ProfessionalImageView.ChangeFrame(enlarged, Grip.Right | Grip.Bottom, new(76, 66), new(-90, -90), null);

        Assert.AreEqual(new ProfessionalImageRegion(-24, -44, 100, 110), enlarged);
        Assert.AreEqual(new ProfessionalImageRegion(-24, -44, 1, 1), reduced);
    }

    [TestMethod]
    public void MovePreservesSizeAndCandidateSelectionClampsToImage()
    {
        var original = new ProfessionalImageRegion(22, 30, 32, 21);
        var canvas = new Size(100, 100);
        var moved = ProfessionalImageView.ChangeFrame(original, Grip.Move, new(40, 40), new(-30, 130), null);
        var boundedMove = ProfessionalImageView.ChangeFrame(original, Grip.Move, new(40, 40), new(-30, 130), canvas);
        var boundedDraw = ProfessionalImageView.ChangeFrame(null, Grip.New, new(22, 30), new(-30, 130), canvas);
        var boundedResize = ProfessionalImageView.ChangeFrame(original, Grip.Left | Grip.Bottom, new(22, 51), new(-30, 130), canvas);

        Assert.AreEqual(new ProfessionalImageRegion(-48, 120, 32, 21), moved);
        Assert.AreEqual(new ProfessionalImageRegion(0, 79, 32, 21), boundedMove);
        Assert.AreEqual(new ProfessionalImageRegion(0, 30, 22, 70), boundedDraw);
        Assert.AreEqual(new ProfessionalImageRegion(0, 30, 54, 70), boundedResize);
    }
}
