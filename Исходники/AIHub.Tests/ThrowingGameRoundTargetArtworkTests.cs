using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameRoundTargetArtworkTests
{
    [STATestMethod]
    public void ArtworkFillsOrStretchesTheRoundFaceAndCanPan()
    {
        const int sourceWidth = 160;
        const int sourceHeight = 80;
        var pixels = new byte[sourceWidth * sourceHeight * 4];
        for (var y = 0; y < sourceHeight; y++)
        for (var x = 0; x < sourceWidth; x++)
        {
            var index = (y * sourceWidth + x) * 4;
            pixels[index] = y > sourceHeight / 2 ? (byte)210 : (byte)0;
            pixels[index + 1] = x >= sourceWidth / 3 && x <= sourceWidth * 2 / 3 ? (byte)210 : (byte)0;
            pixels[index + 2] = x < sourceWidth / 3 ? (byte)210 : (byte)0;
            pixels[index + 3] = 255;
        }
        var artwork = BitmapSource.Create(sourceWidth, sourceHeight, 96, 96, PixelFormats.Bgra32, null, pixels, sourceWidth * 4);

        var covered = Render();
        var stretched = Render(stretch: true);
        var panned = Render(offsetX: 1);
        // The same point on the disc samples the green center in cover mode and the red left band when stretched or panned right.
        var centerBand = Pixel(covered, 59, 59);
        Assert.IsTrue(centerBand.G > 180 && centerBand.R < 15 && centerBand.B < 15, "Cover should sample the green center band.");
        AssertLeftBand(stretched, "Stretch should sample the red left band.");
        AssertLeftBand(panned, "Panning right should bring the red left band into view.");
        Assert.AreEqual(0, Pixel(covered, 20, 20).A);

        BitmapSource Render(bool stretch = false, double offsetX = 0)
        {
            const int size = 200;
            var target = ThrowingGameRoundTargetModel.Create(new(), new(0, 0, 1), 1, .25, artwork, stretch, offsetX: offsetX);
            var view = new Viewport3D { Camera = new OrthographicCamera(new(0, 0, 5), new(0, 0, -1), new(0, 1, 0), 2.2) };
            var lit = new Model3DGroup { Children = { new AmbientLight(Colors.White), target } };
            view.Children.Add(new ModelVisual3D { Content = lit });
            view.Measure(new Size(size, size));
            view.Arrange(new Rect(0, 0, size, size));
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            return bitmap;
        }

        static void AssertLeftBand(BitmapSource bitmap, string message)
        {
            var sample = Pixel(bitmap, 59, 59);
            Assert.IsTrue(sample.R > 180 && sample.G < 15 && sample.B < 15, message);
        }

        static Color Pixel(BitmapSource bitmap, int x, int y)
        {
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
        }
    }
}
