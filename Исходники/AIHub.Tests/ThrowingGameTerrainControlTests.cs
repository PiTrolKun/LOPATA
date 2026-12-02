using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls.ProfessionalImages;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameTerrainControlTests
{
    [TestMethod]
    public void ZoomKeepsTheReferencePointUnderThePointerAndPanStaysInsideTheMap()
    {
        var view = new ThrowingGameTerrainViewport();
        var viewport = new Size(400, 400);
        var image = new Size(800, 800);
        var pointer = new Point(100, 130);
        var fit = view.Bounds(viewport, image);
        var referenceX = (pointer.X - fit.X) / fit.Width;
        var referenceY = (pointer.Y - fit.Y) / fit.Height;
        Assert.IsTrue(view.ZoomAt(viewport, image, pointer, 120));
        var zoomed = view.Bounds(viewport, image);
        Assert.IsGreaterThan(fit.Width, zoomed.Width);
        Assert.AreEqual(referenceX, (pointer.X - zoomed.X) / zoomed.Width, 1e-10);
        Assert.AreEqual(referenceY, (pointer.Y - zoomed.Y) / zoomed.Height, 1e-10);

        view.MoveBy(viewport, image, new Vector(500, -500));
        var panned = view.Bounds(viewport, image);
        Assert.AreEqual(0d, panned.X, 1e-10);
        Assert.AreEqual(viewport.Height, panned.Bottom, 1e-10);
        Assert.IsTrue(view.ZoomAt(viewport, image, pointer, -120));
        Assert.AreEqual(fit, view.Bounds(viewport, image));
    }

    [STATestMethod]
    public void LayoutWithoutExpansionKeepsBothMarkersThroughRefinementAndTerrain()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var sourcePath = fixture.File("world.png");
        const int side = 128;
        var original = Pixels(side, 50, 50, 45);
        var bitmap = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, original, side * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(sourcePath)) encoder.Save(stream);

        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(fixture.File("profile"), () => new()));
        var store = new ThrowingGameProjects();
        var layout = new ThrowingGameLayout(ViewX: .25, ViewY: .25, ViewWidth: .5, ViewHeight: .5,
            ShovelX: .375, ShovelY: .55, EnemyX: .625, EnemyY: .55);
        var game = store.SaveWorld(store.Create("Terrain test"), new(ThrowingGamePerspective.Top, RefineWithAi: true), sourcePath, layout);
        var scene = store.OpenSceneRefinement(game, store.GetWorldImagePath(game)!);
        new ProfessionalImageStore(scene.RootFolder).Import(scene, new LayerSource("accepted.png", [], side, side, Pixels(side, 60, 35, 210)));

        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var page = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, store.Load(game.Id), store);
        var owner = new Window { Content = page, Width = 1280, Height = 720, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            owner.Show();
            var next = Find<Button>(page, "ThrowingGames.World.Next");
            PumpUntil(() => next.IsEnabled);
            Click(next);
            owner.UpdateLayout();
            var placement = Find<ThrowingGameLayoutControl>(page, "ThrowingGames.Layout");
            Assert.IsTrue(Find<Thumb>(placement, "ThrowingGames.Layout.ShovelSample").IsVisible);
            Assert.IsTrue(Find<Thumb>(placement, "ThrowingGames.Layout.EnemySample").IsVisible);
            Assert.IsFalse(Find<Thumb>(placement, "ThrowingGames.Layout.CameraFrame").IsVisible);
            Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(placement).OfType<Button>()
                .Any(button => AutomationProperties.GetAutomationId(button) == "ThrowingGames.Layout.ExpandRight"));
            MoveMarker(Find<Thumb>(placement, "ThrowingGames.Layout.Shovel"), Key.Left);
            MoveMarker(Find<Thumb>(placement, "ThrowingGames.Layout.Enemy"), Key.Right);
            var placed = layout with { ShovelX = layout.ShovelX - .01, EnemyX = layout.EnemyX + .01 };
            Assert.AreEqual(placed, placement.Layout);

            Click(Find<Button>(page, "ThrowingGames.Project.StageNext"));
            var advance = Find<Button>(page, "ThrowingGames.Project.StageNext");
            PumpUntil(() => advance.IsEnabled);
            Assert.IsNotNull(Find<ProfessionalImageView>(page, "ThrowingGames.Refine.Editor"));

            Click(advance);
            var terrain = Find<ThrowingGameTerrainControl>(page, "ThrowingGames.Terrain.Workspace");
            var run = Find<Button>(terrain, "ThrowingGames.Terrain.Run");
            PumpUntil(() => run.IsEnabled);
            var status = Find<TextBlock>(terrain, "ThrowingGames.Terrain.Status");
            Assert.AreEqual(string.Empty, status.Text);
            var map = Find<FrameworkElement>(terrain, "ThrowingGames.Terrain.Map");
            map.Measure(new Size(400, 400));
            map.Arrange(new Rect(0, 0, 400, 400));
            map.UpdateLayout();

            var preview = new RenderTargetBitmap(400, 400, 96, 96, PixelFormats.Pbgra32);
            preview.Render(map);
            var acceptedColor = ReadPixel(preview, 200, 100);
            Assert.AreEqual(210d, acceptedColor[2], 2, "Terrain must read the accepted composite.");
            Assert.AreEqual(35d, acceptedColor[1], 2);
            var startMarker = ReadPixel(preview, 92, 240);
            var targetMarker = ReadPixel(preview, 308, 240);
            Assert.IsTrue(startMarker[1] > 225 && targetMarker[1] > 225, "Both markers must use the edited positions within the crop.");

            var scale = Find<ComboBox>(terrain, "ThrowingGames.Terrain.Scale");
            Assert.AreEqual(6, scale.Items.Count);
            scale.SelectedIndex = 3;
            Assert.AreEqual("ThrowingGames.Terrain.ScaleHint", status.Text);
            Assert.IsTrue(Find<Button>(terrain, "ThrowingGames.Terrain.ScaleLine").IsEnabled);
            Assert.IsTrue(page.TryHandleBack());
            Assert.IsNotNull(Find<ProfessionalImageView>(page, "ThrowingGames.Refine.Editor"));
            Assert.IsTrue(page.TryHandleBack());
            Assert.AreEqual(placed, Find<ThrowingGameLayoutControl>(page, "ThrowingGames.Layout").Layout);
            var save = Find<Button>(page, "ThrowingGames.Project.Save");
            Click(save);
            PumpUntil(() => save.IsEnabled);
            Assert.AreEqual(placed, store.Load(game.Id).WorldLayout);
        }
        finally
        {
            owner.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void MoveMarker(Thumb marker, Key direction)
    {
        Assert.IsTrue(marker.IsVisible && marker.Focusable && marker.IsHitTestVisible);
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(marker)!, 0, direction)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        marker.RaiseEvent(input);
        Assert.IsTrue(input.Handled);
    }

    private static byte[] Pixels(int side, byte blue, byte green, byte red) =>
        Enumerable.Repeat(new byte[] { blue, green, red, 255 }, side * side).SelectMany(pixel => pixel).ToArray();

    private static byte[] ReadPixel(BitmapSource image, int x, int y)
    {
        var pixel = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel;
    }

    private static T Find<T>(DependencyObject parent, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .Single(item => AutomationProperties.GetAutomationId(item) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PumpUntil(Func<bool> ready)
    {
        if (ready()) return;
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (ready() || elapsed.Elapsed >= TimeSpan.FromSeconds(5)) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(ready(), "The project screen did not finish updating.");
    }
}
