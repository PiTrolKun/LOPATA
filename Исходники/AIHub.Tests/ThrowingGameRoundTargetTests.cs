using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameRoundTargetTests
{
    [TestMethod]
    public void SoftnessDropsFromTheCenterToZeroAtTheCircularRim()
    {
        var target = new ThrowingGameRoundTarget(new(2, 1, 3), new(1, 0, 0), 2, 80);

        Assert.AreEqual(.8, target.SoftnessAt(target.Center), 1e-10);
        Assert.AreEqual(.4, target.SoftnessAt(new(2, 1.5, 3)), 1e-10);
        Assert.AreEqual(.4, target.SoftnessAt(new(2, 1, 3.5)), 1e-10);
        Assert.AreEqual(0, target.SoftnessAt(new(2, 2, 3)), 1e-10);
        Assert.AreEqual(0, target.SoftnessAt(new(2, 2, 4)), 1e-10);
    }

    [TestMethod]
    public void BoardCatchesTheBladeOnTheFaceAndLeavesSpaceAtTheCorners()
    {
        var target = new ThrowingGameRoundTarget(new(0, 0, 0), new(0, 0, 1), 2, 100);
        var blade = ThrowingGameLauncherPrism.Parts.Single(part => part.Part == ThrowingGameProjectilePart.Blade);

        Assert.IsNotNull(Contact(0, 0, target.Thickness / 2));
        Assert.IsNotNull(Contact(.98, 0, 0));
        Assert.IsNull(Contact(.89, .89, 0));
        Assert.IsNull(Contact(0, 0, target.Thickness));

        ThrowingGameLauncherContact? Contact(double x, double y, double z)
        {
            var pose = Matrix3D.Identity;
            pose.Scale(new(.01, .01, .01));
            pose.Translate(new(x, y, z));
            var inverse = pose;
            inverse.Invert();
            return target.Hit(blade, pose, inverse);
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(25)]
    public void MissedThrowKeepsTheBoardAtTheAuthoredGoal(int force)
    {
        var (scene, animation) = MakeStand(wall: true);
        var shovel = new ThrowingGameProjectileSettings();
        var expected = force == 0 ? ThrowingGameLauncherResult.Short : ThrowingGameLauncherResult.Obstacle;
        var reference = ThrowingGameLauncherFlight.Find(scene, new([]), animation, new(force, 30), shovel, default);
        Assert.AreEqual(expected, reference.Result);
        var placed = ThrowingGameLauncherFlight.PlaceRoundTarget(scene, reference, shovel, scene.ShovelLength * 2, 90, default);
        Assert.IsNotNull(placed);
        Assert.AreEqual(scene.Target.X, placed.Target.Center.X);
        Assert.AreEqual(scene.Target.Z, placed.Target.Center.Z);
        Assert.AreEqual(scene.Target.Y + placed.Target.Radius + .002, placed.Target.Center.Y, 1e-10);
        Assert.IsTrue(placed.Trial.Speed <= reference.Speed);
        Assert.IsTrue(placed.ForceKgf <= force + 1e-10);
        Assert.AreEqual(reference.Boost, placed.Trial.Boost);
        Assert.AreEqual(expected, placed.Trial.Result);
    }

    [TestMethod]
    public void BoardDoesNotMoveWhenSearchingBelowAHighForceCap()
    {
        var (scene, animation) = MakeStand(wall: true);
        var shovel = new ThrowingGameProjectileSettings();
        const double cap = 95;
        var reference = ThrowingGameLauncherFlight.Find(scene, new([]), animation, new(cap, 30), shovel, default);
        var stop = ThrowingGameLauncherFlight.Find(scene, new([]), animation, new(0, 30), shovel, default);
        var diameter = scene.ShovelLength * 2;
        var atRest = ThrowingGameLauncherFlight.PlaceRoundTarget(scene, stop, shovel, diameter, 90, default);
        Assert.IsNotNull(atRest);
        var fullSpeed = ThrowingGameLauncherFlight.TestRoundTarget(scene, reference, shovel, atRest.Target, default);
        Assert.AreNotEqual(ThrowingGameLauncherResult.Hit, fullSpeed.Result);

        var placed = ThrowingGameLauncherFlight.PlaceRoundTarget(scene, reference, shovel, diameter, 90, default);
        Assert.IsNotNull(placed);
        Assert.AreEqual(atRest.Target.Center, placed.Target.Center);
        Assert.AreEqual(atRest.Target.Normal, placed.Target.Normal);
        Assert.IsFalse(placed.IsReferenceReplay);
        Assert.AreEqual(ThrowingGameLauncherResult.Hit, placed.Trial.Result);
        Assert.IsTrue(placed.ForceKgf > 0 && placed.ForceKgf < cap * .9);
        Assert.AreEqual(reference.Boost, placed.Trial.Boost);
        Assert.AreEqual(new ThrowingGameLauncherSettings(placed.ForceKgf).ReleaseSpeed(shovel.MassKg, reference.Boost),
            placed.Trial.Speed, 1e-10);
    }

    [TestMethod]
    public void ReachableBoardPreservesAnAlreadyCenteredReference()
    {
        var (scene, animation) = MakeStand(wall: false);
        var shovel = new ThrowingGameProjectileSettings();
        var plan = ThrowingGameLauncherFlight.Find(scene, new([]), animation, new(40, 30), shovel, default);
        const ThrowingGameLauncherPlayback mode = ThrowingGameLauncherPlayback.Combined;
        var release = animation.ReleaseTime(mode);
        var reference = plan with
        {
            Angle = 80,
            Samples = [new(0, animation.Sample(release, 80, mode, plan.Heading).ShovelPose)]
        };
        var placed = ThrowingGameLauncherFlight.PlaceRoundTarget(scene, reference, shovel, scene.ShovelLength * 2, 90, default);
        Assert.IsNotNull(placed);
        Assert.AreEqual(scene.Target.X, placed.Target.Center.X);
        Assert.AreEqual(scene.Target.Z, placed.Target.Center.Z);
        Assert.AreEqual(ThrowingGameLauncherResult.Hit, placed.Trial.Result);
        Assert.IsFalse(placed.IsReferenceReplay);
        Assert.IsTrue(placed.Trial.Speed <= reference.Speed);
        Assert.AreEqual(reference.Boost, placed.Trial.Boost);
        Assert.AreEqual(0, (reference.Samples[0].Pose.Transform(ThrowingGameLauncherAnimation.Grip)
            - placed.Trial.Samples[0].Pose.Transform(ThrowingGameLauncherAnimation.Grip)).Length, 1e-10);

        var checkedAgain = ThrowingGameLauncherFlight.PlaceRoundTarget(scene, placed.Trial, shovel, scene.ShovelLength * 2, 90, default);
        Assert.IsNotNull(checkedAgain);
        Assert.IsTrue(checkedAgain.IsReferenceReplay);
        Assert.AreEqual(placed.Trial.Angle, checkedAgain.Trial.Angle);
        Assert.AreEqual(ThrowingGameLauncherResult.Hit, checkedAgain.Trial.Result);
        CollectionAssert.AreEqual(placed.Trial.Samples, checkedAgain.Trial.Samples);
    }

    private static (ThrowingGameLauncherScene Scene, ThrowingGameLauncherAnimation Animation) MakeStand(bool wall)
    {
        const int size = 41;
        var heights = new float[size * size];
        for (var index = 0; index < heights.Length; index++)
            heights[index] = wall && index % size is >= 20 and <= 21 ? 3f : 0f;
        var mesh = ThrowingGameCollisionMesh.Build(size, size, heights, 8, 4, new(), default);
        var surface = ThrowingGameCalibrationTrialSurface.Top(mesh, metric: true);
        var layout = new ThrowingGameLayout(ShovelX: .2, ShovelY: .5, ShovelSize: .05, EnemyX: .75, EnemyY: .5);
        var movement = new ThrowingGameObjectZone(ThrowingGameZonePurpose.ShovelMovement, ThrowingGameZoneShape.Rectangle,
            [new(.1, .2), new(.40, .2), new(.40, .8), new(.1, .8)]);
        var scene = ThrowingGameLauncherScene.Create(surface, layout, new(), new([movement]), out var availability);
        Assert.AreEqual(ThrowingGameLauncherAvailability.Ready, availability);
        Assert.IsNotNull(scene);
        return (scene, new(scene.Run, scene.Forward, scene.FootAt, scene.PlaceFoot, modelScale: scene.ModelScale));
    }
}
