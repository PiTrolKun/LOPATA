using System.IO;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageMaskTests
{
    private const int Side = 4;

    [STATestMethod]
    public void NonRectangularProtectionAndOverlapSurviveReopen()
    {
        var folder = Directory.CreateTempSubdirectory("lopata-exact-mask-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(folder.FullName, "projects"));
            var project = store.Create("Объекты", "main");
            var original = store.Import(project, Raster(folder, "original.png", 15));
            var firstShape = store.SaveMask(project, Side, Side, Mask((0, 0), (1, 0), (2, 0), (0, 1), (0, 2)));
            var pinShape = store.SaveMask(project, Side, Side, Mask((0, 0), (2, 2)));
            var pin = store.AddPin(project, pinShape);
            var first = store.AddCandidate(project, original, Raster(folder, "first.png", 40),
                new("edit", "first", "local", "Плащ"), firstShape);
            var secondShape = store.SaveMask(project, Side, Side, Mask((0, 0), (1, 0), (1, 1), (1, 2), (2, 2)));
            var second = store.AddCandidate(project, original, Raster(folder, "second.png", 99),
                new("edit", "second", "local", "Воротник"), secondShape);

            var accepted = store.Accept(project, first, new(0, 0, 2, 3));
            Assert.AreEqual(3, accepted.ChangedPixels);
            Assert.AreEqual(1, accepted.ProtectedPixels);
            Assert.IsNotNull(accepted.AppliedRegion);
            Assert.IsNotNull(accepted.AppliedRegion.MaskSha256);
            Assert.AreNotEqual(firstShape.MaskSha256, accepted.AppliedRegion.MaskSha256);
            Assert.AreEqual(4, store.ReadMask(project, accepted.AppliedRegion, Side, Side).Count);
            Assert.AreEqual(1, store.ReadMask(project, accepted.ProtectedRegions.Single(), Side, Side).Count);
            Assert.IsTrue(store.RemovePin(project, pin.Id));

            project = store.Open(project.RootFolder);
            Assert.AreEqual(accepted.Id, project.CurrentVersionId);
            var keepEarlier = store.PreviewAcceptance(project, second, preferCandidate: false);
            Assert.AreEqual(1, keepEarlier.OverlapPixels);
            Assert.AreEqual(4, keepEarlier.ChangedPixels);
            Assert.AreEqual(0, keepEarlier.ProtectedPixels);
            var takeNewer = store.PreviewAcceptance(project, second);
            Assert.AreEqual(5, takeNewer.ChangedPixels);
            for (var y = 0; y < Side; y++)
            for (var x = 0; x < Side; x++)
            {
                var keep = (x, y) switch
                {
                    (0, 1) or (0, 2) or (1, 0) => 40,
                    (0, 0) or (1, 1) or (1, 2) or (2, 2) => 99,
                    _ => 15
                };
                Assert.AreEqual((byte)keep, ReadBlue(keepEarlier.Bitmap, x, y));
                Assert.AreEqual((byte)((x, y) == (1, 0) ? 99 : keep), ReadBlue(takeNewer.Bitmap, x, y));
            }
            var committed = store.Accept(project, second, preferCandidate: false);
            Assert.AreEqual(committed.Id, store.Open(project.RootFolder).CurrentVersionId);
        }
        finally { folder.Delete(recursive: true); }
    }

    [STATestMethod]
    public void ChangedOrMissingSidecarCannotBecomeAnUnrestrictedRegion()
    {
        var folder = Directory.CreateTempSubdirectory("lopata-mask-integrity-");
        try
        {
            var store = new ProfessionalImageStore(folder.FullName);
            var project = store.Create("Целостность", "main");
            var original = store.Import(project, Raster(folder, "original.png", 15));
            var shape = store.SaveMask(project, Side, Side, Mask((0, 0), (2, 0)));
            Assert.IsNotNull(shape.MaskSha256);
            Assert.ThrowsExactly<InvalidDataException>(() => store.ReadMask(project, shape, 8, 2));
            var edited = store.AddCandidate(project, original, Raster(folder, "changed.png", 40),
                new("edit", "demo", "local", ""), shape);
            var maskFile = Path.Combine(project.RootFolder, "masks", shape.MaskSha256 + ".bits");
            var corrupt = File.ReadAllBytes(maskFile);
            corrupt[^1] ^= 1;
            File.WriteAllBytes(maskFile, corrupt);
            Assert.ThrowsExactly<InvalidDataException>(() => store.PreviewAcceptance(project, edited));
            File.Delete(maskFile);
            Assert.ThrowsExactly<InvalidDataException>(() => store.Accept(project, edited));
            Assert.AreEqual(original.Id, store.Open(project.RootFolder).CurrentVersionId);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static LayerMask Mask(params (int X, int Y)[] points) =>
        LayerMask.Build(Side * Side, bits =>
        {
            foreach (var (x, y) in points) bits[y * Side + x] = true;
        });

    private static string Raster(DirectoryInfo folder, string name, byte blue)
    {
        var path = Path.Combine(folder.FullName, name);
        var pixels = new byte[Side * Side * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = blue;
            pixels[i + 3] = 255;
        }
        var raster = new LayerSource(name, [], Side, Side, pixels);
        File.WriteAllBytes(path, raster.Encode(raster.Frame, forModel: false));
        return path;
    }

    private static byte ReadBlue(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[0];
    }
}
