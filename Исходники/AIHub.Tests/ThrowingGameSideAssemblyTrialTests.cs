using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;
using Size = System.Windows.Size;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSideAssemblyTrialTests
{
    [TestMethod]
    public void AssembledTrialUsesFiniteGroundAndExcludesForegroundFromContact()
    {
        const int size = 12;
        var foreground = new byte[size * size];
        var middle = new byte[size * size];
        foreground[4 * size + 3] = middle[4 * size + 3] = 1;
        middle[4 * size + 8] = 1;
        var data = new ThrowingGameSideCollisionData(size, size, foreground, middle, new byte[size * size], new());
        var ground = new ThrowingGameSideGround(.1, .8, .9, .65);
        var assembly = ThrowingGameSideSceneAssembly.Build(data, null, default) with { Ground = ground };
        var surface = ThrowingGameCalibrationTrialSurface.Side(data, 12, 8, assembly: assembly);

        Assert.IsTrue(surface.HasSurface);
        Assert.IsTrue(surface.TryPick(.3, .2, out var support));
        Assert.AreEqual((.5 - ground.At(.3)) * surface.SpanV, support.Y, 1e-9);
        var contact = surface.Contact(support + new Vector3D(0, .1, 0), .25);
        Assert.IsNotNull(contact);
        Assert.IsTrue(contact.Value.Normal.X < 0 && contact.Value.Normal.Y > .99 && contact.Value.Depth > 0);

        Assert.IsTrue(surface.TryAim(3.5 / size, 4.5 / size, out var foregroundPoint));
        Assert.IsNull(surface.Contact(foregroundPoint, .15), "Foreground should occlude the shot without changing contact.");
        Assert.IsTrue(surface.TryAim(8.5 / size, 4.5 / size, out var obstaclePoint));
        Assert.IsNotNull(surface.Contact(obstaclePoint, .15));
        Assert.IsTrue(surface.TryPick(8.5 / size, .2, out var obstacleTop));
        Assert.AreEqual((.5 - 4d / size) * surface.SpanV, obstacleTop.Y, 1e-9);

        Assert.IsTrue(surface.TryPick(.01, .2, out var beyondGround));
        Assert.AreEqual(.3 * surface.SpanV, beyondGround.Y, 1e-9);
        Assert.IsNull(surface.Contact(new(beyondGround.X, (.5 - ground.At(.01)) * surface.SpanV, 0), .15));
    }

    [STATestMethod]
    public void TrialForegroundOccludesBallAtTheOriginalImageCoordinates()
    {
        const int size = 16;
        const int width = 192;
        const int height = 128;
        var photograph = new byte[] { 75, 55, 35, 255 };
        var pixels = Enumerable.Range(0, size * size).SelectMany(_ => photograph).ToArray();
        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var foreground = Enumerable.Range(0, size * size)
            .Select(index => index % size < size / 2 ? (byte)1 : (byte)0).ToArray();
        var data = new ThrowingGameSideCollisionData(size, size, foreground, new byte[size * size], new byte[size * size], new());
        var assembled = ThrowingGameSideSceneAssembly.Build(data, null, default);
        var surface = ThrowingGameCalibrationTrialSurface.Side(data, 4, 4, assembly: assembled);
        var viewport = new ThrowingGameCalibrationViewport(image, new(ThrowingGamePerspective.Side, 0));
        viewport.Measure(new Size(width, height));
        viewport.Arrange(new Rect(0, 0, width, height));
        viewport.UpdateLayout();
        var left = new Point3D(-1, .75, 0);
        var right = new Point3D(1, .75, 0);
        viewport.SetTrialPreview(true, surface, new(), [new(left, left, default, .24), new(right, right, default, .24)],
            .24, false, null);
        var render = Render();

        CollectionAssert.AreEqual(photograph, ReadPixel(64, 40));
        Assert.IsTrue(ReadPixel(128, 40)[2] > 120, "The same ball should be visible outside the foreground.");

        var outside = new Point3D(-2.2, .75, 0);
        var emptyData = data with { Foreground = new byte[size * size] };
        var emptyAssembly = ThrowingGameSideSceneAssembly.Build(emptyData, null, default);
        var emptySurface = ThrowingGameCalibrationTrialSurface.Side(emptyData, 4, 4, assembly: emptyAssembly);
        viewport.SetTrialPreview(true, emptySurface, new(), [new(outside, outside, default, .24)], .24, false, null);
        render = Render();
        Assert.IsTrue(ReadPixel(26, 40)[2] < 60, "A ball outside the game frame should be clipped even without a foreground.");

        RenderTargetBitmap Render()
        {
            viewport.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(viewport);
            return bitmap;
        }

        byte[] ReadPixel(int x, int y)
        {
            var sample = new byte[4];
            render.CopyPixels(new Int32Rect(x, y, 1, 1), sample, 4, 0);
            return sample;
        }
    }
}
