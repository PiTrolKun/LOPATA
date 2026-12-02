using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSideObjectPlacementTests
{
    [TestMethod]
    public void PlacementAcceptsImageEdgesAndRejectsOutOfBoundsCoordinates()
    {
        Assert.IsTrue(new ThrowingGameSideObjectPlacement(new(0, 1), new(1, 0)).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(Shovel: new(-.01, .5)).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(Enemy: new(.5, 1.01)).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(Shovel: new(.5, double.NaN)).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(Enemy: new(double.PositiveInfinity, .5)).IsValid);
    }

    [TestMethod]
    public void DepthOnlyPlacementAcceptsBothEndpointsAndRejectsInvalidFractions()
    {
        Assert.IsTrue(new ThrowingGameSideObjectPlacement(ShovelDepth: 1, EnemyDepth: -1).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(ShovelDepth: -1.01).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(EnemyDepth: 1.01).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(ShovelDepth: double.NaN).IsValid);
        Assert.IsFalse(new ThrowingGameSideObjectPlacement(EnemyDepth: double.PositiveInfinity).IsValid);
    }

    [TestMethod]
    public void DepthUsesTheCorrespondingGapOnEachSideOfTheMiddlePlane()
    {
        var data = new ThrowingGameSideCollisionData(1, 1, [0], [1], [0], new(2, 6));
        var scene = ThrowingGameSideSceneAssembly.Build(data, null, default);
        Assert.AreEqual(2d, scene.DepthInSceneWidths(1));
        Assert.AreEqual(.5, scene.DepthInSceneWidths(.25));
        Assert.AreEqual(0d, scene.DepthInSceneWidths(0));
        Assert.AreEqual(-1.5, scene.DepthInSceneWidths(-.25));
        Assert.AreEqual(-6d, scene.DepthInSceneWidths(-1));
    }

    [TestMethod]
    public void GroundBindingChangesOnlyVerticalPositionInsideTheFiniteSlope()
    {
        var ground = new ThrowingGameSideGround(.25, .5, .75, .75);
        Assert.AreEqual(new ThrowingGameImagePoint(.5, .625), ThrowingGameSideObjectPlacement.DropToGround(new(.5, 0), ground));
        Assert.AreEqual(new ThrowingGameImagePoint(.5, .625), ThrowingGameSideObjectPlacement.DropToGround(new(.5, 1), ground));
        Assert.AreEqual(new ThrowingGameImagePoint(.25, .5), ThrowingGameSideObjectPlacement.DropToGround(new(.25, 1), ground));
        Assert.AreEqual(new ThrowingGameImagePoint(.75, .75), ThrowingGameSideObjectPlacement.DropToGround(new(.75, 0), ground));
        var reversed = new ThrowingGameSideGround(ground.X2, ground.Y2, ground.X1, ground.Y1);
        Assert.AreEqual(new ThrowingGameImagePoint(.5, .625), ThrowingGameSideObjectPlacement.DropToGround(new(.5, 1), reversed));
        var beyond = new ThrowingGameImagePoint(.8, .25);
        Assert.AreEqual(beyond, ThrowingGameSideObjectPlacement.DropToGround(beyond, ground));
        Assert.AreEqual(beyond, ThrowingGameSideObjectPlacement.DropToGround(beyond, null));
    }
}
