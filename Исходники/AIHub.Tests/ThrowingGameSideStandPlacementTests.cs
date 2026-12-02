using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSideStandPlacementTests
{
    [TestMethod]
    public void AuthoredSideMarkersStayAtTheirSavedCoordinatesAndKeepTheMuzzleClearance()
    {
        var surface = SideSurface(new(0, .75, 1, .75));
        var layout = new ThrowingGameLayout(ViewX: .1, ViewY: .2, ViewWidth: .2, ViewHeight: .4,
            ShovelX: .12, ShovelY: .3, EnemyX: .22, EnemyY: .4);
        var original = ThrowingGameDirectedShotMarkers.Read(surface, layout)!.Value;
        var placement = new ThrowingGameSideObjectPlacement(new(1, .25), new(.45, .35));
        var edited = ThrowingGameDirectedShotMarkers.Read(surface, layout, placement)!.Value;

        Assert.AreEqual(-2d, original.Floor.Y, 1e-10);
        Assert.AreEqual(edited.Start, placement.Shovel);
        Assert.AreEqual(edited.Target, placement.Enemy);
        Assert.AreEqual(new Point3D(5, 2, 0), edited.Floor);
        Assert.AreEqual(-.5, edited.Goal.X, 1e-10);
        Assert.AreEqual(1.2, edited.Goal.Y, 1e-10);

        var launch = edited.Launch(surface, .1, .5, new(), out var aim)!.Value;
        Assert.AreEqual(edited.Goal, aim);
        Assert.AreEqual(5d, launch.Center.X, 1e-10);
        Assert.AreEqual(2.225, launch.Center.Y, 1e-10);

        var oneEdited = ThrowingGameDirectedShotMarkers.Read(surface, layout, new(Enemy: placement.Enemy))!.Value;
        Assert.AreEqual(original.Start, oneEdited.Start);
        Assert.AreEqual(original.Floor, oneEdited.Floor);
        Assert.AreEqual(edited.Goal, oneEdited.Goal);
        Assert.AreEqual(original, ThrowingGameDirectedShotMarkers.Read(surface, layout));
    }

    [TestMethod]
    public void OpenFloorEdgesAllowFlightAboveThePitAndStopItBelowTheEndpoint()
    {
        var pit = SideSurface(new(.7, .625, .3, .5));
        Assert.IsFalse(pit.IsOutside(new(2.25, -.85, 0), .1));
        Assert.IsTrue(pit.IsOutside(new(2.25, -1.2, 0), .1));
        Assert.IsFalse(pit.IsOutside(new(-2.05, -.2, 0), .1));
        Assert.IsTrue(pit.IsOutside(new(-2.25, -.2, 0), .1));
        Assert.IsTrue(pit.IsOutside(new(0, -4.25, 0), .1));
        Assert.IsTrue(pit.IsOutside(new(5.25, 2, 0), .1));

        var launch = new ThrowingGameTrialLaunch(new(1.7, -.3, 0), new(1.7, -.3, 0), new(3, 0, 0), .1);
        var simulation = Simulation(pit);
        var forecast = simulation.Predict(launch);
        Assert.IsNotNull(forecast);
        Assert.IsTrue(forecast.Escaped);
        Assert.IsNull(forecast.FirstContact);
        Assert.IsTrue(forecast.Points.Any(point => point.X > 2.1));
        Assert.IsTrue(forecast.Points.All(point => !pit.IsOutside(point, launch.Radius)));
        Assert.IsTrue(simulation.TryFire(launch));
        Advance(simulation);
        Assert.IsTrue(simulation.Balls[0].Escaped);
        Assert.IsNull(simulation.Balls[0].FirstContact);
    }

    [TestMethod]
    public void ClosedFloorEdgesBounceInwardAndNeedASavedGroundSegment()
    {
        var ground = new ThrowingGameSideGround(.3, .5, .7, .625);
        var walls = SideSurface(ground, closeEdges: true);
        Assert.IsFalse(walls.HasSameGeometry(SideSurface(ground)));
        Assert.IsFalse(walls.IsOutside(new(2.25, -.85, 0), .1));
        Assert.IsTrue(walls.IsOutside(new(2.25, -1.2, 0), .1));

        var wall = walls.Contact(new(1.95, -.5, 0), .1);
        Assert.IsNotNull(wall);
        Assert.AreEqual(new Vector3D(-1, 0, 0), wall.Value.Normal);
        Assert.AreEqual(.05, wall.Value.Depth, 1e-9);

        var launch = new ThrowingGameTrialLaunch(new(1.7, -.3, 0), new(1.7, -.3, 0), new(3, 0, 0), .1);
        var simulation = Simulation(walls);
        var forecast = simulation.Predict(launch);
        Assert.IsNotNull(forecast);
        Assert.IsFalse(forecast.Escaped);
        Assert.IsNotNull(forecast.FirstContact);
        Assert.IsTrue(simulation.TryFire(launch));
        for (var tick = 0; tick < 120 && simulation.Balls[0].FirstContact is null; tick++)
            simulation.Advance(1d / 120);
        Assert.AreEqual(forecast.FirstContact, simulation.Balls[0].FirstContact);
        Assert.IsTrue(simulation.Balls[0].Velocity.X < 0);

        var noGround = SideSurface(null, closeEdges: true);
        Assert.IsNull(noGround.Contact(new(1.95, -.5, 0), .1));
        Assert.IsTrue(noGround.IsOutside(new(5.25, 2, 0), .1));
        var legacy = ThrowingGameCalibrationTrialSurface.Side(noGround.SideAssembly!.Data, 10, 8);
        Assert.IsFalse(legacy.IsOutside(new(5.25, 2, 0), .1));
    }

    private static ThrowingGameCalibrationTrialSurface SideSurface(ThrowingGameSideGround? ground, bool closeEdges = false)
    {
        var data = new ThrowingGameSideCollisionData(10, 8, new byte[80], new byte[80], new byte[80],
            new(Ground: ground, CloseFloorEdges: closeEdges));
        return ThrowingGameCalibrationTrialSurface.Side(data, 10, 8,
            assembly: ThrowingGameSideSceneAssembly.Build(data, null, default));
    }

    private static ThrowingGameTrialSimulation Simulation(ThrowingGameCalibrationTrialSurface surface) =>
        new(new(), ThrowingGamePerspective.Side, surface.Contact, outsideScene: surface.IsOutside);

    private static void Advance(ThrowingGameTrialSimulation simulation)
    {
        for (var tick = 0; tick < 240 && simulation.IsActive; tick++)
            simulation.Advance(1d / 120);
    }
}
