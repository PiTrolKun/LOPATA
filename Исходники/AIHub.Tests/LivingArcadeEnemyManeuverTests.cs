using System.IO;
using System.Reflection;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.LivingArcade;

namespace AIHub.Tests;

[TestClass]
public sealed class LivingArcadeEnemyManeuverTests
{
    private static readonly LivingArcadeBehavior Behavior = new("Scout", "Screen their advance", "Break the firing line", "Keep to your side");
    private static readonly LivingArcadeGeneratedWeapon EnemyWeapon = new("Дротик", "Dart", 1.4, .8, 1, 0, .8,
        0, 0, "#80AABB", "0,-3 1,0 1,2 -1,2 -1,0", new(440, 290, .12, .18));

    [TestMethod]
    public void GeneratedManeuversCombineAxesWithoutSpeedingUpFire()
    {
        var source = Wave() with { EnemyTypes = [
            Foe("front") with { Maneuvers = [new("ally_nearby", "left", "retreat", .9, 3.2)] },
            Foe("wing") with { Maneuvers = [new("ally_nearby", "right", "approach", .5, 3.2)] }
        ] };
        var simulation = new LivingArcadeSimulation(source, new());
        var baseline = new LivingArcadeSimulation(source with { Authored = true }, new());
        var firing = new List<double>();
        simulation.WeaponSound += voice => { if (voice == EnemyWeapon.Voice) firing.Add(simulation.Snapshot.Progress); };

        Advance(simulation, 1.95);
        Advance(baseline, 1.95);
        var left = simulation.Snapshot.Enemies.Single(enemy => enemy.Id.StartsWith("front-", StringComparison.Ordinal));
        var right = simulation.Snapshot.Enemies.Single(enemy => enemy.Id.StartsWith("wing-", StringComparison.Ordinal));
        var reference = baseline.Snapshot.Enemies.Single(enemy => enemy.Id.StartsWith("front-", StringComparison.Ordinal));
        Assert.IsTrue(left.X + .11 < reference.X && left.Y + .10 < reference.Y,
            $"The front enemy should leave its lane and withdraw. Got ({left.X}, {left.Y}) and reference ({reference.X}, {reference.Y}).");
        Assert.IsTrue(right.X > .41 && right.Y > reference.Y + .04, "The escort should take the opposite lane and close in.");
        Advance(simulation, 1.0);
        var settled = simulation.Snapshot.Enemies.Single(enemy => enemy.Id == left.Id);
        Assert.IsTrue(Math.Abs(settled.X - left.X) < .07 && settled.Y > left.Y + .09,
            "The maneuver must end and hand control back to the original trajectory.");
        Assert.IsTrue(firing.Count >= 4);
        Assert.IsTrue(firing.GroupBy(time => time).All(volley => volley.Count() == 2)
            && firing.Distinct().Zip(firing.Distinct().Skip(1), (a, b) => b - a).All(gap => gap >= 1.2 - .02),
            "The maneuver must preserve the original volleys and interval.");
    }

    [TestMethod]
    public void SavedLegacyAndAuthoredLevelsKeepTheirOriginalRouteOutsideTheSmallReserve()
    {
        var profile = Wave() with { EnemyTypes = [Foe("front"), Foe("wing")] };
        var serialized = JsonSerializer.Serialize(profile, LivingArcadeLevelPolicy.JsonOptions);
        using var saved = JsonDocument.Parse(serialized);
        Assert.IsFalse(saved.RootElement.GetProperty("enemyTypes")[0].TryGetProperty("maneuvers", out _));
        var inferred = JsonSerializer.Deserialize<LivingArcadeLevel>(serialized, LivingArcadeLevelPolicy.JsonOptions)!;
        var legacy = new LivingArcadeSimulation(inferred, new());
        var original = new LivingArcadeSimulation(profile with { Authored = true }, new());
        Advance(legacy, 2.4);
        Advance(original, 2.4);
        CollectionAssert.AreEqual(original.Snapshot.Enemies.Select(enemy => (enemy.X, enemy.Y)).ToArray(),
            legacy.Snapshot.Enemies.Select(enemy => (enemy.X, enemy.Y)).ToArray());
        Assert.AreEqual(serialized, JsonSerializer.Serialize(inferred, LivingArcadeLevelPolicy.JsonOptions));
    }

    [TestMethod]
    public void AModelCombatPackKeepsDistinctPlansAndRejectsDuplicateOrMissingTriggers()
    {
        var response = typeof(LivingArcadeGeneration).GetMethod("ApplyGeneratedCombat", BindingFlags.NonPublic | BindingFlags.Static)!;
        var level = Wave() with { EnemyTypes = [Foe("front"), Foe("wing")] };
        var firstMove = new { trigger = "wounded", lane = "left", depth = "retreat", length = 100, cooldown = 0 };
        var otherMove = new { trigger = "ally_nearby", lane = "away_ally", depth = "approach", length = 0, cooldown = 100 };
        var qwenFacingFire = new { trigger = "under_fire", lane = "same", depth = "same", length = 60, cooldown = 40 };
        string Reply(object? first) => JsonSerializer.Serialize(new
        {
            combat = new { playerWeapon = Weapon(), bonus = Effect(), penalty = Effect(), ally = Ally(), chaoticAlly = Ally(),
                bossBehavior = (object?)null, bossWeapon = (object?)null, bossManeuvers = (object?)null },
            enemies = new[] { new { id = "front", behavior = Behavior, weapon = Weapon(), depth = "retreat", maneuvers = first },
                new { id = "wing", behavior = Behavior, weapon = Weapon(), depth = "close", maneuvers = (object?)new[] { otherMove } } },
            road = new[] { new { at = 30, lane = "left", width = 15, depth = 20, kind = "cover", health = 10, damage = 15 } },
            courierSource = ""
        }, LivingArcadeLevelPolicy.JsonOptions);

        var generated = (LivingArcadeLevel)response.Invoke(null, [level, Reply(new[] { qwenFacingFire, firstMove }), false])!;
        var front = generated.EnemyTypes[0].Maneuvers!;
        Assert.AreEqual(2, front.Count);
        Assert.AreEqual(("under_fire", "same", "hold"), (front[0].Trigger, front[0].Lane, front[0].Depth));
        Assert.AreEqual(.87, front[0].Seconds, 1e-8);
        Assert.AreEqual(3.52, front[0].Cooldown, 1e-8);
        var left = front[1];
        var right = generated.EnemyTypes[1].Maneuvers!.Single();
        Assert.AreEqual(new LivingArcadeEnemyManeuver("wounded", "left", "retreat", 1.15, 2.4), left);
        Assert.AreEqual(("ally_nearby", "away_ally", "approach"), (right.Trigger, right.Lane, right.Depth));
        Assert.AreEqual(.45, right.Seconds, 1e-8);
        Assert.AreEqual(5.2, right.Cooldown, 1e-8);
        var restored = JsonSerializer.Deserialize<LivingArcadeLevel>(
            JsonSerializer.Serialize(generated, LivingArcadeLevelPolicy.JsonOptions), LivingArcadeLevelPolicy.JsonOptions)!;
        CollectionAssert.AreEqual(front, restored.EnemyTypes[0].Maneuvers);
        Assert.AreEqual(right, restored.EnemyTypes[1].Maneuvers!.Single());
        foreach (var invalid in new object?[] { null, new[] { firstMove, firstMove }, new[] { firstMove with { depth = "teleport" } } })
        {
            var failure = Assert.ThrowsExactly<TargetInvocationException>(() => response.Invoke(null, [level, Reply(invalid), false]));
            Assert.IsInstanceOfType<InvalidDataException>(failure.InnerException);
        }
    }

    [TestMethod]
    public void ActualQwenBossOutlineIsReducedUsingItsOwnVertices()
    {
        const string qwenOutline = "-2,-3 -1,-2 -1,-1 0,0 1,1 1,2 2,2 2,1 2,0 1,-1 1,-2 -1,-3";
        Assert.IsFalse(LivingArcadeGeneratedCombatPolicy.TryReadSilhouette(qwenOutline, out _));
        Assert.IsTrue(LivingArcadeGeneratedCombatPolicy.TryReadModelSilhouette(qwenOutline, out var reduced));
        Assert.AreEqual(8, reduced.Length);
        var sourceVertices = qwenOutline.Split(' ');
        Assert.IsTrue(reduced.All(point => sourceVertices.Contains(FormattableString.Invariant($"{point.X},{point.Y}"))));
        var canonical = string.Join(' ', reduced.Select(point => FormattableString.Invariant($"{point.X},{point.Y}")));
        Assert.IsTrue(LivingArcadeGeneratedCombatPolicy.TryReadSilhouette(canonical, out var stored));
        CollectionAssert.AreEqual(reduced, stored);
    }

    [TestMethod]
    public void TheBossCanChangeItsRouteAfterItsWarningWhileKeepingThePhaseAndVolleyTiming()
    {
        var escort = Foe("front") with { Health = .25, Speed = .20, States = [new()] };
        var ally = new LivingArcadeGeneratedAlly("Следопыт", "Scout", .5, EnemyWeapon, "#80AABB");
        var bonus = new LivingArcadeGeneratedEffect("Импульс", "Pulse", "always", 3, 1.2, 1, 1, 0, "#80AABB");
        var penalty = bonus with { DamageScale = .8 };
        var source = Wave() with
        {
            Number = 3, DurationSeconds = 30, EnemyTypes = [escort], Waves = [new() { At = 0, EnemyId = "front", Count = 1, X = .9 }],
            GeneratedCombat = new LivingArcadeGeneratedCombat(EnemyWeapon, bonus, penalty, ally, ally, Behavior, EnemyWeapon)
            { BossManeuvers = [new("phase_start", "left", "approach", .95, 4.2)] }
        };
        var adapted = new LivingArcadeSimulation(source, new());
        var standard = new LivingArcadeSimulation(source with { Authored = true }, new());
        var adaptedShots = new List<double>();
        var standardShots = new List<double>();
        adapted.WeaponSound += voice => { if (voice == EnemyWeapon.Voice) adaptedShots.Add(adapted.Snapshot.Progress); };
        standard.WeaponSound += voice => { if (voice == EnemyWeapon.Voice) standardShots.Add(standard.Snapshot.Progress); };
        for (var tick = 0; tick < 2400 && adapted.Snapshot.BossPhase == 0; tick++)
        {
            adapted.Advance(1d / 60, default);
            standard.Advance(1d / 60, default);
        }
        Assert.AreEqual(1, adapted.Snapshot.BossPhase);
        Advance(adapted, .8);
        Advance(standard, .8);
        var prepared = adapted.Snapshot.Enemies.Single(enemy => enemy.IsBoss);
        Assert.IsTrue(prepared.Telegraph);
        Assert.AreEqual(standard.Snapshot.Enemies.Single(enemy => enemy.IsBoss).X, prepared.X);
        Assert.AreEqual(0, adaptedShots.Count);
        Advance(adapted, .9);
        Advance(standard, .9);
        var moving = adapted.Snapshot.Enemies.Single(enemy => enemy.IsBoss);
        var comparison = standard.Snapshot.Enemies.Single(enemy => enemy.IsBoss);
        Assert.IsTrue(moving.X + .11 < comparison.X && moving.Y > comparison.Y + .035);
        Assert.AreEqual(1, adapted.Snapshot.BossPhase);
        Assert.AreEqual(1, adaptedShots.Count);
        CollectionAssert.AreEqual(standardShots, adaptedShots);
    }

    private static LivingArcadeLevel Wave() => LivingArcadeLevelPolicy.CreateFirst(48) with
    {
        Number = 2, Authored = false, MiniEvents = [],
        Waves = [new() { At = 0, EnemyId = "front", Count = 1, X = .20 }, new() { At = 0, EnemyId = "wing", Count = 1, X = .31 }]
    };

    private static LivingArcadeEnemyDefinition Foe(string id) => new()
    {
        Id = id, Speed = .14, Health = 24, Behavior = Behavior, Weapon = EnemyWeapon,
        States = [new() { ShotInterval = 1.2, ForwardSpeed = 1 }]
    };

    private static object Weapon() => new { nameRu = "Дротик", nameEn = "Dart", power = 35, interval = 35, pellets = 1,
        spread = 10, speed = 25, pierces = 0, blast = 0, color = "#80AABB", silhouette = "0,-3 1,0 1,2 -1,2 -1,0",
        voice = new { tone = 50, tail = 40, length = 30, noise = 20 } };

    private static object Effect() => new { nameRu = "Импульс", nameEn = "Pulse", trigger = "always", length = 30, damage = 20,
        cadence = 0, movement = 0, health = 0, color = "#80AABB" };

    private static object Ally() => new { nameRu = "Проводник", nameEn = "Guide", power = 30, weapon = Weapon(), color = "#80AABB" };

    private static void Advance(LivingArcadeSimulation simulation, double seconds)
    {
        for (var tick = 0; tick < (int)Math.Round(seconds * 60); tick++) simulation.Advance(1d / 60, default);
    }
}
