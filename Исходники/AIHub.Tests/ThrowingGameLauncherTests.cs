using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameLauncherTests
{
    [TestMethod]
    [DataRow(.25)]
    [DataRow(2.7)]
    [DataRow(12)]
    public void RunReleasesBeforeBrakingAndStopsWithinAvailableDistance(double distance)
    {
        var run = new ThrowingGameLauncherRun(distance);
        Assert.AreEqual((0d, 0d), run.Sample(0));
        Assert.IsTrue(run.ReleaseTime < run.StopTime);
        var atRelease = run.Sample(run.ReleaseTime);
        Assert.AreEqual(run.ReleaseDistance, atRelease.Distance, 1e-10);
        Assert.AreEqual(run.SpeedAtRelease, atRelease.Speed, 1e-10);
        Assert.IsTrue(atRelease.Speed > 0 && atRelease.Speed <= ThrowingGameLauncherRun.SpeedLimit);
        var braking = run.Sample((run.ReleaseTime + run.StopTime) / 2);
        Assert.IsTrue(braking.Distance > atRelease.Distance && braking.Distance < distance);
        Assert.IsTrue(braking.Speed > 0 && braking.Speed < atRelease.Speed);
        Assert.AreEqual((distance, 0d), run.Sample(run.StopTime));
        Assert.AreEqual((distance, 0d), run.Sample(run.StopTime + 1));
    }

    [TestMethod]
    public void BoostUsesReleaseSpeedAndZeroRunHasNoBoost()
    {
        var settings = new ThrowingGameLauncherSettings(25, 30);
        var idle = new ThrowingGameLauncherRun(0);
        Assert.AreEqual((0d, 0d), idle.Sample(1));
        Assert.AreEqual(0d, settings.BoostAt(idle.SpeedAtRelease));
        var shortRun = new ThrowingGameLauncherRun(.25);
        var shortBoost = settings.BoostAt(shortRun.SpeedAtRelease);
        Assert.IsTrue(shortBoost > 0 && shortBoost < 30);
        var longRun = new ThrowingGameLauncherRun(12);
        Assert.AreEqual(30d, settings.BoostAt(longRun.SpeedAtRelease));
        var standing = settings.ReleaseSpeed(5, 0);
        Assert.AreEqual(1.3 * standing, settings.ReleaseSpeed(5, 30), 1e-10);
        Assert.AreEqual(standing / 2, settings.ReleaseSpeed(10, 0), 1e-10);
    }

    [TestMethod]
    public void CombinedAnimationKeepsTheRunningStrideAndOpensTheGripAtRelease()
    {
        var run = new ThrowingGameLauncherRun(2.7);
        var animation = new ThrowingGameLauncherAnimation(run, new(0, 0, 1), distance => new(0, 0, distance));
        const ThrowingGameLauncherPlayback combined = ThrowingGameLauncherPlayback.Combined;
        var release = animation.ReleaseTime(combined);
        Assert.AreEqual(run.ReleaseTime, release, 1e-10);
        Assert.AreEqual(ThrowingGameLauncherAnimation.ShovelLength,
            .7 * ThrowingGameLauncherAnimation.Height, 1e-10);

        var running = animation.Sample(release - .15, 23, ThrowingGameLauncherPlayback.Run);
        var winding = animation.Sample(release - .15, 23, combined);
        Assert.AreEqual(running.LeftLeg, winding.LeftLeg);
        Assert.AreEqual(running.RightLeg, winding.RightLeg);
        Assert.AreNotEqual(running.RightArm.End, winding.RightArm.End);
        Assert.AreEqual(0d, winding.GripOpening);

        var released = animation.Sample(release, 23, combined);
        Assert.AreEqual(1d, released.GripOpening);
        Assert.AreEqual(0d, (released.ShovelPose.Transform(ThrowingGameLauncherAnimation.Grip)
            - released.RightArm.End).Length, 1e-10);
        Assert.AreEqual(run.ReleaseDistance, released.Footing.Z, 1e-10);
        var end = animation.Sample(animation.Duration(combined), 23, combined);
        Assert.AreEqual(run.Distance, end.Footing.Z, 1e-10);
        Assert.AreEqual(0d, end.GripOpening, 1e-10);

        var standingRelease = animation.ReleaseTime(ThrowingGameLauncherPlayback.Throw);
        var standing = animation.Sample(standingRelease, 23, ThrowingGameLauncherPlayback.Throw);
        Assert.AreEqual(new Point3D(), standing.Footing);
        Assert.AreEqual(1d, standing.GripOpening);
        Assert.IsTrue(double.IsPositiveInfinity(animation.ReleaseTime(ThrowingGameLauncherPlayback.Run)));
    }

    [TestMethod]
    public void SceneUsesCroppedAuthoredMarkersAndLevelsTheirTrueTerrainHeights()
    {
        var layout = new ThrowingGameLayout(ViewX: .2, ViewY: .1, ViewWidth: .6, ViewHeight: .8,
            ShovelX: .38, ShovelY: .5, EnemyX: .62, EnemyY: .5);
        var gravity = new ThrowingGameGravityOrientation(8, -11);
        var calibration = new ThrowingGameCalibrationPose(FootU: .91, FootV: .85, Gravity: gravity);
        var surface = MakeSurface((_, _) => 2);
        var scene = ThrowingGameLauncherScene.Create(surface, layout, calibration, Rectangle(.1, .9), out var availability);

        Assert.AreEqual(ThrowingGameLauncherAvailability.Ready, availability);
        Assert.IsNotNull(scene);
        Assert.AreEqual(1d, scene.Scale);
        var start = new Point3D(-2, 2, 0);
        var target = new Point3D(2, 2, 0);
        Assert.AreEqual(0d, (scene.Source - start).Length, 1e-10);
        Assert.AreEqual(0d, (scene.Start - gravity.SceneToLevel.Transform(start)).Length, 1e-10);
        Assert.AreEqual(0d, (scene.Target - gravity.SceneToLevel.Transform(target)).Length, 1e-10);
        Assert.AreEqual(0d, (scene.WorldToScene.Transform(scene.Start) - start).Length, 1e-10);
    }

    [STATestMethod]
    public void Test2MetricStandUsesTheConfiguredObjectProportions()
    {
        const double spanX = 2.7898694609353507;
        const double spanZ = 3.6682240198064315;
        const double expectedLength = .1810970765030612;
        var layout = new ThrowingGameLayout(ViewX: .3438956197576885, ViewY: .24790307548928134,
            ViewWidth: .40447343895621446, ViewHeight: .5321528424976835,
            ShovelX: .6520037278657941, ShovelY: .6332246039142595, ShovelSize: .026271929824561228,
            EnemyX: .3958527493010278, EnemyY: .47232059645853);
        var surface = MakeSurface(spanX: spanX, spanZ: spanZ);
        var scene = ThrowingGameLauncherScene.Create(surface, layout, new(), Rectangle(.1, .9), out var availability);
        Assert.AreEqual(ThrowingGameLauncherAvailability.Ready, availability);
        Assert.IsNotNull(scene);
        Assert.AreEqual(1d, scene.Scale, 1e-10);
        Assert.AreEqual(expectedLength, scene.ShovelLength, 1e-10);
        Assert.AreEqual(expectedLength / .7, scene.ThrowerHeight, 1e-10);
        Assert.AreEqual(.905485382515306, scene.TargetHeight, 1e-10);

        var animation = new ThrowingGameLauncherAnimation(scene.Run, scene.Forward, scene.FootAt,
            scene.PlaceFoot, modelScale: scene.ModelScale);
        var rig = new ThrowingGameLauncherRig();
        rig.Update(animation.Sample(0, 0, ThrowingGameLauncherPlayback.Run), scene.ModelScale);
        var rigBounds = rig.Model.Bounds;
        Assert.AreEqual(scene.ThrowerHeight, rigBounds.Y + rigBounds.SizeY - scene.Start.Y, 1e-8);
        var release = animation.ReleaseTime(ThrowingGameLauncherPlayback.Combined);
        var frame = animation.Sample(release, 0, ThrowingGameLauncherPlayback.Combined);
        var tip = frame.ShovelPose.Transform(new Point3D());
        var renderedLength = ThrowingGameProjectileGeometry.Hulls.SelectMany(hull => hull.Vertices())
            .Max(vertex => (frame.ShovelPose.Transform(vertex) - tip).Length);
        Assert.AreEqual(scene.ShovelLength, renderedLength, 1e-10);
        Assert.AreEqual(0d, (frame.ShovelPose.Transform(ThrowingGameLauncherAnimation.Grip) - frame.RightArm.End).Length, 1e-10);

        var target = ThrowingGameLauncherViewport.CreateTarget(scene);
        var blade = ThrowingGameLauncherPrism.Parts.Single(part => part.Part == ThrowingGameProjectilePart.Blade);
        Assert.IsNotNull(Touch(.80));
        Assert.IsNull(Touch(.92));

        ThrowingGameLauncherContact? Touch(double height)
        {
            var pose = Matrix3D.Identity;
            pose.Scale(new(scene.ModelScale, scene.ModelScale, scene.ModelScale));
            pose.Translate((Vector3D)scene.Target + new Vector3D(0, height, 0));
            var inverse = pose;
            inverse.Invert();
            return target.Hit(blade, pose, inverse);
        }
    }

    [TestMethod]
    public void RelativeStandInfersANormalShovelLengthWhileKeepingLayoutProportions()
    {
        var surface = MakeSurface(metric: false);
        var small = new ThrowingGameLayout(ShovelX: .2, ShovelY: .5, EnemyX: .8, EnemyY: .5, ShovelSize: .04);
        var large = small with { ShovelSize = .08 };
        var zone = Rectangle(.1, .9);
        var a = ThrowingGameLauncherScene.Create(surface, small, new(), zone, out _);
        var b = ThrowingGameLauncherScene.Create(surface, large, new(), zone, out _);
        Assert.IsNotNull(a);
        Assert.IsNotNull(b);
        Assert.AreEqual(ThrowingGameLauncherAnimation.ShovelLength, a.ShovelLength, 1e-10);
        Assert.AreEqual(a.ShovelLength, b.ShovelLength, 1e-10);
        Assert.AreEqual(a.ShovelLength * 5, a.TargetHeight, 1e-10);
        Assert.AreEqual(2 * b.Scale, a.Scale, 1e-10);
        Assert.AreEqual(2 * (b.Target - b.Start).Length, (a.Target - a.Start).Length, 1e-10);
    }

    [TestMethod]
    public void RunStopsBeforeTheFirstConcaveBoundaryAndLeavesRoomForFooting()
    {
        var zone = new ThrowingGameObjectZone(ThrowingGameZonePurpose.ShovelMovement, ThrowingGameZoneShape.Polygon,
            [new(.1, .2), new(.9, .2), new(.9, .8), new(.65, .8), new(.65, .35), new(.45, .35), new(.45, .8), new(.1, .8)]);
        var layout = new ThrowingGameLayout(ShovelX: .2, ShovelY: .5, EnemyX: .8, EnemyY: .5);
        var scene = ThrowingGameLauncherScene.Create(MakeSurface(), layout, new(), new([zone]), out var availability);

        Assert.AreEqual(ThrowingGameLauncherAvailability.Ready, availability);
        Assert.IsNotNull(scene);
        var stop = scene.FootAt(scene.Run.Distance);
        // Along this path the first wall of the notch is at X = -.5, although the zone resumes farther along.
        Assert.IsTrue(scene.Run.Distance > 2 && scene.Run.Distance < 2.5);
        Assert.IsTrue(stop.X < -.5);
        Assert.AreEqual(0d, stop.Y, 1e-10);
    }

    [TestMethod]
    public void SceneRejectsUnsupportedTargetAndStartOutsideTheMovementZone()
    {
        var layout = new ThrowingGameLayout(ShovelX: .2, ShovelY: .5, EnemyX: .8, EnemyY: .5);
        var withHole = MakeSurface((x, z) => x is >= 15 and <= 17 && z is >= 9 and <= 11 ? float.NaN : 0);
        Assert.IsNull(ThrowingGameLauncherScene.Create(withHole, layout, new(), Rectangle(.1, .9), out var missing));
        Assert.AreEqual(ThrowingGameLauncherAvailability.NoSupport, missing);

        Assert.IsNull(ThrowingGameLauncherScene.Create(MakeSurface(), layout, new(), Rectangle(.3, .9), out var outside));
        Assert.AreEqual(ThrowingGameLauncherAvailability.StartOutside, outside);
    }

    [TestMethod]
    public void MaximumTrialStartsFromTheOpeningHandAndCanHitTheAuthoredTarget()
    {
        var scene = MakeFlightScene();
        var animation = new ThrowingGameLauncherAnimation(scene.Run, scene.Forward, scene.FootAt, scene.PlaceFoot,
            modelScale: scene.ModelScale);
        var settings = new ThrowingGameLauncherSettings(35, 18);
        var shovel = new ThrowingGameProjectileSettings { MassKg = 10.1, ContactDamage = 3 };
        var targetModel = Matrix3D.Identity;
        targetModel.Scale(new(.45, .9, .55));
        targetModel.Translate((Vector3D)scene.Target + new Vector3D(0, .9, 0));
        var result = ThrowingGameLauncherFlight.Find(scene, new([targetModel]), animation, settings, shovel, default);

        Assert.AreEqual(ThrowingGameLauncherResult.Hit, result.Result);
        Assert.IsNotNull(result.Contact);
        Assert.AreEqual(settings.BoostAt(scene.Run.SpeedAtRelease), result.Boost, 1e-10);
        Assert.AreEqual(settings.ReleaseSpeed(shovel.MassKg, result.Boost), result.Speed, 1e-10);
        Assert.AreEqual(0d, result.Closest);
        Assert.IsTrue(result.Range > 0 && result.Samples.Length > 2);
        Assert.AreEqual(0d, result.Samples[0].Time);
        Assert.AreEqual(result.Time, result.Samples[^1].Time, 1e-10);
        var release = animation.ReleaseTime(ThrowingGameLauncherPlayback.Combined);
        var hand = animation.Sample(release, result.Angle, ThrowingGameLauncherPlayback.Combined, result.Heading).RightArm.End;
        Assert.AreEqual(0d, (result.Samples[0].Pose.Transform(ThrowingGameLauncherAnimation.Grip) - hand).Length, 1e-10);
        var durability = result.Contact.Value.Part == ThrowingGameProjectilePart.Blade ? shovel.BladeDurability : shovel.HandleDurability;
        Assert.AreEqual(durability - shovel.ContactDamage, result.Remaining);
    }

    [TestMethod]
    public void MaximumTrialWithoutForceFallsShortOnTheSceneMesh()
    {
        var scene = MakeFlightScene();
        var animation = new ThrowingGameLauncherAnimation(scene.Run, scene.Forward, scene.FootAt, scene.PlaceFoot,
            modelScale: scene.ModelScale);
        var result = ThrowingGameLauncherFlight.Find(scene, new([]), animation, new(0, 30), new(), default);

        Assert.AreEqual(ThrowingGameLauncherResult.Short, result.Result);
        Assert.AreEqual(0d, result.Speed);
        Assert.IsNotNull(result.Contact);
        Assert.AreEqual(0d, result.Contact.Value.Point.Y, 1e-8);
        Assert.AreEqual(1d, result.Contact.Value.Normal.Y, 1e-8);
        Assert.IsTrue(result.Contact.Value.Point.X < scene.Target.X);
    }

    private static ThrowingGameLauncherScene MakeFlightScene()
    {
        var layout = new ThrowingGameLayout(ShovelX: .2, ShovelY: .5, EnemyX: .68, EnemyY: .5);
        var scene = ThrowingGameLauncherScene.Create(MakeSurface(), layout, new(), Rectangle(.12, .45), out var availability);
        Assert.AreEqual(ThrowingGameLauncherAvailability.Ready, availability);
        Assert.IsNotNull(scene);
        return scene;
    }

    private static ThrowingGameCalibrationTrialSurface MakeSurface(Func<int, int, float>? height = null,
        double spanX = 10, double spanZ = 6, bool metric = true)
    {
        const int size = 21;
        var heights = new float[size * size];
        if (height is not null)
            for (var index = 0; index < heights.Length; index++) heights[index] = height(index % size, index / size);
        var mesh = ThrowingGameCollisionMesh.Build(size, size, heights, spanX, spanZ, new(), default);
        return ThrowingGameCalibrationTrialSurface.Top(mesh, metric);
    }

    private static ThrowingGameObjectZones Rectangle(double left, double right) => new([
        new(ThrowingGameZonePurpose.ShovelMovement, ThrowingGameZoneShape.Rectangle,
            [new(left, .2), new(right, .2), new(right, .8), new(left, .8)])]);
}
