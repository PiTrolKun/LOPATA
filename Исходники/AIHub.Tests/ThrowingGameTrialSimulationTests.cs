using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameTrialSimulationTests
{
    [TestMethod]
    public void DropBouncesAndSettlesOnTheFlatFloor()
    {
        const double radius = .04;
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, FlatFloor);
        Assert.IsTrue(trial.TryFire(new Point3D(.2, 0, .3), null, 1, 0, radius));
        var ball = trial.Balls.Single();
        Assert.AreEqual(new Vector3D(), ball.Velocity);
        Assert.AreEqual(1 + radius, ball.Position.Y, 1e-8);

        var bounced = false;
        for (var frame = 0; frame < 360 && trial.IsActive; frame++)
        {
            trial.Advance(1d / 120);
            bounced |= ball.HasContact && ball.Velocity.Y > .3;
        }

        Assert.IsTrue(bounced);
        Assert.IsTrue(ball.Resting);
        Assert.AreEqual(.2, ball.Position.X, 1e-8);
        Assert.AreEqual(radius, ball.Position.Y, 1e-8);
        Assert.AreEqual(.3, ball.Position.Z, 1e-8);
    }

    [TestMethod]
    public void ChangingCalibrationWakesASettledBallAndItRollsDownhill()
    {
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, FlatFloor);
        Assert.IsTrue(trial.TryFire(new Point3D(), null, .22, 0, .035));
        var ball = trial.Balls.Single();
        Advance(trial, 3);
        Assert.IsTrue(ball.Resting);

        var pose = new ThrowingGameCalibrationPose(RotationZ: 24);
        var up = ThrowingGameTrialSimulation.CalibratedUp(pose, ThrowingGamePerspective.Top);
        trial.UpdateCalibration(pose);
        Advance(trial, 1.5);

        Assert.IsTrue(ball.HasContact);
        Assert.IsFalse(ball.Resting);
        Assert.IsTrue(ball.Position.X * up.X < -.15);
        Assert.AreEqual(ball.Radius, ball.Position.Y, 1e-5);
    }

    [TestMethod]
    public void DropThroughAHoleEscapesWithoutContactAndKeepsItsRecord()
    {
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top,
            (center, radius) => Math.Abs(center.X) > .3 ? FlatFloor(center, radius) : null, escapeDistance: 6);
        Assert.IsTrue(trial.TryFire(new Point3D(), null, .5, 0, .04));

        Advance(trial, 2);

        var ball = trial.Balls.Single();
        Assert.IsFalse(ball.HasContact);
        Assert.IsTrue(ball.Escaped);
        Assert.IsTrue(ball.Position.Y < -6);
    }

    [TestMethod]
    public void SideViewAimsInTheCentralPlane()
    {
        var pose = new ThrowingGameCalibrationPose(RotationX: 26, RotationZ: -6);
        var trial = new ThrowingGameTrialSimulation(pose, ThrowingGamePerspective.Side, FlatFloor);
        Assert.IsTrue(trial.TryFire(new Point3D(), new Point3D(2, .1, 12), .3, 5, .04));
        var ball = trial.Balls.Single();
        Assert.AreEqual(5, ball.Velocity.Length, 1e-9);
        Assert.IsTrue(ball.Velocity.X > 0);
        Assert.AreEqual(0, ball.Velocity.Z, 1e-9);
        Advance(trial, .1);
        Assert.IsTrue(ball.Position.X > .3);
        Assert.AreEqual(0, ball.Position.Z, 1e-9);
    }

    [TestMethod]
    public void ANewShotHitsAndMovesTheBallFromThePreviousShot()
    {
        const double radius = .05;
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, FlatFloor);
        Assert.IsTrue(trial.TryFire(new Point3D(), null, .25, 0, radius));
        var settled = trial.Balls.Single();
        Advance(trial, 3);
        Assert.IsTrue(settled.Resting);

        Assert.IsTrue(trial.TryFire(new Point3D(-.8, 0, 0), new Point3D(1, radius, 0), 0, 4, radius));
        Advance(trial, .5);
        Assert.AreEqual(2, trial.Balls.Count);
        Assert.AreSame(settled, trial.Balls[0]);
        Assert.IsFalse(settled.Resting);
        Assert.IsTrue(settled.Position.X > .3);
        Assert.IsTrue(trial.Balls[1].Velocity.X < settled.Velocity.X);

        trial.Clear();
        Assert.AreEqual(0, trial.Balls.Count);
        Assert.IsFalse(trial.IsActive);
    }

    [TestMethod]
    public void BallLimitKeepsTheExistingBallsUntilClear()
    {
        var trial = new ThrowingGameTrialSimulation(new(), ThrowingGamePerspective.Top, FlatFloor);
        for (var index = 0; index < ThrowingGameTrialSimulation.MaximumBalls; index++)
            Assert.IsTrue(trial.TryFire(new Point3D(index, 0, 0), null, .5, 0, .05));
        var first = trial.Balls[0];
        Assert.IsFalse(trial.TryFire(new Point3D(), null, .5, 0, .05));
        Assert.AreEqual(ThrowingGameTrialSimulation.MaximumBalls, trial.Balls.Count);
        Assert.AreSame(first, trial.Balls[0]);
    }

    private static void Advance(ThrowingGameTrialSimulation trial, double seconds)
    {
        for (var frame = 0; frame < Math.Round(seconds * 120); frame++)
            trial.Advance(1d / 120);
    }

    private static ThrowingGameTrialContact? FlatFloor(Point3D center, double radius) =>
        center.Y < radius ? new ThrowingGameTrialContact(new Vector3D(0, 1, 0), radius - center.Y) : null;
}
