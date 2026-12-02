using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameTrialForecastTests
{
    [TestMethod]
    public void LowAndHighArcsEndAtTheirActualFirstContact()
    {
        const double radius = .035;
        var floor = new Point3D();
        var center = new Point3D(0, .2, 0);
        var direct = new ThrowingGameTrialLaunch(floor, center, new Vector3D(5, 0, 0), radius);
        var upward = direct with { Velocity = new Vector3D(5, 3, 0) };
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, FloorAndBarrier);
        var low = trial.Predict(direct)!;
        var high = trial.Predict(upward)!;

        Assert.AreEqual(0, trial.Balls.Count);
        Assert.AreEqual(center, low.Points[0]);
        Assert.AreEqual(center, high.Points[0]);
        Assert.AreEqual(.7 - radius, low.FirstContact!.Value.X, 1e-9);
        Assert.IsTrue(high.FirstContact!.Value.X > 1);
        Assert.AreEqual(radius, high.FirstContact.Value.Y, 1e-9);
        Assert.AreEqual(low.FirstContact.Value, low.Points[^1]);
        Assert.AreEqual(high.FirstContact.Value, high.Points[^1]);
        Assert.AreEqual(low.FirstContact.Value, FireToFirstContact(trial, direct));
        trial.Clear();
        Assert.AreEqual(high.FirstContact.Value, FireToFirstContact(trial, upward));
    }

    [TestMethod]
    public void ForecastIncludesPreviouslyFiredBallWithoutMovingIt()
    {
        const double radius = .1;
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, FlatFloor);
        Assert.IsTrue(trial.TryFire(new Point3D(), null, .2, 0, radius));
        var settled = trial.Balls.Single();
        for (var tick = 0; tick < 360 && trial.IsActive; tick++) trial.Advance(1d / 120);
        Assert.IsTrue(settled.Resting);

        var launch = new ThrowingGameTrialLaunch(new(), new Point3D(0, .6, 0), new(), radius);
        var previousPosition = settled.Position;
        var previousVelocity = settled.Velocity;
        var predicted = trial.Predict(launch)!;

        Assert.AreEqual(1, trial.Balls.Count);
        Assert.AreEqual(previousPosition, settled.Position);
        Assert.AreEqual(previousVelocity, settled.Velocity);
        Assert.IsTrue(settled.Resting);
        var firstContact = predicted.FirstContact!.Value;
        Assert.IsTrue(firstContact.Y is > .28 and <= .3 + 1e-9);
        Assert.AreEqual(firstContact, FireToFirstContact(trial, launch));
    }

    [TestMethod]
    public void ForecastThroughEmptySpaceEndsAtEscape()
    {
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, (_, _) => null, escapeDistance: 2);
        var launch = new ThrowingGameTrialLaunch(new(), new Point3D(0, .1, 0), new Vector3D(1, 0, 0), .05);
        var predicted = trial.Predict(launch)!;

        Assert.IsTrue(predicted.Escaped);
        Assert.IsNull(predicted.FirstContact);
        Assert.IsTrue(predicted.Points[^1].Y < -2);
        Assert.AreEqual(0, trial.Balls.Count);
    }

    [TestMethod]
    public void TopFlightEndsAtTheSceneEdgeEvenIfTiltedGravityWouldBringItBack()
    {
        var surface = FlatScene();
        var tilt = new ThrowingGameGravityOrientation(Roll: 30);
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, surface.Contact,
            gravityOrientation: tilt, outsideScene: surface.IsOutside);
        var launch = new ThrowingGameTrialLaunch(new(1.9, 0, 0), new(1.9, 1, 0), new(1.8, 0, 0), .05);
        var forecast = trial.Predict(launch)!;
        Assert.IsTrue(forecast.Escaped);
        Assert.IsNull(forecast.FirstContact);
        Assert.IsTrue(forecast.Points.All(point => !surface.IsOutside(point, launch.Radius)));
        Assert.IsTrue(forecast.Points[^1].X > 2);

        Assert.IsTrue(trial.TryFire(launch));
        var live = trial.Balls.Single();
        var lastInside = live.Position;
        for (var tick = 0; tick < 120 && live.IsActive; tick++)
        {
            lastInside = live.Position;
            trial.Advance(1d / 120);
        }
        Assert.IsTrue(live.Escaped);
        Assert.AreEqual(lastInside, forecast.Points[^1]);
        Assert.IsTrue(surface.IsOutside(live.Position, live.Radius));
        var stopped = live.Position;
        for (var tick = 0; tick < 120; tick++) trial.Advance(1d / 120);
        Assert.AreEqual(stopped, live.Position);
        Assert.IsNull(live.FirstContact);
    }

    [TestMethod]
    public void TopFlightThroughMissingTerrainEndsBelowTheSceneAndAllowsHeightAboveIt()
    {
        var surface = FlatScene();
        const double radius = .05;
        Assert.IsFalse(surface.IsOutside(new Point3D(0, 30, 0), radius));
        Assert.IsFalse(surface.IsOutside(new Point3D(0, -radius, 0), radius));
        Assert.IsTrue(surface.IsOutside(new Point3D(0, -radius - .001, 0), radius));
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, (_, _) => null,
            outsideScene: surface.IsOutside);
        var forecast = trial.Predict(new(new(), new(0, 1, 0), new(), radius))!;
        Assert.IsTrue(forecast.Escaped);
        Assert.IsNull(forecast.FirstContact);
        Assert.IsTrue(forecast.Points[^1].Y >= -radius);
        Assert.IsTrue(forecast.Points[^1].Y < .01);
    }

    private static ThrowingGameCalibrationTrialSurface FlatScene() =>
        ThrowingGameCalibrationTrialSurface.Top(ThrowingGameCollisionMesh.Build(2, 2, [0f, 0f, 0f, 0f],
            4, 4, new(), CancellationToken.None));

    private static Point3D FireToFirstContact(ThrowingGameTrialSimulation trial, ThrowingGameTrialLaunch launch)
    {
        Assert.IsTrue(trial.TryFire(launch));
        var ball = trial.Balls[^1];
        for (var tick = 0; tick < 2400 && ball.IsActive && ball.FirstContact is null; tick++) trial.Advance(1d / 120);
        return ball.FirstContact!.Value;
    }

    private static ThrowingGameTrialContact? FloorAndBarrier(Point3D center, double radius)
    {
        if (center.X + radius > .7 && center.X < 1 && center.Y - radius < .4)
            return new(new Vector3D(-1, 0, 0), center.X + radius - .7);
        return FlatFloor(center, radius);
    }

    private static ThrowingGameTrialContact? FlatFloor(Point3D center, double radius) =>
        center.Y < radius ? new(new Vector3D(0, 1, 0), radius - center.Y) : null;
}
