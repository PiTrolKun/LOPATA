using System.IO;
using AIHub.Models;
using AIHub.Services.LivingArcade;

namespace AIHub.Tests;

[TestClass]
public sealed class LivingArcadeWorldTests
{
    [TestMethod]
    public void RoadRequiresThreePlayerWidthsAndEnoughTimeToMoveBetweenOpenLanes()
    {
        var blocked = Level([
            Piece(0, .25, .42), Piece(0, .75, .42)
        ]);
        Assert.ThrowsExactly<InvalidDataException>(() => LivingArcadeLevelPolicy.Validate(blocked));

        var leftWall = new[] { Piece(0, .15, .22), Piece(0, .46, .40) };
        var rightWall = new[] { Piece(.4, .53, .38), Piece(.4, .84, .24) };
        Assert.ThrowsExactly<InvalidDataException>(() => LivingArcadeLevelPolicy.Validate(Level([..leftWall, ..rightWall])));
        var slowShift = Level([..leftWall, ..rightWall.Select(piece => piece with { At = 5.5 })]);
        Assert.ThrowsExactly<InvalidDataException>(() => LivingArcadeLevelPolicy.Validate(slowShift));
        LivingArcadeLevelPolicy.Validate(Level([..leftWall, ..rightWall.Select(piece => piece with { At = 7.8 })]));
    }

    [TestMethod]
    public void RepeatedRoadPiecesVaryWithinTheirKindAndKeepTheirAppearanceAcrossAttempts()
    {
        var level = Level([
            Piece(0, .28, .12, "cover"),
            Piece(.05, .72, .12, "spikes"),
            Piece(.10, .28, .12, "cover"),
            Piece(.15, .28, .12, "cover")
        ]) with { Seed = 57 };
        var first = new LivingArcadeSimulation(level, new());
        var retry = new LivingArcadeSimulation(level, new(), attempts: 2);
        Advance(first, .2);
        Advance(retry, .2);
        var covers = first.Snapshot.Road.Where(piece => piece.Kind == "cover").ToArray();
        Assert.AreEqual(3, covers.Select(piece => piece.Variant).Distinct().Count());
        CollectionAssert.AreEqual(first.Snapshot.Road.ToArray(), retry.Snapshot.Road.ToArray());
    }

    [TestMethod]
    public void EnemyDepthUsesPlayerTravelAndLeavesRoomForRealRetreat()
    {
        var hold = ObserveDepth("hold_distance");
        var retreat = ObserveDepth("retreat");
        var still = ObserveDepth("stationary");
        var close = ObserveDepth("close");

        Assert.AreEqual(.08, hold.Position, .008);
        Assert.AreEqual(0, hold.Travel, 1e-8);
        Assert.IsTrue(retreat.Travel < 0);
        Assert.IsTrue(still.Travel > 0);
        Assert.IsTrue(close.Travel > still.Travel + .06, $"Close {close.Travel}, stationary {still.Travel}");
    }

    [TestMethod]
    public void SpikesDamageAndLargeSpikesDefeatOnFirstContact()
    {
        var normal = new LivingArcadeSimulation(Level([Piece(0, .5, .15, "spikes")]), new());
        Advance(normal, 5.1);
        Assert.IsFalse(normal.Snapshot.IsDefeated);
        Assert.AreEqual(88d, normal.Snapshot.Health);

        var lethal = new LivingArcadeSimulation(Level([Piece(0, .5, .15, "lethal_spikes")]), new());
        Advance(lethal, 5.1);
        Assert.IsTrue(lethal.Snapshot.IsDefeated);
        Assert.AreEqual(0d, lethal.Snapshot.Health);
    }

    [TestMethod]
    public void CoverAbsorbsFireBeforeEnemyAndCreatesItsOwnExplosionWhenDestroyed()
    {
        var level = Level([Piece(0, .5, .16, "cover") with { Health = 4 }]);
        level.EnemyTypes[0].Health = 40;
        level.Waves[0].At = .6;
        level.Waves[0].X = .5;
        var simulation = new LivingArcadeSimulation(level, new());
        Advance(simulation, 1.0);
        var first = simulation.Snapshot;
        Assert.AreEqual(1, first.Road.Count);
        Assert.IsTrue(first.Road[0].HealthFraction < 1);
        Assert.AreEqual(first.Enemies[0].MaxHealth, first.Enemies[0].Health);

        var sawExplosion = false;
        for (var tick = 0; tick < 160; tick++)
        {
            simulation.Advance(1d / 60, default);
            sawExplosion |= simulation.Snapshot.Explosions.Count > 0;
        }
        Assert.IsTrue(sawExplosion);
        Assert.AreEqual(0, simulation.Snapshot.Road.Count);
        Assert.IsTrue(simulation.Snapshot.Enemies.Count == 0 || simulation.Snapshot.Enemies[0].Health < first.Enemies[0].Health);
    }

    [TestMethod]
    [DataRow("Bonus")]
    [DataRow("Impact")]
    [DataRow("Timer")]
    [DataRow("Contact")]
    public void CourierDropsBonusOrUsesEachOfTheThreeBombTriggers(string kind)
    {
        var level = Level([]);
        var trigger = Enum.Parse<LivingArcadeSimulation.CourierTrigger>(kind);
        var seed = Enumerable.Range(1, 200).First(candidate =>
            LivingArcadeSimulation.CourierBombMode((uint)candidate ^ unchecked(2u * 0x9E3779B9u)) == trigger);
        level.Seed = seed;
        level.EnemyTypes[0].Courier = true;
        level.EnemyTypes[0].Health = .25;
        level.Waves[0].At = 0;
        level.Waves[0].X = .5;
        var game = new LivingArcadeSimulation(level, new());
        var sawCourier = false;
        var sawBomb = false;
        var sawExplosion = false;
        var sawBonus = false;
        var explosionAgo = 0d;
        for (var tick = 0; tick < 600; tick++)
        {
            game.Advance(1d / 60, default);
            var view = game.Snapshot;
            sawCourier |= view.Enemies.Any(enemy => enemy.Courier);
            sawBomb |= view.Bombs.Count > 0;
            if (view.Explosions.Count > 0 && !sawExplosion) explosionAgo = view.Progress;
            sawExplosion |= view.Explosions.Count > 0;
            sawBonus |= view.Pickups.Any(pickup => pickup.Id.StartsWith("bonus_", StringComparison.Ordinal));
        }

        Assert.IsTrue(sawCourier);
        Assert.AreEqual(trigger == LivingArcadeSimulation.CourierTrigger.Bonus, sawBonus);
        Assert.AreEqual(trigger != LivingArcadeSimulation.CourierTrigger.Bonus, sawExplosion);
        Assert.AreEqual(trigger is LivingArcadeSimulation.CourierTrigger.Timer or LivingArcadeSimulation.CourierTrigger.Contact, sawBomb);
        if (trigger == LivingArcadeSimulation.CourierTrigger.Timer) Assert.IsTrue(explosionAgo > 1.05);
        if (trigger == LivingArcadeSimulation.CourierTrigger.Contact) Assert.IsTrue(game.Snapshot.Health < 100d);
    }

    [TestMethod]
    public void NearbyEnemyMovesBetweenCourierAndPlayer()
    {
        var level = Level([]);
        level.EnemyTypes.Add(level.EnemyTypes[0] with { Id = "carrier", Courier = true });
        level.Waves = [
            new() { At = 0, Count = 1, X = .57 },
            new() { At = 0, Count = 1, X = .68, EnemyId = "carrier" }
        ];
        var game = new LivingArcadeSimulation(level, new());
        Advance(game, .72);

        var enemies = game.Snapshot.Enemies;
        var escort = enemies.Single(enemy => !enemy.Courier);
        var courier = enemies.Single(enemy => enemy.Courier);
        Assert.IsTrue(escort.X is > .41 and < .55);
        Assert.IsTrue(escort.Y > courier.Y);
    }

    private static (double Position, double Travel) ObserveDepth(string motion)
    {
        var level = Level([]);
        level.EnemyTypes[0].Speed = .2;
        level.EnemyTypes[0].States[0].ForwardSpeed = 2;
        level.EnemyTypes[0].States[0].DepthMotion = motion;
        level.Waves[0].At = 0;
        var hero = new LivingArcadeHeroState();
        var profile = LivingArcadeKillability.CreateProfile(hero, level.Number);
        var plan = LivingArcadeKillability.CreateSpawnPlan(level.EnemyTypes[0], -.03, profile);
        var game = new LivingArcadeSimulation(level, hero);
        Advance(game, (plan.EntranceHoldSeconds + .70) / profile.TempoMultiplier);
        var position = game.Snapshot.Enemies.Single().Y;
        Advance(game, .23);
        return (position, game.Snapshot.Enemies.Single().Y - position);
    }

    private static LivingArcadeRoadPiece Piece(double at, double x, double width, string kind = "lethal_spikes") =>
        new() { At = at, X = x, Width = width, Depth = .02, Kind = kind };

    private static LivingArcadeLevel Level(List<LivingArcadeRoadPiece> road) => new()
    {
        Number = 2,
        Authored = true,
        DurationSeconds = 30,
        EnemyTypes = [new() { Health = 20 }],
        Waves = [new() { At = 28, Count = 1, X = .85 }],
        RoadPieces = road
    };

    private static void Advance(LivingArcadeSimulation simulation, double seconds)
    {
        for (var tick = 0; tick < (int)Math.Round(seconds * 60); tick++)
            simulation.Advance(1d / 60, default);
    }
}
