using System.Security.Cryptography;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameStandPhysicsTests
{
    [TestMethod]
    public void ProceduralTargetSoundMatchesApprovedControllerPreview()
    {
        var pcm = ThrowingGameTargetSound.Pcm;
        Assert.AreEqual(57330 * sizeof(short), pcm.Length);
        Assert.AreEqual("d1725f8e298071e28bc48048c41421485f6767b7f0e5df2697c7daca48823bb6",
            Convert.ToHexStringLower(SHA256.HashData(pcm)));
    }

    [TestMethod]
    public void MovingPartPassesTheImpactToTheNextPartAndScoresOnce()
    {
        var scene = FlatStand();
        var target = Target();
        var shot = IncomingShot(scene);
        var parts = new[] { PlaceBox(scene, 0), PlaceBox(scene, .30) };

        var result = ThrowingGameStandPhysics.Run(scene, target, shot, new(), parts, 7, default);
        var replay = ThrowingGameStandPhysics.Run(scene, target, shot, new(), parts, 7, default);

        Assert.AreEqual(ThrowingGameStandHit.Chain, result.Hit);
        Assert.AreEqual(7, result.Points);
        Assert.AreEqual(0, result.FirstPart);
        Assert.AreEqual(1, result.LastPart);
        Assert.AreEqual(2, result.ParticipatingParts);
        Assert.IsTrue(result.TargetHitTime > result.Flight.Time);
        AssertTargetSoundTiming(result, 36);
        Assert.AreEqual(400, new ThrowingGamePlay(new()).Finish(result));
        Assert.AreEqual(ThrowingGameLauncherResult.Obstacle, result.Flight.Result);
        Assert.IsTrue(result.Flight.Time < shot.Time);
        Assert.AreEqual(result.Flight.Time, result.Frames[0].Time, 1e-10);
        Assert.IsTrue(result.Frames.Any(frame => frame.Parts[1].OffsetX > parts[1].Pose.OffsetX + .10));
        CollectionAssert.AreEqual(result.Frames.SelectMany(frame => frame.Parts).ToArray(),
            replay.Frames.SelectMany(frame => frame.Parts).ToArray());
    }

    [TestMethod]
    public void FixedPartStopsTheShovelWithoutScoring()
    {
        var scene = FlatStand();
        var shot = IncomingShot(scene);
        var parts = new[] { PlaceBox(scene, 0, fixedInPlace: true), PlaceBox(scene, .30) };

        var result = ThrowingGameStandPhysics.Run(scene, Target(), shot, new(), parts, 7, default);

        Assert.AreEqual(ThrowingGameStandHit.None, result.Hit);
        Assert.AreEqual(0, result.Points);
        Assert.AreEqual(0, result.FirstPart);
        Assert.AreEqual(0, result.Frames.Length);
        Assert.IsTrue(result.Flight.Time < shot.Time);
        var played = false;
        Assert.IsFalse(ThrowingGameTargetSound.TryTakeCue(result, 20, ref played));
    }

    [TestMethod]
    public void APartOutsideTheFlightLeavesDirectHitsIntact()
    {
        var scene = FlatStand();
        var shot = IncomingShot(scene);
        var parts = new[] { PlaceBox(scene, 0, z: .30) };

        var result = ThrowingGameStandPhysics.Run(scene, Target(), shot, new(), parts, 7, default);

        Assert.AreEqual(ThrowingGameStandHit.Direct, result.Hit);
        Assert.AreEqual(7, result.Points);
        Assert.AreSame(shot, result.Flight);
        Assert.IsNull(result.FirstPart);
        Assert.AreEqual(10, new ThrowingGamePlay(new()).Finish(result));
        AssertTargetSoundTiming(result, 25);
    }

    [TestMethod]
    public void SideChainTransfersImpactAtTheSameDepthAndMissesAtAnotherDepth()
    {
        var floor = new ThrowingGameSideGround(.1, .5, .9, .5);
        var masks = new ThrowingGameSideCollisionData(20, 10, new byte[200], new byte[200], new byte[200], new(.3, .4, floor));
        var assembly = ThrowingGameSideSceneAssembly.Build(masks, null, default) with
        {
            ForegroundDistance = .125,
            BackgroundDistance = .125
        };
        var surface = ThrowingGameCalibrationTrialSurface.Side(masks, 8, 4, metric: true, assembly);
        var scene = new ThrowingGameCannon(surface, floor, .20);
        var target = new ThrowingGameRoundTarget(new(.58, .16, .40), new(-1, 0, 0), .32, 90);
        var shot = IncomingShot(scene.ModelScale, .40);
        var parts = new[] { PlaceBox(0, .7), PlaceBox(.30, .7) };

        var chain = ThrowingGameStandPhysics.RunSide(scene, target, shot, new(), parts, 7, default);
        Assert.AreEqual(ThrowingGameStandHit.Chain, chain.Hit);
        Assert.AreEqual(7, chain.Points);
        Assert.AreEqual(1, chain.LastPart);
        Assert.AreEqual(2, chain.ParticipatingParts);
        Assert.AreEqual(400, new ThrowingGamePlay(new()).Finish(chain));
        AssertTargetSoundTiming(chain, 200);
        var offAxis = ThrowingGameStandPhysics.RunSide(scene, target, shot, new(),
            [PlaceBox(0, .15), PlaceBox(.30, .15)], 7, default);
        Assert.AreEqual(ThrowingGameStandHit.Direct, offAxis.Hit);
        Assert.IsNull(offAxis.FirstPart);

        ThrowingGameStandInstance PlaceBox(double x, double v)
        {
            var part = new ThrowingGamePart(Guid.NewGuid(), "Брусок", .6, 0,
                [new(SizeX: .24, SizeY: .23, SizeZ: .28)]);
            var placement = new ThrowingGameStandPart(Guid.NewGuid(), part.Id, .5 + x / surface.SpanX, v);
            return ThrowingGameStandPhysics.TryPlaceSide(scene, placement, part)!;
        }
    }

    [TestMethod]
    public void PlayScoresLateHitsAndRetainsDamageBetweenAttempts()
    {
        var shovel = new ThrowingGameProjectileSettings { BladeDurability = 1 };
        var game = new ThrowingGamePlay(shovel);
        var shot = IncomingShot(FlatStand()) with
        {
            Contact = new ThrowingGameLauncherContact(new(), new(0, 1, 0), ThrowingGameProjectilePart.Blade, true),
            Remaining = 0,
            Time = 6.01
        };
        var trial = new ThrowingGameStandTrial(shot, [], ThrowingGameStandHit.Chain, 0, 0, 0, null)
        {
            ParticipatingParts = 1, TargetHitTime = 6.25
        };
        Assert.AreEqual(0, game.Finish(trial with { Flight = shot with { Contact = null }, Hit = ThrowingGameStandHit.None, TargetHitTime = null }));
        Assert.IsFalse(game.Broken);
        Assert.AreEqual(100, game.Finish(trial));
        Assert.AreEqual(100L, game.Score);
        Assert.IsTrue(game.Broken);
        Assert.AreEqual(shovel.HandleDurability, game.Shovel.HandleDurability);
        Assert.AreEqual(42d, new ThrowingGameAim(50, 0, 53).ScaleEffort(42), 1e-10);
        Assert.IsTrue(new ThrowingGameAim(50, 0, 100).ScaleEffort(60) > 100);
    }

    [TestMethod]
    public void PlayReproducesTheReferenceAtFiftyThreePercentAndUsesTheChosenDirection()
    {
        var scene = FlatStand();
        var shovel = new ThrowingGameProjectileSettings();
        var animation = new ThrowingGameLauncherAnimation(scene.Run, scene.Forward, scene.FootAt,
            scene.PlaceFoot, modelScale: scene.ModelScale);
        var field = ThrowingGamePlayField.Top(scene, animation, shovel, new(100), new(), null, []);
        var reference = field.Prepare(default);

        Assert.IsTrue(reference.Hit);
        var hit = field.Fire(reference, new(reference.Elevation, 0, 53), shovel, default);
        Assert.AreEqual(10, new ThrowingGamePlay(shovel).Finish(hit));
        var miss = field.Fire(reference, new(reference.Elevation, 35, 53), shovel, default);
        Assert.AreEqual(0, new ThrowingGamePlay(shovel).Finish(miss));
        Assert.AreNotEqual(hit.Flight.Heading, miss.Flight.Heading);
    }

    private static void AssertTargetSoundTiming(ThrowingGameStandTrial trial, int speedPercent)
    {
        const double release = .8;
        var contact = trial.TargetHitTime ?? throw new AssertFailedException("Expected a target contact.");
        var (timeline, resultTime) = ThrowingGamePlay.ReplayTiming(release, trial.Flight.Time, contact, speedPercent);
        var hitTime = timeline.LandingTime + contact - trial.Flight.Time;

        var played = false;
        Assert.IsFalse(ThrowingGameTargetSound.TryTakeCue(trial, timeline.SampleTime(release) - release, ref played));
        Assert.IsFalse(ThrowingGameTargetSound.TryTakeCue(trial, timeline.SampleTime(hitTime - .001) - release, ref played));
        Assert.IsTrue(ThrowingGameTargetSound.TryTakeCue(trial, timeline.SampleTime(hitTime) - release, ref played));
        Assert.IsFalse(ThrowingGameTargetSound.TryTakeCue(trial, timeline.SampleTime(resultTime) - release, ref played));

        played = false;
        Assert.IsTrue(ThrowingGameTargetSound.TryTakeCue(trial, timeline.SampleTime(resultTime) - release, ref played));
        Assert.IsFalse(ThrowingGameTargetSound.TryTakeCue(trial, timeline.SampleTime(resultTime) - release, ref played));
    }

    private static ThrowingGameRoundTarget Target() => new(new(.58, .16, 0), new(-1, 0, 0), .32, 90);

    private static ThrowingGameStandInstance PlaceBox(ThrowingGameLauncherScene scene, double x,
        bool fixedInPlace = false, double z = 0)
    {
        var part = new ThrowingGamePart(Guid.NewGuid(), "Брусок", .6, 0,
            [new(SizeX: .24, SizeY: .23, SizeZ: .28)]);
        var placement = new ThrowingGameStandPart(Guid.NewGuid(), part.Id,
            .5 + x / scene.Mesh.SpanX, .5 + z / scene.Mesh.SpanZ, Fixed: fixedInPlace);
        var instance = ThrowingGameStandPhysics.TryPlace(scene, placement, part);
        Assert.IsNotNull(instance);
        return instance;
    }

    private static ThrowingGameLauncherTrial IncomingShot(ThrowingGameLauncherScene scene) => IncomingShot(scene.ModelScale, 0);

    private static ThrowingGameLauncherTrial IncomingShot(double modelScale, double z)
    {
        const double duration = .32;
        const int steps = 80;
        const double start = -.55;
        const double end = .58;
        var samples = new ThrowingGameLauncherSample[steps + 1];
        for (var index = 0; index <= steps; index++)
        {
            var fraction = index / (double)steps;
            var pose = Matrix3D.Identity;
            pose.Scale(new(modelScale, modelScale, modelScale));
            pose.Rotate(new Quaternion(new Vector3D(0, 0, 1), 90));
            pose.Translate(new(start + (end - start) * fraction, .115, z));
            samples[index] = new(duration * fraction, pose);
        }
        return new(0, new(1, 0, 0), 0, (end - start) / duration, end - start, 0, duration,
            ThrowingGameLauncherResult.Hit, null, 99, .9, samples);
    }

    private static ThrowingGameLauncherScene FlatStand()
    {
        const int size = 41;
        var mesh = ThrowingGameCollisionMesh.Build(size, size, new float[size * size], 8, 4, new(), default);
        var surface = ThrowingGameCalibrationTrialSurface.Top(mesh, metric: true);
        var layout = new ThrowingGameLayout(ShovelX: .2, ShovelY: .5, ShovelSize: .05, EnemyX: .75, EnemyY: .5);
        var movement = new ThrowingGameObjectZone(ThrowingGameZonePurpose.ShovelMovement, ThrowingGameZoneShape.Rectangle,
            [new(.1, .2), new(.40, .2), new(.40, .8), new(.1, .8)]);
        var scene = ThrowingGameLauncherScene.Create(surface, layout, new(), new([movement]), out var availability);
        Assert.AreEqual(ThrowingGameLauncherAvailability.Ready, availability);
        Assert.IsNotNull(scene);
        return scene;
    }
}
