using System.Collections;
using System.Reflection;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.LivingArcade;

namespace AIHub.Tests;

[TestClass]
public sealed class LivingArcadeFriendlyFireTests
{
    [TestMethod]
    public void EnemyShotPassesItsOwnerAndStopsAtTheNearestFriendlyTarget()
    {
        var battlefield = World();
        var rear = Enemy(battlefield, "rear", .5, .76);
        var shooter = Enemy(battlefield, "shooter", .5, .42);
        var front = Enemy(battlefield, "front", .5, .64);
        Fire(battlefield, shooter);
        Collide(battlefield);

        Assert.AreEqual(12d, Health(front));
        Assert.AreEqual(20d, Health(rear));
        Assert.AreEqual(20d, Health(shooter));
        Assert.AreEqual(100d, battlefield.Snapshot.Health);
    }

    [TestMethod]
    [DataRow(.54, 20d, 4d)]
    [DataRow(.80, 12d, 12d)]
    public void CoverBlocksHostileShotOnlyWhenItIsBeforeTheTarget(double coverY, double targetHealth, double coverHealth)
    {
        var battlefield = World();
        var shooter = Enemy(battlefield, "shooter", .5, .25);
        var target = Enemy(battlefield, "target", .5, .65);
        var cover = Cover(battlefield, coverY);
        Fire(battlefield, shooter);
        Collide(battlefield);

        Assert.AreEqual(targetHealth, Health(target));
        Assert.AreEqual(coverHealth, Health(cover));
    }

    [TestMethod]
    [DataRow(0d, 12d, 1)]
    [DataRow(180d, 20d, 0)]
    public void RotatingShieldAppliesTheActualIncomingDirectionAndCanAbsorbARocket(double opening, double damageHealth, int blasts)
    {
        var battlefield = World();
        var shooter = Enemy(battlefield, "shooter", .5, .25);
        var target = Enemy(battlefield, "shield", .5, .66);
        Set(target, "ShieldMode", "rotating");
        Set(target, "WeakSpotAngle", opening);
        Set(target, "WeakSpotWidth", 40d);
        Fire(battlefield, shooter, blast: .06);
        Collide(battlefield);

        Assert.AreEqual(damageHealth, Health(target));
        Assert.AreEqual(blasts, battlefield.Snapshot.Explosions.Count);
    }

    [TestMethod]
    public void GeneratedPiercingShotHitsTwoEnemiesFromFrontToBackAndLosesPower()
    {
        var battlefield = World();
        var rear = Enemy(battlefield, "rear", .5, .75);
        var front = Enemy(battlefield, "front", .5, .63);
        var shooter = Enemy(battlefield, "shooter", .5, .25);
        var weapon = new LivingArcadeGeneratedWeapon("Осколок", "Shard", 8, .8, 1, 0, 1.2, 1, 0, "#006CDA",
            "0,-3 1,0 -1,0", new(450, 160, .09, .3));
        ((LivingArcadeEnemyDefinition)Field(shooter, "Definition")!).Weapon = weapon;
        Invoke(battlefield, "TryShootGeneratedEnemy", shooter, 0d, 1d, 0d);
        var shot = Shots(battlefield)[0]!;
        Set(shot, "Y", .92);
        Collide(battlefield);

        Assert.AreEqual(12d, Health(front));
        Assert.AreEqual(13.6, Health(rear), 1e-8);
        Assert.AreEqual(100d, battlefield.Snapshot.Health);
        Assert.AreEqual(true, Field(shot, "Spent"));
    }

    [TestMethod]
    public void RocketSplashHarmsNearbyAlliesButSparesItsOwnerAndTargetsBehindCover()
    {
        var battlefield = World();
        var shooter = Enemy(battlefield, "shooter", .5, .59);
        var direct = Enemy(battlefield, "direct", .5, .65);
        var adjacent = Enemy(battlefield, "adjacent", .555, .65);
        var sheltered = Enemy(battlefield, "sheltered", .5, .70);
        Cover(battlefield, .68);
        Fire(battlefield, shooter, blast: .07);
        Collide(battlefield);

        Assert.AreEqual(12d, Health(direct));
        Assert.AreEqual(14.8, Health(adjacent), 1e-8);
        Assert.AreEqual(20d, Health(sheltered));
        Assert.AreEqual(20d, Health(shooter));
        Assert.AreEqual(1, battlefield.Snapshot.Explosions.Count);
    }

    [TestMethod]
    [DataRow(false, 92d)]
    [DataRow(true, 100d)]
    public void RocketStillHasAProximityTriggerForThePlayerButCoverCanBlockIt(bool sheltered, double expectedHealth)
    {
        var battlefield = World();
        var shooter = Enemy(battlefield, "shooter", .58, .25);
        if (sheltered) Cover(battlefield, .837);
        Fire(battlefield, shooter, blast: .07, x: .58);
        Collide(battlefield);

        Assert.AreEqual(expectedHealth, battlefield.Snapshot.Health);
        Assert.AreEqual(1, battlefield.Snapshot.Explosions.Count);
    }

    [TestMethod]
    public void FriendlyKillsFinishBossDropCourierCargoAndSplitEnemiesWithoutGrantingExperience()
    {
        var battlefield = World();
        var shooter = Enemy(battlefield, "shooter", .5, .25);
        var courier = Enemy(battlefield, "courier", .5, .60, health: 1);
        Set(courier, "IsCourier", true);
        Set(courier, "CourierSeed", Enumerable.Range(1, 100).Select(seed => (uint)seed).First(seed =>
            LivingArcadeSimulation.CourierBombMode(seed) == LivingArcadeSimulation.CourierTrigger.Bonus));
        var definition = (LivingArcadeEnemyDefinition)Field(courier, "Definition")!;
        definition.DeathSpawnId = "child";
        definition.DeathSpawnCount = 1;
        var boss = Enemy(battlefield, "boss", .5, .74, health: 1);
        Set(boss, "IsBoss", true);
        Fire(battlefield, shooter, pierces: 1);
        Collide(battlefield);

        Assert.IsTrue(battlefield.Snapshot.BossDefeated);
        Assert.AreEqual(0L, battlefield.ResultHero.TotalKills);
        Assert.IsTrue(battlefield.Snapshot.Enemies.Any(enemy => enemy.Id.StartsWith("child-", StringComparison.Ordinal)));
        Assert.IsFalse(battlefield.Snapshot.Enemies.Any(enemy => enemy.Courier || enemy.IsBoss));
        Assert.AreEqual(1, battlefield.Snapshot.Pickups.Count);
    }

    [TestMethod]
    public void EveryHundredthEnemyHitUsesOneCounterForShooterBossContactAndBlast()
    {
        var battlefield = World(LivingArcadeLevel.LimitedEnemyDamageHitInterval);
        var shooter = Enemy(battlefield, "shooter", .25, .25);
        var boss = Enemy(battlefield, "boss", .75, .25);
        Set(boss, "IsBoss", true);

        Set(battlefield, "_powerup", "shield");
        Fire(battlefield, boss);
        Collide(battlefield);
        Set(battlefield, "_powerup", "");
        for (var hit = 0; hit < 97; hit++)
        {
            Fire(battlefield, hit % 2 == 0 ? shooter : boss);
            Collide(battlefield);
        }
        Enemy(battlefield, "contact", .5, .86);
        Collide(battlefield);
        Invoke(battlefield, "DetonateCourierBomb", .5, .86);
        Assert.AreEqual(100d, battlefield.Snapshot.Health);

        Fire(battlefield, boss);
        Collide(battlefield);
        Assert.AreEqual(92d, battlefield.Snapshot.Health);

        Fire(battlefield, shooter);
        Collide(battlefield);
        Set(battlefield, "_hurtGrace", 0d);
        for (var hit = 0; hit < 99; hit++)
        {
            Fire(battlefield, shooter);
            Collide(battlefield);
        }
        Assert.AreEqual(92d, battlefield.Snapshot.Health);

        Fire(battlefield, boss, blast: .07);
        var rocket = Shots(battlefield)[Shots(battlefield).Count - 1]!;
        var blast = New("ShotImpact", .5, .82, .5);
        Invoke(battlefield, "ExplodeHostileAt", rocket, blast, .5, null, null, false);
        Assert.AreEqual(86.8d, battlefield.Snapshot.Health, 1e-8);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OwnerlessMeteorAndChaoticHelperAvoidEnemyHitLimit(bool helper)
    {
        var battlefield = World(LivingArcadeLevel.LimitedEnemyDamageHitInterval);
        Fire(battlefield, owner: null);
        if (helper)
        {
            Set(Shots(battlefield)[0]!, "Hostile", false);
            Set(Shots(battlefield)[0]!, "CanHitPlayer", true);
        }
        Collide(battlefield);

        Assert.AreEqual(92d, battlefield.Snapshot.Health);
    }

    [TestMethod]
    public void OnlyLimitedLevelsPersistEnemyHitInterval()
    {
        var standard = WorldLevel();
        var ordinaryJson = JsonSerializer.Serialize(standard, LivingArcadeLevelPolicy.JsonOptions);
        Assert.IsFalse(ordinaryJson.Contains("\"enemyDamageHitInterval\"", StringComparison.Ordinal));
        Assert.AreEqual(LivingArcadeLevel.OrdinaryEnemyDamageHitInterval, LivingArcadeLevelPolicy.Parse(ordinaryJson).EnemyDamageHitInterval);

        var limited = standard with { EnemyDamageHitInterval = LivingArcadeLevel.LimitedEnemyDamageHitInterval };
        var limitedJson = JsonSerializer.Serialize(limited, LivingArcadeLevelPolicy.JsonOptions);
        Assert.AreEqual(100, LivingArcadeLevelPolicy.Parse(limitedJson).EnemyDamageHitInterval);
    }

    private static LivingArcadeSimulation World(int enemyDamageHitInterval = LivingArcadeLevel.OrdinaryEnemyDamageHitInterval) =>
        new(WorldLevel() with { EnemyDamageHitInterval = enemyDamageHitInterval }, new());

    private static LivingArcadeLevel WorldLevel() => new()
    {
        Number = 2,
        Authored = true,
        DurationSeconds = 30,
        EnemyTypes = [new() { Id = "child", Health = 12 }],
        Waves = [new() { At = 29, X = .15, EnemyId = "child" }]
    };

    private static object Enemy(LivingArcadeSimulation simulation, string id, double x, double y, double health = 20)
    {
        var enemy = New("Enemy");
        Set(enemy, "Id", id);
        Set(enemy, "Definition", new LivingArcadeEnemyDefinition { Id = id, Radius = .025, Health = health });
        Set(enemy, "X", x);
        Set(enemy, "PreviousX", x);
        Set(enemy, "Y", y);
        Set(enemy, "PreviousY", y);
        Set(enemy, "Health", health);
        Set(enemy, "MaximumHealth", health);
        ((IList)Field(simulation, "_enemies")!).Add(enemy);
        return enemy;
    }

    private static object Cover(LivingArcadeSimulation simulation, double y)
    {
        var cover = New("RoadObstacle", new LivingArcadeRoadPiece { X = .5, Width = .15, Depth = .021, Health = 12 }, y, 0);
        ((IList)Field(simulation, "_roadObstacles")!).Add(cover);
        return cover;
    }

    private static void Fire(LivingArcadeSimulation simulation, object? owner, int pierces = 0, double blast = 0, double x = .5)
    {
        var shot = New("Shot");
        Set(shot, "Hostile", true);
        Set(shot, "X", x);
        Set(shot, "PreviousX", x);
        Set(shot, "Y", .92);
        Set(shot, "PreviousY", .31);
        Set(shot, "Owner", owner);
        Set(shot, "Damage", 8d);
        Set(shot, "Pierces", pierces);
        Set(shot, "SplashRadius", blast);
        Shots(simulation).Add(shot);
    }

    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static object New(string name, params object[] arguments) =>
        Activator.CreateInstance(typeof(LivingArcadeSimulation).GetNestedType(name, BindingFlags.NonPublic)!, Instance,
            binder: null, args: arguments, culture: null)!;
    private static object? Invoke(LivingArcadeSimulation simulation, string name, params object?[] arguments) =>
        typeof(LivingArcadeSimulation).GetMethod(name, Instance)!.Invoke(simulation, arguments);
    private static object? Field(object target, string name) => target.GetType().GetField(name, Instance)!.GetValue(target);
    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, Instance)!.SetValue(target, value);
    private static IList Shots(LivingArcadeSimulation simulation) => (IList)Field(simulation, "_shots")!;
    private static double Health(object target) => (double)Field(target, "Health")!;
    private static void Collide(LivingArcadeSimulation simulation) => Invoke(simulation, "Collide", .5);
}
