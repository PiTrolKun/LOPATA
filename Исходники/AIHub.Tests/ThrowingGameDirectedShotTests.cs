using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameDirectedShotTests
{
    private const string Prefix = "ThrowingGames.Calibration.DirectedShot.";

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void SavedStartAndGoalControlTheShotAndTheTogglesExcludeEachOther(bool top)
    {
        var image = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Gray8, null, new byte[4096], 64);
        var view = top ? ThrowingGamePerspective.Top : ThrowingGamePerspective.Side;
        var pose = new ThrowingGameCalibrationPose(RotationX: 55, RotationZ: -47);
        var editor = new ThrowingGameCalibrationControl(key => key, image, new(view, top ? 90 : 0), pose, _ => { });
        var surface = top
            ? ThrowingGameCalibrationTrialSurface.Top(ThrowingGameCollisionMesh.Build(2, 2, [0f, 0f, 0f, 0f], 4, 4,
                new(), CancellationToken.None))
            : ThrowingGameCalibrationTrialSurface.Side(new(2, 2, new byte[4], [0, 0, 1, 1], new byte[4], new()), 4, 4);
        var layout = new ThrowingGameLayout(ViewX: .2, ViewY: .25, ViewWidth: .5, ViewHeight: .5,
            ShovelX: .3, ShovelY: .44, EnemyX: .6, EnemyY: .45);
        var markers = ThrowingGameDirectedShotMarkers.Read(surface, layout)!.Value;
        Assert.AreEqual(.2, markers.Start.X, 1e-10);
        Assert.AreEqual(.8, markers.Target.X, 1e-10);
        var radius = layout.ShovelSize * surface.SpanV / (2 * layout.ViewHeight);
        var launch = markers.Launch(surface, radius, .55, new Vector3D(), out var aim)!.Value;
        Assert.AreEqual(markers.Goal, aim);
        Assert.AreEqual(markers.Floor.X, launch.Center.X);
        Assert.AreEqual(markers.Floor.Z, launch.Center.Z);
        Assert.AreEqual(new Vector3D(), markers.Launch(surface, radius, 0, new(), out _)!.Value.Velocity);
        var raised = markers.Launch(surface, radius, .55, new Vector3D(0, 2, .5), out var adjusted)!.Value;
        Assert.AreEqual(2, adjusted.Y - aim.Y, 1e-10);
        Assert.AreEqual(top ? .5 : 0, adjusted.Z - aim.Z, 1e-10);
        Assert.IsTrue(raised.Velocity.Y > launch.Velocity.Y);

        editor.SetTrialSurface(surface, layout);
        if (top) Find<TabControl>(editor, "ThrowingGames.Calibration.Tabs").SelectedIndex = 2;
        var manual = Find<CheckBox>(editor, "ThrowingGames.Calibration.Shot.Toggle");
        var game = Find<CheckBox>(editor, Prefix + "Toggle");
        var fire = Find<Button>(editor, Prefix + "Fire");
        manual.IsChecked = true;
        game.IsChecked = true;
        Assert.AreEqual(false, manual.IsChecked);
        Assert.IsFalse(fire.IsEnabled);
        WaitFor(() => fire.IsEnabled);
        Assert.AreEqual(top, Find<Slider>(editor, Prefix + "Z").IsEnabled);
        fire.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.HasCount(1, editor.TrialBalls);
        Assert.AreEqual(launch.Center, editor.TrialBalls[0].Position);
        Assert.AreEqual(launch.Velocity, editor.TrialBalls[0].Velocity);
        manual.IsChecked = true;
        Assert.AreEqual(false, game.IsChecked);
        Assert.IsEmpty(editor.TrialBalls);
        Assert.AreEqual(pose, editor.Pose);
    }

    private static T Find<T>(DependencyObject parent, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .Single(item => AutomationProperties.GetAutomationId(item) == id);

    [STATestMethod]
    public void TopStandKeepsTheMannequinPoseForTheTargetMode()
    {
        var image = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Gray8, null, new byte[4096], 64);
        var pose = new ThrowingGameCalibrationPose(FootU: .9, FootV: .9, RotationX: 60, RotationY: 37,
            RotationZ: -45, Gravity: new(12, -9));
        var editor = new ThrowingGameCalibrationControl(key => key, image, new(ThrowingGamePerspective.Top, 40), pose,
            _ => Assert.Fail("Switching target mode must not write the saved pose."));
        var surface = ThrowingGameCalibrationTrialSurface.Top(ThrowingGameCollisionMesh.Build(2, 2,
            [0f, 0f, 0f, 0f], 4, 4, new(), CancellationToken.None));
        var layout = new ThrowingGameLayout(ShovelX: .2, ShovelY: .4, EnemyX: .8, EnemyY: .4);
        editor.SetTrialSurface(surface, layout);
        var tabs = Find<TabControl>(editor, "ThrowingGames.Calibration.Tabs");
        var pitch = Find<Slider>(editor, "ThrowingGames.Calibration.GravityPitch");
        var roll = Find<Slider>(editor, "ThrowingGames.Calibration.GravityRoll");
        Assert.AreEqual(12d, pitch.Value);
        Assert.AreEqual(-9d, roll.Value);
        tabs.SelectedIndex = 2;

        var game = Find<CheckBox>(editor, Prefix + "Toggle");
        var target = Find<CheckBox>(editor, Prefix + "TargetToggle");
        var power = Find<Slider>(editor, Prefix + "Power");
        var fire = Find<Button>(editor, Prefix + "Fire");
        game.IsChecked = true;
        power.Value = 0;
        WaitFor(() => fire.IsEnabled);
        fire.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var drop = editor.TrialBalls.Single();
        Assert.AreEqual(new Vector3D(), drop.Velocity);
        Assert.AreEqual(0, (drop.Position - drop.Floor - 2.25 * drop.Radius * pose.Gravity!.Up).Length, 1e-10);
        Find<Button>(editor, Prefix + "Reset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        power.Value = 0;
        target.IsChecked = true;
        Assert.AreEqual(pose, editor.PreviewPose);
        Assert.AreEqual(60d, Find<Slider>(editor, "ThrowingGames.Calibration.RotationX").Value);
        Assert.IsFalse(fire.IsEnabled);
        WaitFor(() => fire.IsEnabled);
        fire.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var ball = editor.TrialBalls.Single();
        Assert.IsTrue(ball.Velocity.X > 0 && ball.Velocity.Y > 0);
        Assert.AreEqual(drop.Position, ball.Position);
        Assert.AreEqual(pose, editor.Pose);

        game.IsChecked = false;
        Assert.AreEqual(pose, editor.PreviewPose);
        Assert.AreEqual(60d, Find<Slider>(editor, "ThrowingGames.Calibration.RotationX").Value);
        Assert.IsTrue(Find<Slider>(editor, "ThrowingGames.Calibration.RotationZ").IsEnabled);
        Assert.AreEqual(0d, power.Value);
    }

    [TestMethod]
    public void CalibratingTheMannequinDoesNotChangeTheTopGravity()
    {
        var orientation = new ThrowingGameGravityOrientation(24, -19);
        var pose = new ThrowingGameCalibrationPose(RotationZ: 25);
        var trial = new ThrowingGameTrialSimulation(pose, ThrowingGamePerspective.Top, (_, _) => null,
            gravityOrientation: orientation);
        var drop = new ThrowingGameTrialLaunch(new(), new(0, 1, 0), new(), .09);
        var original = trial.Predict(drop)!;
        trial.UpdateCalibration(pose with { RotationX = 60, RotationZ = -47 });
        var rotated = trial.Predict(drop)!;
        CollectionAssert.AreEqual(original.Points.ToArray(), rotated.Points.ToArray());
        var movement = rotated.Points[24] - drop.Center;
        Assert.AreEqual(0d, Vector3D.CrossProduct(movement, orientation.Up).Length, 1e-10);
        Assert.IsTrue(Vector3D.DotProduct(movement, orientation.Up) < 0);
    }

    [TestMethod]
    public void TargetShotReachesAnAirborneSideGoalAndRejectsAnObstructedLaunch()
    {
        var launch = new ThrowingGameTrialLaunch(new(0, 0, 0), new(0, .2, 0), new(), .05);
        var goal = new Point3D(2, .6, 0);
        var clear = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Side, Floor);
        var shot = clear.FindTargetShot(launch, goal, 4);
        Assert.IsNotNull(shot);
        Assert.IsNotNull(clear.CheckTargetShot(shot.Launch, goal, shot.TargetCenter));
        Assert.IsTrue(shot.Forecast.Points.Any(point => (point - goal).Length < .055));
        Assert.IsEmpty(clear.Balls);

        var obstructed = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Side,
            (center, radius) => center.X + radius >= .25 && center.X < .25
                ? new(new(-1, 0, 0), center.X + radius - .25) : Floor(center, radius));
        Assert.IsNull(obstructed.FindTargetShot(launch, goal, 4));

        static ThrowingGameTrialContact? Floor(Point3D center, double radius) =>
            center.Y < radius ? new(new(0, 1, 0), radius - center.Y) : null;
    }

    [TestMethod]
    public async Task SavedTopScenePermitsALowHitAndAnArcOverTheObstacle()
    {
        var directory = Environment.GetEnvironmentVariable("LOPATA_COLLISION_LIVE_TERRAIN");
        if (string.IsNullOrWhiteSpace(directory))
            Assert.Inconclusive("Set the saved Test 2 terrain directory.");
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "terrain.json")));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var id = receipt.RootElement.GetProperty("scene").GetProperty("projectId").GetString()!;
        var summary = receipt.RootElement.GetProperty("summary").Deserialize<ThrowingGameTerrainSummary>(options)!;
        var scale = receipt.RootElement.GetProperty("scale").Deserialize<ThrowingGameTerrainScale>(options);
        var store = new ThrowingGameProjects();
        var scene = await store.GetCollisionSceneAsync(store.Load(id), default);
        var terrain = new ThrowingGameTerrainResult(id, scene.SourcePath, scene.Layout, scene.Camera, scale,
            Path.Combine(directory, "height.png"), Path.Combine(directory, "distance.png"), summary, null);
        var mesh = ThrowingGameCollisionMesh.Read(terrain).Build(new(HeightFactor: 1.55, Density: 256));
        var surface = ThrowingGameCalibrationTrialSurface.Top(mesh, metric: true);
        var markers = ThrowingGameDirectedShotMarkers.Read(surface, scene.Layout)!.Value;
        var radius = scene.Layout.ShovelSize * surface.SpanV / (2 * scene.Layout.ViewHeight);
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, surface.Contact, escapeDistance: 5,
            outsideScene: surface.IsOutside);
        var low = trial.Predict(markers.Launch(surface, radius, .46, new Vector3D(0, 1.0, 0), out _)!.Value)!;
        var high = trial.Predict(markers.Launch(surface, radius, .46, new Vector3D(0, 1.8, 0), out _)!.Value)!;
        var lowProgress = Progress(low.FirstContact);
        var highProgress = Progress(high.FirstContact);
        Console.WriteLine($"Test 2 first contact along the start–target line: low={lowProgress:F3}, high={highProgress:F3}");
        Assert.IsTrue(lowProgress is > .15 and < .72);
        Assert.IsTrue(highProgress > .82 && highProgress > lowProgress + .25);

        var origin = markers.Launch(surface, radius, 0, new(), out _)!.Value;
        var shot = trial.FindTargetShot(origin, markers.Goal, surface.Scale, surface.Contact);
        Assert.IsNotNull(shot);
        Assert.IsNotNull(shot.Forecast.FirstContact);
        Assert.AreEqual(origin.Center, shot.Forecast.Points[0]);
        var contact = shot.Forecast.FirstContact.Value;
        var error = new Vector(contact.X - markers.Goal.X, contact.Z - markers.Goal.Z).Length;
        Console.WriteLine($"Test 2 automatic arc: planimetric miss={error:F4} m, radius={radius:F4} m, speed={shot.Launch.Velocity.Length:F3} m/s");
        Assert.IsTrue(error < radius);
        Assert.IsTrue(trial.TryFire(shot.Launch));
        var launched = trial.Balls.Single();
        for (var i = 0; i < 2400 && launched.FirstContact is null && launched.IsActive; i++)
            trial.Advance(1d / 120);
        Assert.AreEqual(contact, launched.FirstContact);

        double Progress(Point3D? point)
        {
            if (point is not { } contact) return double.NaN;
            var direction = markers.Goal - markers.Floor;
            direction.Y = 0;
            return Vector3D.DotProduct(contact - markers.Floor, direction) / direction.LengthSquared;
        }
    }

    private static void WaitFor(Func<bool> ready)
    {
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => { if (ready() || elapsed.ElapsedMilliseconds > 3000) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(ready());
    }
}
