using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AIHub.Controls;
using AIHub.Controls.Collages;
using AIHub.Services;
using AIHub.Services.Collages;
using SkiaSharp;
using Size = System.Windows.Size;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class CollageTests
{
    [TestMethod]
    public Task CardUsesEqualCellsWithUncroppedImagesAndLeavesUnusedCellEmpty() => ScenarioNavigationTests.Sta(() =>
    {
        Assert.AreEqual((3, 1), (CollageGrid.For(3).Columns, CollageGrid.For(3).Rows));
        Assert.AreEqual((2, 2), (CollageGrid.For(4).Columns, CollageGrid.For(4).Rows));
        var grid = CollageGrid.For(5);
        Assert.AreEqual((3, 2), (grid.Columns, grid.Rows));
        Assert.AreEqual(grid.Cell(0).Size, grid.Cell(5).Size);
        var collage = new CollageDocument { CardMode = true };
        collage.CardImages.Add(new("wide.png", ColorImage(12, 4, Colors.Red)) { Caption = "Спереди" });
        collage.CardImages.Add(new("tall.png", ColorImage(4, 12, Colors.Blue)) { Caption = "Профиль" });
        for (var index = 2; index < 5; index++) collage.CardImages.Add(new("view.png", ColorImage(4, 4, Colors.Green)));
        var output = CollageDrawing.Render(collage);
        Assert.AreEqual((1920, 1080), (output.PixelWidth, output.PixelHeight));
        Assert.AreEqual(Colors.White, Pixel(output, 320, 65));
        Assert.AreEqual(Colors.Red, Pixel(output, 320, 270));
        Assert.AreEqual(Colors.Blue, Pixel(output, 960, 65));
        Assert.AreEqual(Colors.White, Pixel(output, 670, 270));
        Assert.AreEqual(Colors.Green, Pixel(output, 960, 810));
        Assert.AreEqual(Colors.White, Pixel(output, 1600, 810));
        Assert.IsTrue(ContainsInk(output, new Int32Rect(22, 477, 596, 41)), "The caption belongs below the first photo.");
        Assert.IsFalse(ContainsInk(output, new Int32Rect(1302, 477, 596, 41)), "The third photo has no caption.");
    });

    [TestMethod]
    public async Task CardExportsFullHdPngWithoutChangingRenderedPixels()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var destination = files.File("large-card.png");
        BitmapSource? rendered = null;
        await ScenarioNavigationTests.Sta(() =>
        {
            const int width = 2560, height = 1920;
            var row = new byte[width * 4];
            for (var x = 0; x < width; x++)
            {
                row[x * 4 + (x / 8 % 2 == 0 ? 2 : 0)] = 255;
                row[x * 4 + 3] = 255;
            }
            var bytes = new byte[row.Length * height];
            for (var y = 0; y < height; y++) row.CopyTo(bytes, y * row.Length);
            var pixels = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, row.Length);
            var collage = new CollageDocument { CardMode = true };
            for (var index = 0; index < 4; index++) collage.CardImages.Add(new($"{index}.png", pixels));
            rendered = CollageDrawing.Render(collage);
            for (var index = 4; index < 19; index++) collage.CardImages.Add(new($"{index}.png", pixels));
            Assert.AreEqual(new Size(1920, 1080), collage.Bounds.Size);
        });
        await CollageFiles.WriteAsync(rendered!, destination, new OutputProvenance(), new ImageUtilityProcessor(), default);
        await ScenarioNavigationTests.Sta(() =>
        {
            var saved = BitmapFrame.Create(new Uri(destination), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var pixels = new FormatConvertedBitmap(saved, PixelFormats.Bgra32, null, 0);
            Assert.AreEqual((1920, 1080), (pixels.PixelWidth, pixels.PixelHeight));
            var stride = pixels.PixelWidth * 4;
            var expected = new byte[stride * pixels.PixelHeight];
            var actual = new byte[expected.Length];
            rendered!.CopyPixels(expected, stride, 0);
            pixels.CopyPixels(actual, stride, 0);
            Assert.IsTrue(expected.AsSpan().SequenceEqual(actual), "The PNG encoding preserves the rendered pixels.");
        });
    }

    [TestMethod]
    public Task FreeCanvasAppliesEditsAndExportsItsResizedBounds() => ScenarioNavigationTests.Sta(() =>
    {
        var collage = new CollageDocument();
        collage.Resize(collage.FreeBounds, CollageEdge.Right, -1100);
        collage.Resize(collage.FreeBounds, CollageEdge.Bottom, -720);
        byte[] colors = [0, 0, 255, 255, 255, 0, 0, 255, 0, 0, 255, 255, 255, 0, 0, 255];
        var pixels = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, colors, 8);
        var image = collage.Place(new("test.png", pixels));
        image.Bounds = new Rect(20, 10, 40, 20);
        Assert.IsTrue(Pixel(CollageDrawing.Render(collage), 23, 16).R > 200);
        image.FlipHorizontal = true;
        Assert.IsTrue(Pixel(CollageDrawing.Render(collage), 23, 16).B > 200);
        image.FlipVertical = true;
        image.Angle = 90;
        Assert.IsTrue(image.Contains(new Point(40, 6)));
        Assert.IsFalse(image.Contains(new Point(21, 20)));
        var text = collage.AddText("LOPATA");
        text.Bounds = new Rect(56, 49, 39, 20);
        collage.Resize(collage.FreeBounds, CollageEdge.Left, 16);
        collage.Resize(collage.FreeBounds, CollageEdge.Top, 4);
        var output = CollageDrawing.Render(collage);
        Assert.AreEqual((84, 76), (output.PixelWidth, output.PixelHeight));
        Assert.IsTrue(Pixel(output, 24, 2).B > 200);
        Assert.IsTrue(Pixel(output, 24, 30).R > 200);
        Assert.IsTrue(ContainsInk(output, new Int32Rect(40, 45, 39, 20)), "The text is inside the new export bounds.");
        var larger = CollageDrawing.Render(collage, longEdge: 168);
        Assert.AreEqual((168, 152), (larger.PixelWidth, larger.PixelHeight));
        Assert.IsTrue(Pixel(larger, 48, 4).B > 200);
        Assert.IsTrue(Pixel(larger, 48, 60).R > 200);
        Assert.AreEqual(new Size(84, 76), collage.FreeBounds.Size);
    });

    [TestMethod]
    public Task FreeExportSizeDialogValidatesResolutionAndAllowsCanvasSize() => ScenarioNavigationTests.Sta(() =>
    {
        var locale = new LocalizationService();
        locale.Load("ru");
        var dialog = new CollageExportSizeWindow(locale.T, new Size(1200, 800), null);
        var input = Find<TextBox>(dialog, "Collage.LongEdge");
        var apply = Find<Button>(dialog, "Collage.ExportSize.Apply");
        Assert.IsTrue(apply.IsEnabled);
        Assert.IsNull(dialog.LongEdge);
        input.Text = "3840";
        Assert.AreEqual(3840, dialog.LongEdge);
        StringAssert.Contains(Find<TextBlock>(dialog, "Collage.ExportSize").Text, "3840 × 2560");
        input.Text = "8192";
        Assert.IsFalse(apply.IsEnabled);
        input.Clear();
        Assert.IsTrue(apply.IsEnabled);
        Assert.IsNull(dialog.LongEdge);
        dialog.Close();
    });

    [TestMethod]
    public async Task DecoderAcceptsTiffAndSvgAndAllExportsHaveEmbeddedProvenance()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var tiff = files.File("original.tiff");
        var svg = files.File("original.svg");
        File.WriteAllText(svg, "<svg xmlns='http://www.w3.org/2000/svg' width='24' height='16' viewBox='0 0 24 16'><rect width='24' height='16' fill='blue'/></svg>");
        var processor = new ImageUtilityProcessor();
        await ScenarioNavigationTests.Sta(() =>
        {
            var encoder = new TiffBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(ColorImage(24, 16, Colors.Red)));
            using var output = File.Create(tiff);
            encoder.Save(output);
        });
        var before = File.ReadAllBytes(tiff);
        var gate = ComponentLicenseGate.ConfirmAsync;
        ComponentLicenseGate.ConfirmAsync = (_, _) => Task.CompletedTask;
        try
        {
            var first = await CollageFiles.OpenAsync(tiff, processor, CancellationToken.None);
            var second = await CollageFiles.OpenAsync(svg, processor, CancellationToken.None);
            Assert.AreEqual((24, 16), (first.Pixels.PixelWidth, first.Pixels.PixelHeight));
            Assert.AreEqual((24, 16), (second.Pixels.PixelWidth, second.Pixels.PixelHeight));
            BitmapSource? rendered = null;
            await ScenarioNavigationTests.Sta(() =>
            {
                var collage = new CollageDocument { CardMode = true };
                collage.CardImages.AddRange([first, second]);
                rendered = CollageDrawing.Render(collage);
            });
            var facts = new OutputProvenance { Scenario = "collage/character-card", CreatedUtc = DateTimeOffset.UtcNow };
            foreach (var (extension, expected) in new[] { ("png", SKEncodedImageFormat.Png), ("jpg", SKEncodedImageFormat.Jpeg), ("webp", SKEncodedImageFormat.Webp) })
            {
                var destination = files.File("result." + extension);
                await CollageFiles.WriteAsync(rendered!, destination, facts, processor, CancellationToken.None);
                using var codec = SKCodec.Create(destination);
                Assert.AreEqual(expected, codec.EncodedFormat);
                Assert.AreEqual((1920, 1080), (codec.Info.Width, codec.Info.Height));
                var tool = Path.Combine(AppContext.BaseDirectory, "MetadataRuntime", "exiftool.exe");
                var xmp = XDocument.Parse(Encoding.UTF8.GetString(await FileMetadataProcess.RunAsync(tool, ["-b", "-XMP", destination], default)));
                XNamespace lopata = "https://lopata.app/ns/provenance/1.0/";
                var metadata = JsonSerializer.Deserialize<OutputProvenance>(xmp.Descendants(lopata + "Provenance").Single().Value)!;
                Assert.AreEqual(facts.Scenario, metadata.Scenario);
                Assert.AreEqual(facts.ProgramVersion, metadata.ProgramVersion);
                Assert.AreEqual(facts.CreatedUtc, metadata.CreatedUtc);
            }
        }
        finally { ComponentLicenseGate.ConfirmAsync = gate; }
        CollectionAssert.AreEqual(before, File.ReadAllBytes(tiff));
    }

    [TestMethod]
    public Task CatalogOpensStandaloneWorkspaceAndCardHidesManualEditing() => ScenarioNavigationTests.Sta(() =>
    {
        var entry = ScenarioNavigationCatalog.Get(ScenarioNavigationCatalog.Collage);
        Assert.AreEqual("utilities_images", entry.ParentId);
        var navigation = new ScenarioNavigationControl();
        var locale = new LocalizationService(); locale.Load("ru");
        navigation.Configure(locale.T);
        navigation.SelectDirection(ScenarioNavigationCatalog.Utilities);
        Find<Button>(navigation, "Navigation.collage").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.IsTrue(navigation.IsCollage);
        var collage = (CollageWorkspace)navigation.Content;
        var freeText = Find<Button>(collage, "Collage.AddText");
        var exportSize = Find<Button>(collage, "Collage.ExportSizeButton");
        Assert.AreEqual(Visibility.Visible, ((FrameworkElement)freeText.Parent).Visibility);
        Assert.AreEqual(Visibility.Visible, exportSize.Visibility);
        Assert.IsFalse(Find<Button>(collage, "Collage.Save").IsEnabled);
        Find<Button>(collage, "Collage.Card").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)freeText.Parent).Visibility);
        Assert.AreEqual(Visibility.Collapsed, exportSize.Visibility);
        Assert.IsTrue(Find<Button>(collage, "Collage.AddFiles").IsEnabled);
        Assert.IsTrue(navigation.GoBack());
        Assert.IsFalse(navigation.IsCollage);
        Assert.AreEqual(ScenarioNavigationCatalog.Utilities, navigation.SelectedDirectionId);
    });

    private static BitmapSource ColorImage(int width, int height, Color color)
    {
        var bytes = new byte[width * height * 4];
        for (var index = 0; index < bytes.Length; index += 4)
        {
            bytes[index] = color.B; bytes[index + 1] = color.G; bytes[index + 2] = color.R; bytes[index + 3] = 255;
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, width * 4);
        image.Freeze();
        return image;
    }

    private static Color Pixel(BitmapSource output, int x, int y)
    {
        var bytes = new byte[4];
        output.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
        return Color.FromArgb(bytes[3], bytes[2], bytes[1], bytes[0]);
    }

    private static bool ContainsInk(BitmapSource output, Int32Rect region)
    {
        var bytes = new byte[region.Width * region.Height * 4];
        output.CopyPixels(region, bytes, region.Width * 4, 0);
        return bytes.Where((_, index) => index % 4 != 3).Any(channel => channel < 180);
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject => ScenarioNavigationTests.LogicalDescendants(root)
        .OfType<T>().Single(item => AutomationProperties.GetAutomationId(item) == id);
}
