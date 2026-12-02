using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSideRepairTests
{
    [STATestMethod]
    public void FirstRepairWritesTheReferenceAndMaskIntoANewWorkspace()
    {
        var frame = BitmapSource.Create(6, 2, 96, 96, PixelFormats.Bgra32, null, new int[12], 6 * 4);
        var input = ThrowingGameSideRepair.Prepare(frame, Scene(), ThrowingGameSideRepairLayer.Background, default);
        var workspace = Path.Combine(Path.GetTempPath(), "lopata-side-repair-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.IsFalse(Directory.Exists(workspace));
            var (referenceHash, maskHash) = ThrowingGameSideRepairWork.WriteInputFiles(workspace, input.Reference, input.Mask, default);
            var imageBytes = File.ReadAllBytes(Path.Combine(workspace, "reference.png"));
            var savedMask = File.ReadAllBytes(Path.Combine(workspace, "holes.mask"));
            using var imageStream = new MemoryStream(imageBytes);
            var image = BitmapDecoder.Create(imageStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Assert.AreEqual((6, 2), (image.PixelWidth, image.PixelHeight));
            CollectionAssert.AreEqual(input.Mask, savedMask);
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(imageBytes)), referenceHash);
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(savedMask)), maskHash);
        }
        finally
        {
            if (Directory.Exists(workspace)) Directory.Delete(workspace, recursive: true);
        }
    }

    [TestMethod]
    public void TheMiddleAndBackOnlySelectCoveredPixels()
    {
        var assembly = Scene();

        CollectionAssert.AreEqual(new byte[] { 0, 0, 1, 1, 0, 0, 0, 0, 0, 1, 0, 0 },
            ThrowingGameSideRepair.HoleCells(assembly, ThrowingGameSideRepairLayer.Middle));
        CollectionAssert.AreEqual(new byte[] { 0, 1, 1, 1, 1, 0, 1, 0, 1, 1, 0, 1 },
            ThrowingGameSideRepair.HoleCells(assembly, ThrowingGameSideRepairLayer.Background));
    }

    [STATestMethod]
    public void EvenAFullFrameModelEditCannotPaintOutsideTheChosenMask()
    {
        const int painted = unchecked((int)0xff785634);
        var full = BitmapSource.Create(6, 2, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat(painted, 12).ToArray(), 6 * 4);
        var scene = Scene();
        var input = ThrowingGameSideRepair.Prepare(full, scene, ThrowingGameSideRepairLayer.Middle, default);
        var output = ThrowingGameSideRepair.Extract(full, input.Mask, 6, 2, default);
        Assert.IsNotNull(output);
        var pixels = new int[12];
        output.CopyPixels(pixels, 6 * 4, 0);
        CollectionAssert.AreEqual(input.Mask.Select(value => value != 0 ? painted : 0).ToArray(), pixels);
        Assert.IsNull(ThrowingGameSideRepair.Extract(input.Reference, input.Mask, 6, 2, default));
        CollectionAssert.AreEqual(new byte[] { 0, 2, 1, 1, 2, 3, 1, 0, 2, 1, 3, 2 }, scene.Owners);
    }

    [STATestMethod]
    public void CompositorRechecksEachLayerMaskAndPreservesOriginalPixels()
    {
        const int original = unchecked((int)0xff785634);
        const int painted = unchecked((int)0xff315070);
        var source = Frame(original);
        var scene = Scene();
        var path = Path.GetTempFileName();
        try
        {
            using (var stream = File.Create(path))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(Frame(painted)));
                encoder.Save(stream);
            }
            var materials = ThrowingGameSideSceneViewport.BuildMaterials(source, scene with { Repairs = new(path, path) }, default);
            byte[][] masks = [new byte[12], ThrowingGameSideRepair.HoleCells(scene, ThrowingGameSideRepairLayer.Middle),
                ThrowingGameSideRepair.HoleCells(scene, ThrowingGameSideRepairLayer.Background)];
            for (var layer = 0; layer < materials.Length; layer++)
            {
                var material = (DiffuseMaterial)materials[layer].Original!;
                var bitmap = (BitmapSource)((ImageBrush)material.Brush).ImageSource;
                var pixels = new int[12];
                bitmap.CopyPixels(pixels, 6 * 4, 0);
                var expected = scene.Owners.Select((owner, index) => owner == layer + 1 ? original : masks[layer][index] == 1 ? painted : 0);
                CollectionAssert.AreEqual(expected.ToArray(), pixels);
            }
        }
        finally { File.Delete(path); }

        static BitmapSource Frame(int color) => BitmapSource.Create(6, 2, 96, 96, PixelFormats.Bgra32, null,
            Enumerable.Repeat(color, 12).ToArray(), 6 * 4);
    }

    private static ThrowingGameSideSceneAssembly Scene()
    {
        byte[] owners = [0, 2, 1, 1, 2, 3, 1, 0, 2, 1, 3, 2];
        var middle = owners.Select(owner => (byte)(owner == 2 ? 1 : 0)).ToArray();
        middle[9] = 1;
        var data = new ThrowingGameSideCollisionData(6, 2, new byte[12], middle, new byte[12], new(.3, .4));
        return new(data, owners, new byte[12], 0, new byte[12], null, .3, .4, false);
    }
}
