using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGamePerspectiveTests
{
    [STATestMethod]
    public void AManualTiltKeepsTheHorizonAnchorAndFillsTheOriginalRectangle()
    {
        var original = Raster(121, 81);
        var horizon = new ThrowingGameHorizon(new(.15, .25), new(.5, .25), new(.9, .25));
        Assert.IsTrue(horizon.IsValid);
        Assert.AreSame(original, ThrowingGamePerspectiveRaster.Render(original, default, CancellationToken.None, horizon));
        var tilt = new ThrowingGameTilt(9, -12);
        Assert.AreEqual(15, tilt.Degrees, 1e-8);
        var result = ThrowingGamePerspectiveRaster.Render(original, tilt, CancellationToken.None, horizon);
        Assert.AreEqual((121, 81), (result.PixelWidth, result.PixelHeight));
        Assert.AreEqual(Pixel(original, 60, 20), Pixel(result, 60, 20));
        Assert.AreNotEqual(Pixel(original, 1, 40), Pixel(result, 1, 40));
        Assert.AreEqual((byte)255, Pixel(result, 0, 0).Alpha);
        Assert.AreEqual((byte)255, Pixel(result, 120, 80).Alpha);
        var withoutHorizon = ThrowingGamePerspectiveRaster.Render(original, tilt, CancellationToken.None);
        Assert.AreNotEqual(Pixel(result, 60, 20), Pixel(withoutHorizon, 60, 20));
    }

    [STATestMethod]
    public void ASteepTopViewShowsStrongerForeshorteningWithoutChangingTheCanvasSize()
    {
        var original = Raster(121, 81);
        var moderate = ThrowingGamePerspectiveRaster.Render(original, new(0, 15), CancellationToken.None);
        var topTilt = ThrowingGameTilt.FromDirection(0, 1.3);
        Assert.AreEqual(60, topTilt.Degrees, 1e-8);
        var steep = ThrowingGamePerspectiveRaster.Render(original, topTilt, CancellationToken.None);
        Assert.AreEqual((121, 81), (steep.PixelWidth, steep.PixelHeight));
        Assert.AreEqual(Pixel(original, 60, 40), Pixel(steep, 60, 40));
        var marker = Pixel(original, 90, 40).Blue;
        Assert.IsGreaterThan(10, Math.Abs(Pixel(steep, 90, 40).Blue - marker));
        Assert.IsLessThan(10, Math.Abs(Pixel(moderate, 90, 40).Blue - marker));
        Assert.AreEqual((byte)255, Pixel(steep, 0, 0).Alpha);
        Assert.AreEqual((byte)255, Pixel(steep, 120, 80).Alpha);
    }

    [STATestMethod]
    public void TheAiStartingCanvasRetainsLandmarksNearAllFourCorners()
    {
        const int side = 192;
        uint[] colors = [0xFF0000FF, 0xFF00FF00, 0xFFFF0000, 0xFFFFFF00];
        var source = Enumerable.Repeat(0xFF646464u, side * side).ToArray();
        for (var corner = 0; corner < colors.Length; corner++)
        {
            var left = corner % 2 == 0 ? 5 : side - 25;
            var top = corner < 2 ? 5 : side - 25;
            for (var y = top; y < top + 20; y++)
            for (var x = left; x < left + 20; x++)
                source[y * side + x] = colors[corner];
        }
        var raster = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, source, side * 4);
        var guide = ThrowingGamePerspectiveRaster.RenderGuide(raster, new(36, 48), CancellationToken.None);
        var projected = new uint[side * side];
        guide.CopyPixels(projected, side * 4, 0);
        Assert.AreEqual((side, side), (guide.PixelWidth, guide.PixelHeight));
        foreach (var color in colors)
            CollectionAssert.Contains(projected, color);
    }

    [STATestMethod]
    public void ThePerspectiveControlsFollowTheThemeAndKeepTheAngleOnItsOwnLine()
    {
        var editor = new ThrowingGamePerspectiveControl(key => key[(key.LastIndexOf('.') + 1)..],
            Raster(120, 80), hasHorizon: false, canGenerate: true) { FontSize = 23 };
        editor.Resources["TextPrimaryBrush"] = Brushes.GhostWhite;
        editor.Resources["TextSecondaryBrush"] = Brushes.LightSteelBlue;
        editor.Resources["SecondaryButtonBackgroundBrush"] = Brushes.MidnightBlue;
        editor.Measure(new Size(700, 390));
        editor.Arrange(new Rect(0, 0, 700, 390));
        editor.UpdateLayout();

        var dial = Find<ThrowingGameTiltDial>(editor, "ThrowingGames.Perspective.Dial");
        dial.SetTilt(new(36, 48));
        var angle = Find<TextBlock>(editor, "ThrowingGames.Perspective.Angle");
        var showOriginal = Find<ToggleButton>(editor, "ThrowingGames.Perspective.ShowOriginal");
        var variants = Find<ComboBox>(editor, "ThrowingGames.Perspective.Variants");
        Assert.AreEqual("60°\nDown / Right", angle.Text);
        Assert.AreEqual(TextWrapping.Wrap, angle.TextWrapping);
        Assert.AreSame(Brushes.GhostWhite, angle.Foreground);
        Assert.AreSame(Brushes.GhostWhite, showOriginal.Foreground);
        Assert.AreSame(Brushes.MidnightBlue, variants.Background);
        Assert.AreEqual(typeof(ToggleButton), showOriginal.Template.TargetType);
        Assert.AreEqual(typeof(ComboBox), variants.Template.TargetType);

        editor.Resources["TextPrimaryBrush"] = Brushes.Black;
        editor.Resources["SecondaryButtonBackgroundBrush"] = Brushes.White;
        Assert.AreSame(Brushes.Black, angle.Foreground);
        Assert.AreSame(Brushes.Black, showOriginal.Foreground);
        Assert.AreSame(Brushes.White, variants.Background);
    }

    [TestMethod]
    public void TheRequestUsesInvariantDegreesAndTheSelectedDirection()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var prompt = ThrowingGamePerspectiveWork.Prompt(new(-7.2, -9.6));
            StringAssert.Contains(prompt, "image 1 with a 12.0 degree camera tilt");
            StringAssert.Contains(prompt, "top-left edge");
            StringAssert.Contains(prompt, "7.2 degrees toward left");
            StringAssert.Contains(prompt, "9.6 degrees toward top");
            var steepTop = ThrowingGamePerspectiveWork.Prompt(new(36, 48), ThrowingGamePerspective.Top);
            StringAssert.Contains(steepTop, "60.0 degrees from the overhead direction toward the bottom-right edge");
            StringAssert.Contains(steepTop, "foreshorten the ground plane");
            StringAssert.Contains(steepTop, "near-facing sides");
            var guided = ThrowingGamePerspectiveWork.Prompt(new(36, 48), ThrowingGamePerspective.Top,
                ThrowingGamePerspectiveWork.DirectionalRecipe);
            StringAssert.Contains(guided, "30.0 degrees above the ground");
            StringAssert.Contains(guided, "facing inward from the bottom-right edge");
            StringAssert.Contains(guided, "Change only the camera position");
            StringAssert.Contains(guided, "placement and orientation of objects, and the pose and gaze");
            StringAssert.Contains(guided, "toward a side view by 60.0 degrees");
            StringAssert.Contains(guided, "ground-plane perspective of the initial canvas");
            var fullFrame = ThrowingGamePerspectiveWork.Prompt(new(3.4, 59.6), ThrowingGamePerspective.Top,
                ThrowingGamePerspectiveWork.FullFrameRecipe);
            StringAssert.Contains(fullFrame, "bottom edge, slightly to the right, and lower it 59.7 degrees");
            StringAssert.Contains(fullFrame, "30.3 degrees above the ground");
            StringAssert.Contains(fullFrame, "nearest facing sides, foreground and distant background");
            StringAssert.Contains(fullFrame, "poses, gaze and lighting");
            StringAssert.Contains(fullFrame, "continuously to the four edges");
            StringAssert.Contains(fullFrame, "3.4 degrees toward right");
            var side = ThrowingGamePerspectiveWork.Prompt(new(-30, 0), ThrowingGamePerspective.Side,
                ThrowingGamePerspectiveWork.DirectionalRecipe);
            StringAssert.Contains(side, "from the side view in reference image 1 to an oblique three-quarter view at 30.0 degrees");
            StringAssert.Contains(side, "toward the left edge");
        }
        finally { CultureInfo.CurrentCulture = prior; }
    }

    [STATestMethod]
    public void SideViewMarksThreePointsAndUsesASingleToggleablePreview()
    {
        var original = Raster(400, 240);
        var editor = new ThrowingGamePerspectiveControl(key => key, original, hasHorizon: true, canGenerate: true);
        editor.Measure(new Size(1050, 650));
        editor.Arrange(new Rect(0, 0, 1050, 650));
        editor.UpdateLayout();
        var dial = Find<ThrowingGameTiltDial>(editor, "ThrowingGames.Perspective.Dial");
        var image = Find<Image>(editor, "ThrowingGames.Perspective.Preview");
        var showOriginal = Find<ToggleButton>(editor, "ThrowingGames.Perspective.ShowOriginal");
        var markerCanvas = Find<Canvas>(editor, "ThrowingGames.Perspective.HorizonPoints");
        var apply = Find<Button>(editor, "ThrowingGames.Perspective.ApplyManual");
        var generate = Find<Button>(editor, "ThrowingGames.Perspective.Generate");
        dial.SetTilt(new(0, 8));
        Assert.IsTrue(dial.ShowHorizon);
        Assert.IsFalse(apply.IsEnabled);
        Assert.IsTrue(generate.IsEnabled);

        Click(Find<Button>(editor, "ThrowingGames.Perspective.MarkHorizon"));
        Assert.AreEqual(true, showOriginal.IsChecked);
        Assert.AreSame(original, image.Source);
        var middle = new Point(markerCanvas.ActualWidth / 2, markerCanvas.ActualHeight / 2);
        Assert.IsTrue(editor.MarkHorizonPoint(new(middle.X - 75, middle.Y - 12)));
        Assert.IsTrue(editor.MarkHorizonPoint(new(middle.X, middle.Y)));
        Assert.IsFalse(apply.IsEnabled);
        Assert.IsTrue(editor.MarkHorizonPoint(new(middle.X + 75, middle.Y + 12)));
        Assert.IsTrue(apply.IsEnabled);
        Assert.AreSame(original, image.Source);
        showOriginal.IsChecked = false;
        Assert.AreNotSame(original, image.Source);
        Assert.AreEqual((400, 240), (((BitmapSource)image.Source).PixelWidth, ((BitmapSource)image.Source).PixelHeight));
        ThrowingGameHorizon? selected = null;
        editor.ManualRequested += (_, horizon) => selected = horizon;
        Click(apply);
        Assert.IsNotNull(selected);
        Assert.IsTrue(selected.IsValid);
    }

    [STATestMethod]
    public void PerspectivePrecedesExpansionAndReturningToOriginalRestoresItsExpandedScene()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var source = files.File("source.png");
        var legacyExpanded = files.File("expanded.png");
        var aiOutput = files.File("candidate.png");
        Write(source, Raster(120, 80));
        Write(legacyExpanded, Raster(180, 80));
        Write(aiOutput, Raster(120, 80, offset: 18));
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var settings = new ThrowingGameWorldSettings(ThrowingGamePerspective.Top, ExpandWorld: true, CorrectPerspective: true);
        var oldLayout = new ThrowingGameLayout(ViewWidth: .6, ShovelSize: .12);
        var saved = store.SaveWorld(store.Create("Остров"), settings, source, oldLayout, legacyExpanded);
        var original = store.GetWorldImagePath(saved)!;
        var oldWorld = store.GetExpandedWorldImagePath(saved)!;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var page = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, saved, store);
            var next = Find<Button>(page, "ThrowingGames.World.Next");
            var save = Find<Button>(page, "ThrowingGames.Project.Save");
            PumpUntil(() => next.IsEnabled);
            Click(next);
            var editor = Find<ThrowingGamePerspectiveControl>(page, "ThrowingGames.Perspective.Editor");
            var dial = Find<ThrowingGameTiltDial>(editor, "ThrowingGames.Perspective.Dial");
            Assert.IsFalse(dial.ShowHorizon);
            dial.SetTilt(new(3, -7));
            Click(Find<Button>(editor, "ThrowingGames.Perspective.ApplyManual"));
            PumpUntil(() => save.IsEnabled);
            var manual = store.Load(saved.Id);
            var manualBasis = store.GetWorldBasisPath(manual)!;
            Assert.AreNotEqual(original, manualBasis);
            Assert.AreEqual(original, store.GetWorldImagePath(manual));
            Assert.IsNull(store.GetExpandedWorldImagePath(manual));
            StringAssert.Contains(PngTextMetadata.Read(manualBasis)["LOPATA.Provenance"], "/perspective/manual");

            Click(Find<Button>(page, "ThrowingGames.Project.StageNext"));
            var layout = Find<ThrowingGameLayoutControl>(page, "ThrowingGames.Layout");
            Assert.AreEqual(manualBasis, layout.ImagePath);
            Assert.IsFalse(page.ViewExpansionAsync(new(saved.Id, original, oldWorld,
                ThrowingGameExpansionDirection.Right, legacyExpanded)).GetAwaiter().GetResult());

            Assert.IsTrue(page.TryHandleBack());
            var stageNext = Find<Button>(page, "ThrowingGames.Project.StageNext");
            dial.SetTilt(new(0, 15));
            Assert.IsTrue(Find<Button>(editor, "ThrowingGames.Perspective.ApplyManual").IsEnabled);
            var largeTilt = new ThrowingGameTilt(36, 48);
            dial.SetTilt(largeTilt);
            Assert.IsFalse(Find<Button>(editor, "ThrowingGames.Perspective.ApplyManual").IsEnabled);
            Assert.IsFalse(stageNext.IsEnabled);
            Click(stageNext);
            Assert.AreSame(editor, Find<ThrowingGamePerspectiveControl>(page, "ThrowingGames.Perspective.Editor"));
            Assert.ThrowsExactly<InvalidDataException>(() => store.SaveWorld(manual, settings, null,
                perspective: new(null, aiOutput, largeTilt)));
            var candidate = page.ViewPerspectiveAsync(new(saved.Id, original, largeTilt, aiOutput));
            PumpUntil(() => candidate.IsCompleted);
            Assert.IsTrue(candidate.GetAwaiter().GetResult());
            Assert.IsFalse(stageNext.IsEnabled);
            Assert.AreEqual(manualBasis, store.GetWorldBasisPath(store.Load(saved.Id)));
            Click(Find<Button>(editor, "ThrowingGames.Perspective.ApplyAi"));
            PumpUntil(() => save.IsEnabled);
            Assert.IsTrue(stageNext.IsEnabled);
            Assert.AreNotEqual(manualBasis, store.GetWorldBasisPath(store.Load(saved.Id)));

            var variants = Find<ComboBox>(editor, "ThrowingGames.Perspective.Variants");
            Assert.HasCount(3, variants.Items);
            variants.SelectedIndex = 0;
            PumpUntil(() => save.IsEnabled);
            var restored = store.Load(saved.Id);
            Assert.AreEqual(original, store.GetWorldBasisPath(restored));
            Assert.AreEqual(oldLayout, restored.WorldLayout);
            Assert.AreEqual(oldWorld, store.GetExpandedWorldImagePath(restored));
            Click(Find<Button>(page, "ThrowingGames.Project.StageNext"));
            Assert.AreEqual(oldWorld, Find<ThrowingGameLayoutControl>(page, "ThrowingGames.Layout").ImagePath);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static BitmapSource Raster(int width, int height, int offset = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            pixels[i] = (byte)((x + offset) % 256);
            pixels[i + 1] = (byte)(y % 256);
            pixels[i + 2] = 49;
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static (byte Blue, byte Green, byte Red, byte Alpha) Pixel(BitmapSource source, int x, int y)
    {
        var pixel = new byte[4];
        source.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return (pixel[0], pixel[1], pixel[2], pixel[3]);
    }

    private static void Write(string path, BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static T Find<T>(DependencyObject parent, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .Single(element => AutomationProperties.GetAutomationId(element) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PumpUntil(Func<bool> ready)
    {
        if (ready()) return;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        var elapsed = Stopwatch.StartNew();
        timer.Tick += (_, _) => { if (ready() || elapsed.Elapsed > TimeSpan.FromSeconds(8)) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(ready());
    }
}
