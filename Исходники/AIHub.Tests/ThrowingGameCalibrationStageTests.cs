using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCalibrationStageTests
{
    [STATestMethod]
    public void GravityGuideStaysHorizontalWhileTheCastTilts()
    {
        const int width = 600;
        const int height = 400;
        var viewport = new ThrowingGameTopCalibrationViewport(mannequin: false);
        var mesh = ThrowingGameCollisionMesh.Build(3, 3, [0f, 0f, 0f, 0f, .8f, 0f, 0f, 0f, 0f],
            4, 4, new(), CancellationToken.None);
        viewport.SetScene(mesh, Matrix3D.Identity);
        viewport.Measure(new Size(width, height));
        viewport.Arrange(new Rect(0, 0, width, height));
        WaitFor(() => viewport.Children[1].Visibility == Visibility.Visible);
        var level = Render();
        viewport.SetScene(mesh, new ThrowingGameGravityOrientation(14, -25).SceneToLevel);
        var tilted = Render();
        viewport.SetAcross(true);
        var across = Render();
        foreach (var pixels in new[] { level, tilted, across })
        {
            var line = Enumerable.Range(0, height).MaxBy(y => RedCount(pixels, y));
            Assert.AreEqual(256d, line, 1);
            Assert.IsTrue(RedCount(pixels, line) > width * .8);
            Assert.IsTrue(Enumerable.Range(line - 60, 40).Sum(y => RedCount(pixels, y)) > 20);
        }
        Assert.IsFalse(level.AsSpan().SequenceEqual(tilted), "Tilting must change the 3D cast.");

        byte[] Render()
        {
            viewport.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(viewport);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }

        static int RedCount(byte[] pixels, int y) => Enumerable.Range(0, width).Count(x =>
        {
            var offset = (y * width + x) * 4;
            return pixels[offset] < 110 && pixels[offset + 1] < 110 && pixels[offset + 2] > 170;
        });
    }

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RouteKeepsTheFeetAnchoredAndRestoresThePose(bool topView)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var store = new ThrowingGameProjects();
            var sourcePath = files.File("scene.png");
            WriteScene(sourcePath);
            var view = topView ? ThrowingGamePerspective.Top : ThrowingGamePerspective.Side;
            var layout = new ThrowingGameLayout(ViewX: .25, ViewY: .25, ViewWidth: .5, ViewHeight: .5);
            var game = store.SaveWorld(store.Create("Calibration stage test"), new(view), sourcePath, layout);
            if (!topView)
            {
                var scene = store.GetCollisionSceneAsync(game, default);
                WaitFor(() => scene.IsCompleted);
                var save = store.SaveSideCollisionAsync(scene.GetAwaiter().GetResult(), new(64, 64,
                    new byte[4096], new byte[4096], new byte[4096], new(Ground: new(.1, .7, .9, .7))), default);
                WaitFor(() => save.IsCompleted);
                save.GetAwaiter().GetResult();
            }
            var page = OpenCalibration(store, game);
            var editor = Find<ThrowingGameCalibrationControl>(page, "ThrowingGames.Calibration.Workspace")!;
            var tabs = Find<TabControl>(editor, "ThrowingGames.Calibration.Tabs");
            if (topView)
            {
                Assert.IsNotNull(tabs);
                Assert.HasCount(3, tabs.Items);
                Assert.AreSame(Find<TabItem>(editor, "ThrowingGames.Calibration.GravityTab"), tabs.SelectedItem);
                Assert.AreEqual(Visibility.Collapsed, Find<TabItem>(editor, "ThrowingGames.Calibration.StandTab")!.Visibility);
                tabs.SelectedItem = Find<TabItem>(editor, "ThrowingGames.Calibration.MannequinTab");
            }
            else Assert.IsNull(tabs);
            var viewport = Find<ThrowingGameCalibrationViewport>(editor, "ThrowingGames.Calibration.Viewport")!;
            viewport.Measure(new System.Windows.Size(640, 440));
            viewport.Arrange(new Rect(0, 0, 640, 440));

            var originalFoot = viewport.FootPoint;
            if (topView) editor.PlaceFeet(.3, .7);
            else Assert.IsTrue(viewport.TryPlaceAt(new System.Windows.Point(240, 300)));
            var movedFoot = viewport.FootPoint;
            Assert.AreNotEqual(originalFoot, movedFoot);
            if (!topView) Assert.AreEqual(new System.Windows.Point(240, 300), movedFoot);
            var expected = editor.Pose with { RotationX = 27, RotationY = -43, RotationZ = 11 };
            Rotate(editor, expected);
            Assert.AreEqual(expected, editor.Pose);
            Assert.AreEqual(movedFoot, viewport.FootPoint);

            Click(Find<Button>(editor, "ThrowingGames.Calibration.ResetRotation")!);
            Assert.AreEqual(expected with { RotationX = 0, RotationY = 0, RotationZ = 0 }, editor.Pose);
            Assert.AreEqual(movedFoot, viewport.FootPoint);
            Rotate(editor, expected);

            Assert.IsTrue(page.TryHandleBack());
            Next(page, "ThrowingGames.Project.StageNext");
            WaitForCalibration(page);
            Assert.AreSame(editor, Find<ThrowingGameCalibrationControl>(page, "ThrowingGames.Calibration.Workspace"));
            Assert.AreEqual(expected, editor.Pose);

            Click(Find<Button>(page, "ThrowingGames.Project.Save")!);
            WaitFor(() => Find<TextBlock>(page, "ThrowingGames.Project.Status")?.Text == "ThrowingGames.Project.WorldSaved");
            var reopened = OpenCalibration(store, store.Load(game.Id));
            Assert.AreEqual(expected, Find<ThrowingGameCalibrationControl>(reopened, "ThrowingGames.Calibration.Workspace")!.Pose);
            if (!topView)
            {
                Next(reopened, "ThrowingGames.Project.StageNext");
                var projectile = Find<ThrowingGameProjectileControl>(reopened, "ThrowingGames.Projectile.Workspace")!;
                Assert.AreEqual(10.1, projectile.Settings.MassKg);
                var mass = Find<TextBox>(projectile, "ThrowingGames.Projectile.Mass")!;
                mass.Text = "0";
                Assert.IsFalse(projectile.IsInputValid);
                mass.Text = "14";
                Assert.IsTrue(projectile.IsInputValid);
                Click(Find<Button>(reopened, "ThrowingGames.Project.Save")!);
                WaitFor(() => Find<TextBlock>(reopened, "ThrowingGames.Project.Status")?.Text == "ThrowingGames.Project.WorldSaved");
                Assert.AreEqual(14d, ThrowingGameProjects.ReadProjectile(store.Load(game.Id)).MassKg);
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void WriteScene(string path)
    {
        const int size = 128;
        var pixels = Enumerable.Repeat((byte)150, size * size * 3).ToArray();
        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgr24, null, pixels, size * 3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static ThrowingGamesProjectControl OpenCalibration(ThrowingGameProjects store, ThrowingGameProject game)
    {
        var page = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, game, store);
        Next(page, "ThrowingGames.World.Next");
        Next(page, "ThrowingGames.Project.StageNext");
        Next(page, "ThrowingGames.Project.StageNext");
        Next(page, "ThrowingGames.Project.StageNext");
        if (game.WorldSettings.Perspective == ThrowingGamePerspective.Side)
        {
            WaitFor(() => Find<ThrowingGameSideSceneAssemblyControl>(page, "ThrowingGames.SideAssembly.Workspace")?.IsEnabled == true);
            Next(page, "ThrowingGames.Project.StageNext");
            WaitFor(() => Find<ThrowingGameObjectZonesControl>(page, "ThrowingGames.ObjectZones.Workspace")?.IsEnabled == true);
            var zones = Find<ThrowingGameObjectZonesControl>(page, "ThrowingGames.ObjectZones.Workspace")!;
            var next = Find<Button>(page, "ThrowingGames.Project.StageNext")!;
            if (!zones.Zones.IsComplete)
            {
                Assert.IsFalse(next.IsEnabled);
                Assert.IsTrue(zones.TryPickPoint(new(.2, .2)));
                Assert.IsTrue(zones.TryPickPoint(new(.4, .45)));
                Assert.IsFalse(next.IsEnabled);
                Click(Find<Button>(page, "ThrowingGames.Project.Save")!);
                WaitFor(() => Find<TextBlock>(page, "ThrowingGames.Project.Status")?.Text == "ThrowingGames.Project.WorldSaved");
                var scene = store.GetCollisionSceneAsync(game, default);
                WaitFor(() => scene.IsCompleted);
                var partial = store.LoadObjectZonesAsync(scene.GetAwaiter().GetResult(), default);
                WaitFor(() => partial.IsCompleted);
                Assert.HasCount(1, partial.GetAwaiter().GetResult()!.Zones);

                Find<ComboBox>(zones, "ThrowingGames.ObjectZones.Purpose")!.SelectedIndex = (int)ThrowingGameZonePurpose.EnemyMovement;
                Assert.IsTrue(zones.TryPickPoint(new(.6, .2)));
                Assert.IsTrue(zones.TryPickPoint(new(.8, .45)));
            }
            Next(page, "ThrowingGames.Project.StageNext");
        }
        WaitForCalibration(page);
        return page;
    }

    private static void WaitForCalibration(ThrowingGamesProjectControl page) =>
        WaitFor(() => Find<ThrowingGameCalibrationControl>(page, "ThrowingGames.Calibration.Workspace")?.IsEnabled == true);

    private static void Rotate(ThrowingGameCalibrationControl editor, ThrowingGameCalibrationPose pose)
    {
        Find<Slider>(editor, "ThrowingGames.Calibration.RotationX")!.Value = pose.RotationX;
        Find<Slider>(editor, "ThrowingGames.Calibration.RotationY")!.Value = pose.RotationY;
        Find<Slider>(editor, "ThrowingGames.Calibration.RotationZ")!.Value = pose.RotationZ;
    }

    private static T? Find<T>(DependencyObject parent, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .SingleOrDefault(item => AutomationProperties.GetAutomationId(item) == id);

    private static void Next(ThrowingGamesProjectControl page, string id)
    {
        WaitFor(() => Find<Button>(page, id)?.IsEnabled == true);
        Click(Find<Button>(page, id)!);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void WaitFor(Func<bool> ready)
    {
        if (ready()) return;
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (ready() || elapsed.Elapsed > TimeSpan.FromSeconds(8)) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(ready(), "The calibration route did not finish updating.");
    }
}
