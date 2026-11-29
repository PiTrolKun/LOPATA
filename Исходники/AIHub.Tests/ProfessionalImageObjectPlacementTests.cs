using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageObjectPlacementTests
{
    [STATestMethod]
    public void MoveRespectsExactMaskAndDoesNotReencodeUnchangedPixels()
    {
        var original = Bitmap(5, 2);
        var mask = LayerMask.Build(10, bits => { bits[0] = true; bits[6] = true; });
        var protection = LayerMask.Build(10, bits => bits[3] = true);
        var placement = ProfessionalImageObjectPlacement.Prepare(original, mask, protection);

        Assert.AreEqual(new ProfessionalImageRegion(0, 0, 2, 2), placement.SourceRegion);
        CollectionAssert.AreEqual(Pixel(original, 0, 0), Pixel(placement.Cutout, 0, 0));
        CollectionAssert.AreEqual(Pixel(original, 1, 1), Pixel(placement.Cutout, 1, 1));
        CollectionAssert.AreEqual(new byte[4], Pixel(placement.Cutout, 1, 0));
        CollectionAssert.AreEqual(Pixel(original, 3, 0), Pixel(placement.ClearedBasis, 3, 0));

        var moved = placement.Compose(new(2, 0, 2, 2));
        CollectionAssert.AreEqual(new byte[4], Pixel(moved, 0, 0));
        CollectionAssert.AreEqual(new byte[4], Pixel(moved, 1, 1));
        CollectionAssert.AreEqual(Pixel(original, 0, 0), Pixel(moved, 2, 0));
        CollectionAssert.AreEqual(Pixel(original, 1, 1), Pixel(moved, 3, 1));
        foreach (var (x, y) in new[] { (1, 0), (3, 0), (4, 0), (0, 1), (2, 1), (4, 1) })
            CollectionAssert.AreEqual(Pixel(original, x, y), Pixel(moved, x, y));
        Assert.AreSame(original, placement.Compose(placement.SourceRegion));
    }

    [STATestMethod]
    public void RotationComposesWithRestoredBackgroundOnlyAtTheOriginalSelection()
    {
        const int width = 7;
        var source = Bitmap(width, 7);
        var background = Bitmap(width, 7, colorOffset: 100);
        var region = new ProfessionalImageRegion(2, 3, 3, 1);
        var selection = LayerMask.Build(width * 7, bits =>
        {
            for (var x = 2; x < 5; x++) bits[3 * width + x] = true;
        });
        var placement = ProfessionalImageObjectPlacement.Prepare(source, selection);
        var rotated = placement.Compose(region, background, 90);
        CollectionAssert.AreEqual(Pixel(background, 2, 3), Pixel(rotated, 2, 3));
        CollectionAssert.AreEqual(Pixel(source, 2, 3), Pixel(rotated, 3, 2));
        CollectionAssert.AreEqual(Pixel(source, 4, 3), Pixel(rotated, 3, 4));
        CollectionAssert.AreEqual(Pixel(source, 0, 0), Pixel(rotated, 0, 0));
    }

    [STATestMethod]
    public void ScaleIsClippedAndRestorationIsLimitedToSourceMask()
    {
        var original = Bitmap(5, 3);
        var selection = LayerMask.Build(15, bits => bits[9] = true);
        var placement = ProfessionalImageObjectPlacement.Prepare(original, selection);
        var restored = Bitmap(5, 3, colorOffset: 100);
        var moved = placement.Compose(new(-1, 0, 3, 3), restored);

        CollectionAssert.AreEqual(Pixel(restored, 4, 1), Pixel(moved, 4, 1));
        CollectionAssert.AreEqual(Pixel(original, 3, 1), Pixel(moved, 3, 1));
        for (var y = 0; y < 3; y++)
        {
            CollectionAssert.AreEqual(Pixel(original, 4, 1), Pixel(moved, 0, y));
            CollectionAssert.AreEqual(Pixel(original, 4, 1), Pixel(moved, 1, y));
            CollectionAssert.AreEqual(Pixel(original, 2, y), Pixel(moved, 2, y));
        }
    }

    [STATestMethod]
    public void ProtectedPixelsRejectMovesAndTransparentFootprintCannotLeaveTheCanvas()
    {
        var original = Bitmap(5, 2);
        var selection = LayerMask.Build(10, bits => { bits[0] = true; bits[1] = true; });
        var protection = LayerMask.Build(10, bits => bits[2] = true);
        var protectedSource = Assert.ThrowsExactly<InvalidOperationException>(
            () => ProfessionalImageObjectPlacement.Prepare(original, selection, selection));
        Assert.AreEqual("ProfessionalImage.MoveObjectProtected", protectedSource.Message);

        var placement = ProfessionalImageObjectPlacement.Prepare(original, selection, protection);
        var protectedTarget = Assert.ThrowsExactly<InvalidOperationException>(
            () => placement.Compose(new(2, 0, 2, 1)));
        Assert.AreEqual("ProfessionalImage.MoveObjectProtected", protectedTarget.Message);
        var outside = Assert.ThrowsExactly<InvalidDataException>(() => placement.Compose(new(-1, 0, 2, 1)));
        Assert.AreEqual("ProfessionalImage.MoveObjectInvalid", outside.Message);
    }

    [STATestMethod]
    public void ApplyingPlacementRechecksPinsAndReopensAsAnUndoableExactVersion()
    {
        var directory = Directory.CreateTempSubdirectory("lopata-object-placement-project-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(directory.FullName, "projects"));
            var project = store.Create("Placement", "main");
            var file = Path.Combine(directory.FullName, "base.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Bitmap(5, 2)));
            using (var stream = File.Create(file)) encoder.Save(stream);

            var basis = store.Import(project, file);
            var bitmap = store.GetBitmap(project, basis);
            var mask = LayerMask.Build(10, bits => { bits[0] = true; bits[6] = true; });
            var selection = store.SaveMask(project, basis.Width, basis.Height, mask);
            var draft = ProfessionalImageObjectPlacement.Prepare(bitmap, mask, store.ObjectPlacementProtection(project, basis));
            var target = new ProfessionalImageRegion(2, 0, 2, 2);

            var newlyProtected = store.AddPin(project, new(3, 1, 1, 1));
            var rejected = Assert.ThrowsExactly<InvalidDataException>(() => Apply());
            Assert.AreEqual("ProfessionalImage.MoveObjectProtected", rejected.Message);
            Assert.AreEqual(basis.Id, project.CurrentVersionId);
            Assert.HasCount(1, project.Versions);

            Assert.IsTrue(store.RemovePin(project, newlyProtected.Id));
            var accepted = Apply();
            var reopened = store.Open(project.RootFolder);
            Assert.AreEqual(accepted.Id, reopened.CurrentVersionId);
            var moved = reopened.CurrentVersion!;
            Assert.AreEqual(basis.Id, moved.ParentId);
            Assert.AreEqual(4, moved.ChangedPixels);
            Assert.AreEqual("move-object", moved.Provenance?.Operation);
            Assert.AreEqual(selection.MaskSha256, moved.Provenance?.Parameters["selectionSha256"]);
            var applied = store.ReadMask(reopened, moved.AppliedRegion!, moved.Width, moved.Height);
            Assert.AreEqual(4, applied.Count);
            foreach (var index in new[] { 0, 2, 6, 8 }) Assert.IsTrue(applied[index]);

            var result = store.GetBitmap(reopened, moved);
            CollectionAssert.AreEqual(new byte[4], Pixel(result, 1, 1));
            Assert.AreEqual(128, (int)Pixel(result, 3, 1)[3]);
            CollectionAssert.AreEqual(Pixel(bitmap, 1, 1), Pixel(result, 3, 1));
            Assert.AreEqual(basis.Id, store.Undo(reopened)?.Id);
            Assert.AreEqual(basis.Id, store.Open(project.RootFolder).CurrentVersionId);

            ProfessionalImageVersion Apply() =>
                store.ApplyObjectPlacement(project, basis, draft, selection, target, "Moved item", "sam2", "r1");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static BitmapSource Bitmap(int width, int height, byte colorOffset = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var index = 0; index < width * height; index++)
        {
            pixels[index * 4] = (byte)(colorOffset + 10 + index);
            pixels[index * 4 + 1] = (byte)(20 + index);
            pixels[index * 4 + 2] = (byte)(30 + index);
            pixels[index * 4 + 3] = index switch { 1 or 3 or 8 => 0, 6 => 128, _ => 255 };
        }
        return BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static byte[] Pixel(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel;
    }
}
