using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSideStandDepthTests
{
    [TestMethod]
    public void EqualImageMarkersCanLaunchAcrossTheTwoSavedDepths()
    {
        var surface = MakeSurface();
        var point = new ThrowingGameImagePoint(.4, .25);
        var placement = new ThrowingGameSideObjectPlacement(point, point, ShovelDepth: .5, EnemyDepth: -.5);
        var markers = ThrowingGameDirectedShotMarkers.Read(surface, new(), placement)!.Value;
        Assert.AreEqual(1.5, markers.Floor.Z, 1e-10);
        Assert.AreEqual(-2d, markers.Goal.Z, 1e-10);
        Assert.IsTrue(markers.HasDepth);
        Assert.IsNull(ThrowingGameDirectedShotMarkers.Read(surface, new(), new(point, point)));
        Assert.IsFalse(ThrowingGameDirectedShotMarkers.Read(surface, new())!.Value.HasDepth);

        var shot = markers.Launch(surface, .1, .6, new(), out var aim)!.Value;
        Assert.AreEqual(markers.Goal, aim);
        Assert.IsTrue(shot.Velocity.Z < 0);
        var spatial = Simulation(surface);
        Assert.IsTrue(spatial.TryFire(shot));
        Assert.AreEqual(shot.Center.Z, spatial.Balls[0].Position.Z);
        var planar = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Side, surface.Contact);
        Assert.IsTrue(planar.TryFire(shot));
        Assert.AreEqual(0d, planar.Balls[0].Position.Z);
        Assert.AreEqual(0d, planar.Balls[0].Velocity.Z);
    }

    [TestMethod]
    public void MovingOnlyTheShovelDepthDoesNotResnapItsHeight()
    {
        var surface = MakeSurface();
        var layout = new ThrowingGameLayout();
        var legacy = ThrowingGameDirectedShotMarkers.Read(surface, layout)!.Value;
        var targetDepthOnly = ThrowingGameDirectedShotMarkers.Read(surface, layout, new(EnemyDepth: -.5))!.Value;
        Assert.AreEqual(legacy.Floor, targetDepthOnly.Floor);
        Assert.AreEqual(-2d, legacy.Floor.Y, 1e-10);

        foreach (var depth in new[] { -.5, .5 })
        {
            var shovelDepthOnly = ThrowingGameDirectedShotMarkers.Read(surface, layout, new(ShovelDepth: depth))!.Value;
            Assert.AreEqual(legacy.Start, shovelDepthOnly.Start);
            Assert.AreEqual(-1.2, shovelDepthOnly.Floor.Y, 1e-10);
            Assert.AreEqual(depth < 0 ? -2 : 1.5, shovelDepthOnly.Floor.Z, 1e-10);
        }
    }

    [TestMethod]
    public void SideTargetSolverRequiresTheRightDepthAndRetainsItInTheForecast()
    {
        var surface = MakeSurface();
        var placement = new ThrowingGameSideObjectPlacement(new(.25, .35), new(.75, .35), ShovelDepth: .5, EnemyDepth: -.5);
        var markers = ThrowingGameDirectedShotMarkers.Read(surface, new(), placement)!.Value;
        var origin = markers.Launch(surface, .1, 0, new(), out _)!.Value;
        var simulation = Simulation(surface);
        var target = simulation.FindTargetShot(origin, markers.Goal, surface.Scale, surface.ContactWithSideDepth);
        Assert.IsNotNull(target);
        Assert.AreEqual(origin.Center.Z, target.Forecast.Points[0].Z);
        Assert.IsTrue(target.Launch.Velocity.Z < 0);
        Assert.IsTrue(target.Forecast.Points.Min(point => point.Z) <= markers.Goal.Z + origin.Radius * 1.1);
        Assert.IsNotNull(simulation.CheckTargetShot(target.Launch, markers.Goal, target.TargetCenter, surface.ContactWithSideDepth));

        var velocity = target.Launch.Velocity;
        velocity.Z = 0;
        Assert.IsNull(simulation.CheckTargetShot(target.Launch with { Velocity = velocity }, markers.Goal,
            target.TargetCenter, surface.ContactWithSideDepth));
    }

    [TestMethod]
    public void SpatialBallHitsTheMiddleSheetOnlyWithinItsRadiusAndLandsAcrossTheFloor()
    {
        var surface = MakeSurface(withSilhouette: true);
        var justNear = surface.ContactWithSideDepth(new(.4, 1, .05), .1);
        Assert.IsNotNull(justNear);
        Assert.AreEqual(new Vector3D(0, 0, 1), justNear.Value.Normal);
        Assert.AreEqual(.05, justNear.Value.Depth, 1e-10);
        Assert.IsNull(surface.ContactWithSideDepth(new(.4, 1, .2), .1));
        Assert.IsNotNull(surface.Contact(new(.4, 1, .2), .1));
        var corner = surface.ContactWithSideDepth(new(-.03, 1, .04), .1);
        Assert.IsNotNull(corner);
        Assert.AreEqual(-.6, corner.Value.Normal.X, 1e-8);
        Assert.AreEqual(.8, corner.Value.Normal.Z, 1e-8);

        foreach (var depth in new[] { -3d, 0d, 2d })
        {
            var support = surface.ContactWithSideDepth(new(-1, -1.95, depth), .1);
            Assert.IsNotNull(support);
            Assert.AreEqual(new Vector3D(0, 1, 0), support.Value.Normal);
        }
        Assert.IsTrue(surface.IsOutsideWithSideDepth(new(0, 1, 3.2), .1));
        Assert.IsTrue(surface.IsOutsideWithSideDepth(new(0, 1, -4.2), .1));

        var position = new Point3D(.4, 1.15, .55);
        var launch = new ThrowingGameTrialLaunch(position, position, new(0, 0, -3), .1);
        var simulation = Simulation(surface);
        var forecast = simulation.Predict(launch);
        Assert.IsNotNull(forecast?.FirstContact);
        Assert.IsTrue(simulation.TryFire(launch));
        for (var tick = 0; tick < 120 && simulation.Balls[0].FirstContact is null; tick++)
            simulation.Advance(1d / 120);
        Assert.AreEqual(forecast.FirstContact, simulation.Balls[0].FirstContact);
        Assert.IsTrue(simulation.Balls[0].Velocity.Z > 0);
    }

    private static ThrowingGameCalibrationTrialSurface MakeSurface(bool withSilhouette = false)
    {
        var middle = new byte[80];
        if (withSilhouette)
            for (var y = 2; y <= 4; y++) middle[y * 10 + 5] = 1;
        var data = new ThrowingGameSideCollisionData(10, 8, new byte[80], middle, new byte[80],
            new(.3, .4, new(.1, .75, .9, .75)));
        return ThrowingGameCalibrationTrialSurface.Side(data, 10, 8,
            assembly: ThrowingGameSideSceneAssembly.Build(data, null, default));
    }

    private static ThrowingGameTrialSimulation Simulation(ThrowingGameCalibrationTrialSurface surface) =>
        new(new(), ThrowingGamePerspective.Side, surface.ContactWithSideDepth,
            outsideScene: surface.IsOutsideWithSideDepth, useSideDepth: true);
}
