using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCannonTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BarrelMatchesTheWoodAndTheBladeClearsTheMuzzle(bool facesLeft)
    {
        var ground = new ThrowingGameSideGround(.1, .8, .9, .8);
        var masks = new ThrowingGameSideCollisionData(10, 8, new byte[80], new byte[80], new byte[80], new(.3, .4, ground));
        var assembly = ThrowingGameSideSceneAssembly.Build(masks, null, default);
        var scene = new ThrowingGameCannon(ThrowingGameCalibrationTrialSurface.Side(masks, 1, .8, assembly: assembly), ground, .24);
        var settings = new ThrowingGameCannonSettings(.5, FacesLeft: facesLeft);
        var axis = ThrowingGameCannon.Facing(settings, settings.Angle);
        var muzzle = new Point3D(.4, .3, -.2);
        var pose = scene.LoadedShovel(muzzle, axis);
        var wood = ThrowingGameProjectileGeometry.Hulls.Where(h => h.Part == ThrowingGameProjectilePart.Handle)
            .SelectMany(h => h.Vertices()).Select(FromMuzzle).ToArray();
        var metal = ThrowingGameProjectileGeometry.Blade.Vertices().Select(FromMuzzle).ToArray();

        Assert.AreEqual(scene.BarrelLength, wood.Max() - wood.Min(), 1e-10);
        Assert.IsTrue(wood.Min() >= -scene.BarrelLength - 1e-10 && wood.Min() < 0);
        Assert.AreEqual(0, metal.Min(), 1e-10);

        double FromMuzzle(Point3D point) => Vector3D.DotProduct(pose.Transform(point) - muzzle, axis);
    }

    [TestMethod]
    public void PreviewRecoilAndBarrelSettle()
    {
        Assert.AreEqual(0, ThrowingGameCannon.RecoilAt(0));
        Assert.AreEqual(1, ThrowingGameCannon.RecoilAt(.075));
        Assert.IsGreaterThan(0, ThrowingGameCannon.RecoilAt(.28));
        Assert.AreEqual(0, ThrowingGameCannon.RecoilAt(.50));
        Assert.AreEqual(35, ThrowingGameCannon.BarrelAngleAt(35, .08));
        Assert.AreEqual(0, ThrowingGameCannon.BarrelAngleAt(35, .55));
    }

    [TestMethod]
    [DataRow(false, .18)]
    [DataRow(true, -.18)]
    public void TargetTrialUsesAuthoredDepthAndRespectsThePowerLimit(bool facesLeft, double depth)
    {
        var ground = new ThrowingGameSideGround(.1, .8, .9, .8);
        var masks = new ThrowingGameSideCollisionData(20, 10, new byte[200], new byte[200], new byte[200], new(.3, .4, ground));
        var assembly = ThrowingGameSideSceneAssembly.Build(masks, null, default);
        var cannon = new ThrowingGameCannon(ThrowingGameCalibrationTrialSurface.Side(masks, 2, 1, assembly: assembly), ground, .24);
        var setup = new ThrowingGameCannonSettings(facesLeft ? .8 : .2, Angle: 0, Power: 80, FacesLeft: facesLeft);
        var anchor = new Point3D(facesLeft ? .10 : -.10, -.30, depth);
        var placed = cannon.AimAtTarget(setup, new(), anchor, .36, 80, default);

        Assert.AreEqual(anchor.X, placed.Target.Center.X, 1e-10);
        Assert.AreEqual(anchor.Z, placed.Target.Center.Z, 1e-10);
        Assert.AreEqual(Math.Sign(depth), Math.Sign(placed.Heading.Z));
        Assert.IsNotNull(placed.Flight.TargetContact);
        Assert.IsNull(placed.Flight.Contact);
        Assert.IsTrue(placed.Shot.Power <= setup.Power);
        Assert.AreEqual(setup with { Angle = placed.Shot.Angle, Power = placed.Shot.Power }, placed.Shot);
        var release = placed.Flight.Samples[0].Pose;
        var muzzle = release.Transform(ThrowingGameProjectileGeometry.Shaft.Vertices().First());
        Assert.AreEqual(Math.Sign(depth), Math.Sign(muzzle.Z));

        var underpowered = cannon.AimAtTarget(setup with { Power = 0 }, new(), anchor, .36, 80, default);
        Assert.AreEqual(placed.Target.Center, underpowered.Target.Center);
        Assert.IsNull(underpowered.Flight.TargetContact);
        Assert.AreEqual(0, underpowered.Shot.Power);
    }
}
