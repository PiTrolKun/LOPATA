using System.Buffers.Binary;
using System.IO;
using AIHub.Models;
using AIHub.Services.LivingArcade;

namespace AIHub.Tests;

[TestClass]
public sealed class LivingArcadeGeneratedCombatTests
{
    private static readonly LivingArcadeGeneratedWeapon Weapon = new("Искра", "Spark", 1.4, .45, 2, 19, .8,
        1, 0, "#22D4C0", "0,-3 1,0 1,2 -1,2 -1,0", new(670, 155, .12, .38));
    private static readonly LivingArcadeGeneratedEffect Bonus = new("Импульс", "Pulse", "always", 8,
        1.5, 1, 1, 0, "#9DD341");
    private static readonly LivingArcadeGeneratedEffect Penalty = new("Шум", "Noise", "always", 4,
        .8, 1, 1, 0, "#E75252");

    [TestMethod]
    public void GeneratedPickupsChangeRealDamageAndEquipAVisualAndAudibleWeapon()
    {
        var simulation = new LivingArcadeSimulation(Level(.4,
            new() { At = 0, X = .5 }, new() { At = 1, X = .5 }), new());
        var voices = new List<LivingArcadeShotVoice>();
        simulation.WeaponSound += voices.Add;
        var initialDamage = simulation.Snapshot.ProjectileDamage;
        Advance(simulation, 8.2);
        Assert.AreEqual(Bonus, simulation.Snapshot.GeneratedBuff);
        Assert.AreEqual(initialDamage * Bonus.DamageScale, simulation.Snapshot.ProjectileDamage, 1e-8);
        Advance(simulation, 1.6);
        Assert.AreEqual(Weapon, simulation.ResultHero.GeneratedWeapon);
        Assert.IsTrue(simulation.Snapshot.Shots.Any(projectile => projectile.Projectile == Weapon));
        CollectionAssert.Contains(voices, Weapon.Voice);
        Advance(simulation, 7.6);
        Assert.IsNull(simulation.Snapshot.GeneratedBuff);
        Assert.AreEqual(Weapon, new LivingArcadeSimulation(Level(.4), simulation.ResultHero).Snapshot.GeneratedWeapon);
    }

    [TestMethod]
    public void GeneratedLevelSchedulesTwoRepairsWhileKeepingOriginalBonusesAndFullBudget()
    {
        var explicitRepair = new LivingArcadeMiniEvent { At = 41, X = .48, BonusKind = "repair" };
        var ally = new LivingArcadeMiniEvent { At = 60, X = .61, BonusKind = "chaotic_helper" };
        var original = Level(.4, explicitRepair, ally);
        var prepared = LivingArcadePickupSchedule.ForPlay(original);
        var repairs = prepared.MiniEvents.Where(e => e.BonusKind == "repair").ToArray();

        Assert.AreEqual(2, original.MiniEvents.Count);
        Assert.AreEqual(2, repairs.Length);
        Assert.AreEqual(explicitRepair, repairs[0]);
        Assert.IsTrue(repairs[1].At is >= 65 and <= 95);
        Assert.AreEqual(ally, prepared.MiniEvents.Single(e => e.BonusKind == "chaotic_helper"));
        CollectionAssert.AreEqual(prepared.MiniEvents, LivingArcadePickupSchedule.ForPlay(prepared).MiniEvents);

        var full = Level(.4, Enumerable.Range(0, 31)
            .Select(index => new LivingArcadeMiniEvent { At = 3 * index, Kind = "fog" })
            .Append(explicitRepair).ToArray());
        var preparedFull = LivingArcadePickupSchedule.ForPlay(full);
        Assert.AreEqual(32, preparedFull.MiniEvents.Count);
        Assert.AreEqual(explicitRepair, preparedFull.MiniEvents.Single(e => e.BonusKind == "repair"));
    }

    [TestMethod]
    [DataRow(.5, 100d)]
    [DataRow(.8, 88d)]
    public void GeneratedCombatRepairsHealthOnlyOnContactWithoutSpendingTheWeaponSlot(double repairX, double expectedHealth)
    {
        var simulation = new LivingArcadeSimulation(Level(.4,
            new() { At = 0, X = .5, Kind = "meteor" },
            new() { At = 0, X = .5 },
            new() { At = 1, X = repairX, BonusKind = "repair" },
            new() { At = 2, X = .5 }), new());
        Advance(simulation, 6);
        Assert.AreEqual(88d, simulation.Snapshot.Health);

        Advance(simulation, 2.7);
        Assert.AreEqual(expectedHealth, simulation.Snapshot.Health);
        Assert.AreEqual(Bonus, simulation.Snapshot.GeneratedBuff);
        if (repairX == .5)
        {
            Assert.AreEqual("repair", simulation.Snapshot.RecentBonus?.Kind);
            Assert.AreEqual(12d, simulation.Snapshot.RecentBonus!.HealthRestored);
        }

        Advance(simulation, 1);
        Assert.AreEqual(Weapon, simulation.ResultHero.GeneratedWeapon);
    }

    [TestMethod]
    public void OrdinaryAllyTradesHealthForDamageAndChaoticAllyHasItsOwnCue()
    {
        var hardy = new LivingArcadeSimulation(Level(0, new LivingArcadeMiniEvent { At = 0, X = .5, BonusKind = "helper" }), new());
        var fragile = new LivingArcadeSimulation(Level(1, new LivingArcadeMiniEvent { At = 0, X = .5, BonusKind = "helper" }), new());
        var chaotic = new LivingArcadeSimulation(Level(1, new LivingArcadeMiniEvent { At = 0, X = .5, BonusKind = "chaotic_helper" }), new());
        var cues = new List<string>();
        chaotic.Sound += cues.Add;
        foreach (var simulation in new[] { hardy, fragile, chaotic }) Advance(simulation, 9.2);
        var sturdyHelper = hardy.ResultHero.Companions.Single();
        var fragileHelper = fragile.ResultHero.Companions.Single();
        var chaoticHelper = chaotic.ResultHero.Companions.Single();
        Assert.IsTrue(sturdyHelper.MaxHealth > 100 && sturdyHelper.CombatDamage < chaoticHelper.CombatDamage);
        Assert.IsTrue(fragileHelper.MaxHealth < .15 && fragileHelper.CombatDamage > chaoticHelper.CombatDamage);
        Assert.AreEqual("chaotic", chaoticHelper.Kind);
        CollectionAssert.Contains(cues, "chaotic_laugh");
    }

    [TestMethod]
    public void WeaponValidationAndDistinctExplosionAndWeaponAudioAreBounded()
    {
        var source = Level(.4);
        Assert.ThrowsExactly<InvalidDataException>(() => LivingArcadeLevelPolicy.Validate(source with
        {
            GeneratedCombat = source.GeneratedCombat! with { PlayerWeapon = Weapon with { Silhouette = "0,0 0,1 0,2" } }
        }));
        var near = LivingArcadeAudio.SynthesizeEffect("explosion_near");
        var middle = LivingArcadeAudio.SynthesizeEffect("explosion_mid");
        var far = LivingArcadeAudio.SynthesizeEffect("explosion_far");
        Assert.IsTrue(Peak(near) > Peak(middle) && Peak(middle) > Peak(far) && Peak(far) > 0);
        Assert.IsTrue(Peak(LivingArcadeAudio.SynthesizeEffect("chaotic_laugh")) > 2_000);
        var first = LivingArcadeAudio.SynthesizeWeaponVoice(Weapon.Voice);
        var second = LivingArcadeAudio.SynthesizeWeaponVoice(Weapon.Voice with { EndHz = 400 });
        Assert.IsFalse(first.SequenceEqual(second));
    }

    private static int Peak(byte[] pcm)
    {
        var peak = 0;
        for (var index = 0; index < pcm.Length; index += 2)
            peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(index, 2))));
        return peak;
    }

    private static LivingArcadeLevel Level(double allyPower, params LivingArcadeMiniEvent[] events)
    {
        var first = LivingArcadeLevelPolicy.CreateFirst(48);
        var enemy = first.EnemyTypes.First() with
        {
            Behavior = new("screen", "Protect the gate", "Leave the lane", "Fall back"),
            Weapon = Weapon with { ShotSeconds = .8 }
        };
        var ally = new LivingArcadeGeneratedAlly("Следопыт", "Scout", allyPower, Weapon, "#44BFB7");
        return first with
        {
            Number = 2, Authored = false, EnemyTypes = [enemy], Waves = [new() { At = 100, X = .8 }],
            MiniEvents = events.ToList(), GeneratedCombat = new(Weapon, Bonus, Penalty, ally, ally with { Power = .5 })
        };
    }

    private static void Advance(LivingArcadeSimulation simulation, double seconds)
    {
        for (var tick = 0; tick < (int)Math.Round(seconds * 60); tick++) simulation.Advance(1d / 60, default);
    }
}
