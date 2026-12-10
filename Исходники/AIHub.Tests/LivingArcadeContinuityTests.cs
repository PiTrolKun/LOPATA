using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.LivingArcade;

namespace AIHub.Tests;

[TestClass]
public sealed class LivingArcadeContinuityTests
{
    [TestMethod]
    public void DelayedSuccessorKeepsPlayingWithReadyEnemiesFromThisRun()
    {
        var simulation = new LivingArcadeSimulation(Stage(2, "#BB3322", "current"), new());
        var cues = new List<string>();
        simulation.Sound += cues.Add;
        simulation.EnableSeamlessLevels([Stage(1, "#22BB33", "earlier")]);
        Advance(simulation, 36);
        Assert.IsTrue(simulation.IsInExtension);
        Assert.IsTrue(simulation.CompletionNeedsCommit);
        Assert.IsFalse(simulation.Snapshot.IsComplete);
        var checkpoint = simulation.Snapshot.Progress;
        Advance(simulation, 4);
        Assert.AreEqual(checkpoint, simulation.Snapshot.Progress);

        simulation.ConfirmStageCommitted();
        simulation.SetPaused(true);
        Advance(simulation, 12);
        Assert.AreEqual(checkpoint, simulation.Snapshot.Progress);
        simulation.SetPaused(false);
        var colors = new HashSet<string>();
        for (var wave = 0; wave < 3; wave++)
        {
            Advance(simulation, 1);
            foreach (var enemy in simulation.Snapshot.Enemies) colors.Add(enemy.Color);
            Advance(simulation, 5);
        }
        Assert.IsTrue(simulation.Snapshot.Progress > checkpoint);
        CollectionAssert.AreEquivalent(new[] { "#BB3322", "#22BB33" }, colors.ToArray());
        Assert.AreEqual(1, cues.Count(cue => cue == "complete"));
    }

    [TestMethod]
    public void SeamRetainsActiveActorsAndWaitsForTheirOwnStateGraph()
    {
        var outgoing = new LivingArcadeSimulation(Stage(2, "#BB3322", "old"), new());
        outgoing.EnableSeamlessLevels([], 30);
        Advance(outgoing, .85, new(Right: true, SpeedUp: true));
        var before = outgoing.Snapshot;
        Assert.IsTrue(before.Enemies.Count > 0);
        Assert.IsTrue(before.Shots.Count > 0);
        var next = new LivingArcadeSimulation(Stage(3, "#22BB33", "new"), outgoing.ResultHero);
        next.EnableSeamlessLevels([]);

        outgoing.CarryCombatTo(next);

        var after = next.Snapshot;
        Assert.AreEqual(3, after.GameLevel);
        Assert.AreEqual(0, after.Progress);
        Assert.IsFalse(next.IsInExtension);
        Assert.AreEqual(before.PlayerX, after.PlayerX);
        Assert.AreEqual(before.Health, after.Health);
        Assert.AreEqual(before.SpeedUpCooldown, after.SpeedUpCooldown);
        CollectionAssert.AreEqual(before.Enemies.Select(enemy => enemy.Id).ToArray(),
            after.Enemies.Select(enemy => enemy.Id).ToArray());
        CollectionAssert.AreEqual(before.Shots.ToArray(), after.Shots.ToArray());
        Advance(next, .75, new(SpeedUp: true));
        Assert.IsTrue(next.Snapshot.Enemies.Any(enemy => enemy.Color == "#22BB33"));
        Assert.IsTrue(next.Snapshot.Enemies.Any(enemy => enemy.Color == "#BB3322" && enemy.Y > after.Enemies[0].Y));
        Assert.IsTrue(next.Snapshot.SpeedUpCooldown < before.SpeedUpCooldown);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RecoveredLevelRestoresHealthOnEntry(bool restoreHealth)
    {
        var current = Stage(2, "#BB3322", "current") with
        {
            RoadPieces = [new() { At = 0, X = .5, Width = .15, Depth = .02, Kind = "spikes" }]
        };
        var outgoing = new LivingArcadeSimulation(current, new());
        outgoing.EnableSeamlessLevels([]);
        Advance(outgoing, 31);
        Assert.IsTrue(outgoing.CompletionNeedsCommit);
        Assert.AreEqual(88d, outgoing.Snapshot.Health);
        outgoing.ConfirmStageCommitted();

        var destination = Stage(3, "#22BB33", "next") with { RestoreHeroHealthOnEntry = restoreHealth };
        var json = JsonSerializer.Serialize(destination, LivingArcadeLevelPolicy.JsonOptions);
        var savedLevel = LivingArcadeLevelPolicy.Parse(json);
        var next = new LivingArcadeSimulation(savedLevel, outgoing.ResultHero);
        outgoing.CarryCombatTo(next);

        Assert.AreEqual(restoreHealth ? 100d : 88d, next.Snapshot.Health);
        Assert.AreEqual(88d, outgoing.Snapshot.Health);
    }

    [TestMethod]
    public void RecoveryHealingSurvivesRestartAndAppliesOnlyToThePendingLevel()
    {
        var folder = Directory.CreateTempSubdirectory("lopata-arcade-heal-");
        try
        {
            var store = new LivingArcadeRunStore(folder.FullName);
            var run = store.Create("Recovery", 73);
            store.RecordPreparationRecovery(run.Id, 2);
            var reopened = new LivingArcadeRunStore(folder.FullName);
            var waiting = reopened.Load(run.Id)!;
            Assert.AreEqual(2, waiting.PendingPreparationRecoveryLevel);
            reopened.RecordPreparationRecovery(run.Id, 2);
            Assert.AreEqual(waiting.Revision, reopened.Load(run.Id)!.Revision);

            Assert.IsTrue(reopened.TrySaveLevel(run.Id, Stage(3, "#BB3322", "later")));
            Assert.IsTrue(reopened.TrySaveLevel(run.Id, Stage(2, "#22BB33", "recovered")));
            var ready = store.Load(run.Id)!;
            Assert.IsTrue(ready.Levels[2].RestoreHeroHealthOnEntry);
            Assert.IsFalse(ready.Levels[3].RestoreHeroHealthOnEntry);
            Assert.IsNull(ready.PendingPreparationRecoveryLevel);
        }
        finally
        {
            if (folder.FullName.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && folder.Name.StartsWith("lopata-arcade-heal-", StringComparison.Ordinal))
                folder.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void ReopenedExtensionKeepsCompletionAndRewardExactlyOnce()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lopata-arcade-seam-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new LivingArcadeRunStore(folder);
            var run = store.Create("Continuity", 31);
            run = store.Update(run.Id, current =>
            {
                current.CurrentLevel = 3;
                current.Levels[3] = Stage(3, "#AACC22", "boss");
            });
            Assert.IsFalse(run.Levels.ContainsKey(1));
            CollectionAssert.AreEqual(new[] { 1 }, store.ReadEarlierReadyLevels(run).Select(level => level.Number).ToArray());
            store.CompleteLevel(run.Id, new() { TotalKills = 18 }, new() { IsComplete = true, BossDefeated = true, Progress = 34 });
            store.RecordExtensionHero(run.Id, 3, new() { TotalKills = 21 }, defeated: true);
            Assert.IsFalse(store.TryAdvanceToReadyLevel(run.Id, out _));

            var reopened = new LivingArcadeRunStore(folder);
            var waiting = reopened.Load(run.Id)!;
            Assert.AreEqual(1, waiting.Attempts);
            Assert.AreEqual(1, waiting.History.Count);
            Assert.AreEqual(21L, waiting.PendingHero!.TotalKills);
            Assert.IsTrue(reopened.TrySaveLevel(run.Id, Stage(4, "#22BB33", "next")));
            Assert.IsFalse(reopened.TryAdvanceToReadyLevel(run.Id, out _));
            Assert.IsTrue(reopened.TrySaveBossReward(run.Id, 3, LivingArcadeBossRewardTests.Reward()));
            Assert.IsTrue(reopened.TryAdvanceToReadyLevel(run.Id, out var advanced));
            Assert.AreEqual(4, advanced!.CurrentLevel);
            Assert.AreEqual(21L, advanced.EntryState.TotalKills);
            Assert.AreEqual(1, advanced.History.Count);
            Assert.AreEqual(2, advanced.EntryState.ActiveBossReward!.RemainingLevels);
            Assert.IsFalse(reopened.TryAdvanceToReadyLevel(run.Id, out _));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    private static LivingArcadeLevel Stage(int number, string color, string state) => new()
    {
        Number = number,
        Seed = 73,
        DurationSeconds = 30,
        EnemyTypes = [new()
        {
            Color = color, Speed = .2, InitialState = state,
            States = [new() { Id = state, NextState = state, Duration = .5 }]
        }],
        Waves = [new() { At = 0, Count = 1, X = .12 }]
    };

    private static void Advance(LivingArcadeSimulation simulation, double seconds, LivingArcadeInput input = default)
    {
        for (var frame = 0; frame < Math.Round(seconds * 60); frame++) simulation.Advance(1d / 60, input);
    }
}
