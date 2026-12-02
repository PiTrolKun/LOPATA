using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSideCollisionControlTests
{
    [STATestMethod]
    public void AppliedSuggestionFillsOnlyUnmarkedPixelsAndKeepsManualRoles()
    {
        const int width = 4;
        const int height = 2;
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, new byte[32], 16);
        var settings = new ThrowingGameSideCollisionSettings(2, 3, new(.1, .6, .9, .6));
        var editor = new ThrowingGameSideCollisionControl(key => key, image, new(),
            new(width, height,
                [1, 0, 0, 0, 0, 0, 0, 0], [1, 1, 1, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0, 0, 0], settings,
                [0, 1, 0, 0, 0, 0, 0, 0], [0, 0, 1, 0, 0, 0, 0, 0]));
        var proposed = new ThrowingGameSidePlaneSuggestion(width, height, [3, 1, 3, 1, 2, 3, 0, 3], .8, 1.2);
        var edits = 0;
        editor.Changed += () => edits++;
        var controls = ScenarioNavigationTests.LogicalDescendants(editor).OfType<Button>().ToList();
        var apply = controls.Single(item => AutomationProperties.GetAutomationId(item) == "ThrowingGames.SideCollision.ApplySuggestion");
        var cancel = controls.Single(item => AutomationProperties.GetAutomationId(item) == "ThrowingGames.SideCollision.CancelSuggestion");

        editor.PreviewSuggestion(proposed);
        Assert.AreEqual(Visibility.Visible, apply.Visibility);
        Assert.AreEqual(0, editor.GetSnapshot().Background[5]);
        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual(0, edits);
        Assert.AreEqual(Visibility.Collapsed, apply.Visibility);

        editor.PreviewSuggestion(proposed);
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var result = editor.GetSnapshot();
        Assert.AreEqual(1, edits);
        Assert.AreEqual(settings, result.Settings);
        CollectionAssert.AreEqual(new byte[] { 1, 0, 0, 1, 0, 0, 0, 0 }, result.Foreground);
        CollectionAssert.AreEqual(new byte[] { 1, 1, 1, 0, 1, 0, 0, 0 }, result.Middle);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 0, 0, 1, 0, 1 }, result.Background);
        Assert.AreEqual(1, result.FloorOverrides![1]);
        Assert.AreEqual(1, result.ObstacleOverrides![2]);
    }

    [TestMethod]
    public void ABrushStrokeFillsTheWholePathAndErasesOnlyItsSelectedMask()
    {
        const int width = 24;
        const int height = 12;
        var front = new byte[width * height];
        var middle = new byte[width * height];
        var back = new byte[width * height];
        var start = new Point(2, 5);
        var end = new Point(21, 5);
        var dirty = ThrowingGameSideCollisionRaster.Stroke(middle, width, height, start, end, 3, erase: false);
        Assert.AreEqual(new Int32Rect(1, 4, 22, 3), dirty);
        for (var x = 2; x <= 21; x++) Assert.AreEqual(1, middle[5 * width + x]);
        Assert.IsTrue(ThrowingGameSideCollisionRaster.Stroke(middle, width, height, start, end, 3, erase: false).IsEmpty);
        ThrowingGameSideCollisionRaster.Stroke(front, width, height, start, end, 3, erase: false);
        ThrowingGameSideCollisionRaster.Stroke(back, width, height, start, end, 3, erase: false);

        var center = new Point(12, 5);
        ThrowingGameSideCollisionRaster.Stroke(middle, width, height, center, center, 1, erase: true);
        Assert.AreEqual(0, middle[5 * width + 12]);
        Assert.AreEqual(1, middle[5 * width + 11]);
        Assert.AreEqual(1, front[5 * width + 12]);
        Assert.AreEqual(1, back[5 * width + 12]);
    }

    [STATestMethod]
    public void PreviewShowsThreeIndependentMasksAndTheirOverlap()
    {
        const int size = 8;
        var pixels = new byte[size * size * 4];
        for (var index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
        var source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var front = new byte[size * size];
        var middle = new byte[size * size];
        var back = new byte[size * size];
        const int row = 4;
        front[row * size + 2] = front[row * size + 5] = 1;
        middle[row * size + 3] = middle[row * size + 5] = 1;
        back[row * size + 4] = back[row * size + 5] = 1;
        var editor = new ThrowingGameSideCollisionControl(key => key, source, new ThrowingGameLayout(),
            new(size, size, front, middle, back, new(2.5, .75)));

        front[row * size + 2] = 0;
        var snapshot = editor.GetSnapshot();
        snapshot.Middle[row * size + 3] = 0;
        Assert.AreEqual(1, editor.GetSnapshot().Foreground[row * size + 2]);
        Assert.AreEqual(1, editor.GetSnapshot().Middle[row * size + 3]);
        Assert.AreEqual(new ThrowingGameSideCollisionSettings(2.5, .75), snapshot.Settings);

        var canvas = ScenarioNavigationTests.LogicalDescendants(editor).OfType<FrameworkElement>()
            .Single(item => AutomationProperties.GetAutomationId(item) == "ThrowingGames.SideCollision.Canvas");
        const int display = 240;
        canvas.Measure(new Size(display, display));
        canvas.Arrange(new Rect(0, 0, display, display));
        var preview = new RenderTargetBitmap(display, display, 96, 96, PixelFormats.Pbgra32);
        preview.Render(canvas);
        var foregroundColor = ReadPixel(preview, 2, row);
        var middleColor = ReadPixel(preview, 3, row);
        var backgroundColor = ReadPixel(preview, 4, row);
        var overlapColor = ReadPixel(preview, 5, row);
        Assert.IsTrue(foregroundColor[2] > foregroundColor[0] && foregroundColor[2] > foregroundColor[1]);
        Assert.IsTrue(middleColor[1] > middleColor[0] && middleColor[1] > middleColor[2]);
        Assert.IsTrue(backgroundColor[0] > backgroundColor[1] && backgroundColor[0] > backgroundColor[2]);
        Assert.IsFalse(overlapColor.SequenceEqual(foregroundColor));
        Assert.IsFalse(overlapColor.SequenceEqual(middleColor));
        Assert.IsFalse(overlapColor.SequenceEqual(backgroundColor));

        static byte[] ReadPixel(BitmapSource image, int x, int y)
        {
            var sample = new byte[4];
            image.CopyPixels(new Int32Rect(x * 30 + 15, y * 30 + 15, 1, 1), sample, 4, 0);
            return sample;
        }
    }
}
