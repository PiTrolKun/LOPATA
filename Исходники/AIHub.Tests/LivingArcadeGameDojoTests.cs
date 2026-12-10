using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using AIHub.Controls.LivingArcade;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.LivingArcade;
using Size = System.Windows.Size;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LivingArcadeGameDojoTests
{
    [TestMethod]
    public void StrictOrdersRejectExtraMissingNumericAndUnknownActions()
    {
        Assert.IsTrue(LivingArcadeGameDojoRuntime.TryReadPlan("""{"first":"left","second":"retreat"}""", out var plan));
        Assert.AreEqual(GameDojoAction.Left, plan.At(.99));
        Assert.AreEqual(GameDojoAction.Retreat, plan.At(1));
        Assert.IsTrue(LivingArcadeGameDojoRuntime.TryReadPlan("""{"first":"risk_fire","second":"hold"}""", out var risky));
        Assert.AreEqual(GameDojoAction.RiskFire, risky.First);
        foreach (var invalid in new[]
        {
            "{}", "not json", "{\"first\":\"left\",\"first\":\"fire\"}",
            "{\"first\":\"left\",\"second\":\"retreat\",\"enemy\":\"other\"}",
            "{\"first\":0,\"second\":\"hold\"}", "{\"first\":\"1\",\"second\":\"hold\"}",
            "{\"first\":\"attack anyone\",\"second\":\"hold\"}"
        })
            Assert.IsFalse(LivingArcadeGameDojoRuntime.TryReadPlan(invalid, out _), invalid);
    }

    [TestMethod]
    public void ABlockedWingOfTheVolleyNeedsASeparateChanceToFinishThePlayerBeforeRiskingIt()
    {
        var (simulation, shooter, _) = FiringRange();
        var visible = simulation.GameDojoVisibleEnemies();
        var blocked = simulation.ObserveForGameDojo(visible[0], visible);
        Assert.IsTrue(blocked.AllyInFireLine, "An allied circle touches only the outer pellet of the volley.");
        Assert.AreEqual(visible[1].Id, blocked.BlockingAllyId);
        Assert.IsFalse(blocked.MayRiskAlly);
        var fire = new GameDojoPlan(GameDojoAction.Fire, GameDojoAction.Hold);
        var risk = new GameDojoPlan(GameDojoAction.RiskFire, GameDojoAction.Hold);
        Assert.IsFalse(simulation.TryApplyGameDojoOrder(blocked, fire));
        Assert.IsFalse(simulation.TryApplyGameDojoOrder(blocked, risk));

        simulation.Advance(1d / 60, default);
        Assert.IsFalse(simulation.Snapshot.Shots.Any(shot => shot.Hostile));
        simulation.Advance(.05, default);
        Assert.IsTrue(simulation.Snapshot.Enemies[0].X > .505, "The CPU gunner should make room before its next chance.");

        SetActor(shooter, "X", .5);
        SetActor(shooter, "FireClock", 0d);
        Field("_health").SetValue(simulation, 8d);
        visible = simulation.GameDojoVisibleEnemies();
        var opportunity = simulation.ObserveForGameDojo(visible[0], visible);
        Assert.IsTrue(opportunity.MayRiskAlly, "The unobstructed center pellet can defeat a weakened player.");
        Assert.IsTrue(simulation.TryApplyGameDojoOrder(opportunity, risk));
        simulation.Advance(1d / 60, default);
        Assert.AreEqual(3, simulation.Snapshot.Shots.Count(shot => shot.Hostile));
        SetActor(shooter, "FireClock", 0d);
        visible = simulation.GameDojoVisibleEnemies();
        Assert.IsFalse(simulation.ObserveForGameDojo(visible[0], visible).MayRiskAlly, "The shared risk window was spent by the volley.");

        var (single, singleShooter, singleAlly) = FiringRange();
        SetActor(singleAlly, "X", .5);
        var definition = (LivingArcadeEnemyDefinition)singleShooter.GetType().GetField("Definition")!.GetValue(singleShooter)!;
        definition.States[0].ShotCount = 1;
        Field("_health").SetValue(single, 8d);
        var singleVisible = single.GameDojoVisibleEnemies();
        var onlyBlocked = single.ObserveForGameDojo(singleVisible[0], singleVisible);
        Assert.IsTrue(onlyBlocked.AllyInFireLine);
        Assert.IsFalse(onlyBlocked.MayRiskAlly, "A single blocked pellet has no path to the player.");
    }

    [TestMethod]
    public void WeightedPassVisitsEachStableEnemyBeforeRepeatingAndFavorsTheBoss()
    {
        var enemies = new[] { Candidate("scout", 5), Candidate("escort", 20), Candidate("boss", 100, true) };
        var bossFirst = 0;
        for (var seed = 0; seed < 80; seed++)
        {
            var queue = new LivingArcadeGameDojoQueue(seed);
            var pass = Enumerable.Range(0, enemies.Length).Select(_ => queue.Next(enemies)!.Id).ToArray();
            CollectionAssert.AreEquivalent(enemies.Select(enemy => enemy.Id).ToArray(), pass);
            if (pass[0] == "boss") bossFirst++;
        }
        Assert.IsTrue(bossFirst > 48, $"Boss led only {bossFirst} of 80 weighted passes.");
        var survivors = new LivingArcadeGameDojoQueue(2);
        Assert.IsNotNull(survivors.Next(enemies));
        Assert.AreEqual("scout", survivors.Next([enemies[0]])?.Id);
        Assert.IsNull(survivors.Next([]));
    }

    [TestMethod]
    public void NoPlanCrossesLevelTargetPhaseOrFreshnessBoundaries()
    {
        var simulation = CreateWave(2);
        var visible = simulation.GameDojoVisibleEnemies();
        Assert.AreEqual(2, visible.Count);
        var observation = simulation.ObserveForGameDojo(visible[0], visible);
        var plan = new GameDojoPlan(GameDojoAction.Left, GameDojoAction.Right);
        Assert.IsFalse(simulation.TryApplyGameDojoOrder(observation with { Level = observation.Level + 1 }, plan));
        Assert.IsFalse(simulation.TryApplyGameDojoOrder(observation with { EnemyId = "missing" }, plan));
        Assert.IsFalse(simulation.TryApplyGameDojoOrder(observation with { Progress = observation.Progress - 2 }, plan));
        Assert.IsFalse(simulation.TryApplyGameDojoOrder(observation with
        {
            Visible = [visible[0] with { Phase = visible[0].Phase + 1 }, visible[1]]
        }, plan));
        Assert.IsTrue(simulation.TryApplyGameDojoOrder(observation, plan));
        var updated = simulation.GameDojoVisibleEnemies();
        Assert.AreEqual("Left", updated[0].ActiveOrder);
        Assert.AreEqual("", updated[1].ActiveOrder);
        Assert.AreEqual(visible[0].Health, updated[0].HealthAtLastObservation);
        simulation.ClearGameDojoOrders();
        Assert.AreEqual("", simulation.GameDojoVisibleEnemies()[0].ActiveOrder);
    }

    [TestMethod, TestCategory("Native")]
    public async Task ActualRuntimeUsesBothArcadeFramesAndServesADenseWave()
    {
        var output = Environment.GetEnvironmentVariable("LOPATA_ARCADE_GAMEDOJO_NATIVE_DIR");
        if (string.IsNullOrWhiteSpace(output))
        { Assert.Inconclusive("Opt in with LOPATA_ARCADE_GAMEDOJO_NATIVE_DIR and the pinned local research model."); return; }
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(110));
        await EngineSetService.Shared.InitializeAsync(deadline.Token);
        await using var runtime = new LivingArcadeGameDojoRuntime();
        var engineLog = new ConcurrentQueue<string>();
        var warm = Stopwatch.StartNew();
        try { await runtime.WarmAsync(deadline.Token, engineLog.Enqueue); }
        finally { File.WriteAllLines(Path.Combine(output, "live-wave-engine.log"), engineLog); }
        warm.Stop();
        var modelProcess = OwnedProcessRegistry.Shared.GetSnapshot().Single(process => process.Component == "LlamaServerRuntimeService");
        var records = new List<object>();
        var applied = 0;
        await ScenarioNavigationTests.Sta(() =>
        {
            using var host = new LivingArcadeGameHost();
            host.Audio.EffectsVolume = 0; host.Audio.MusicVolume = 0;
            host.Measure(new Size(800, 600)); host.Arrange(new Rect(0, 0, 800, 600)); host.UpdateLayout();
            foreach (var (size, clean) in new[] { (2, false), (2, true), (8, true) })
            {
                var simulation = CreateWave(size);
                host.SetSimulation(simulation); host.SetBackgroundScene(17, 1);
                var queue = new LivingArcadeGameDojoQueue(simulation.GameDojoQueueSeed);
                var seen = simulation.GameDojoVisibleEnemies();
                var visited = new HashSet<string>(StringComparer.Ordinal);
                Assert.AreEqual(size, seen.Count);
                for (var request = 0; request < size; request++)
                {
                    var visible = simulation.GameDojoVisibleEnemies();
                    var target = queue.Next(visible);
                    if (target is null) break;
                    Assert.IsTrue(visited.Add(target.Id), $"Repeated {target.Id} in the same pass.");
                    var tick = Stopwatch.StartNew();
                    var bitmap = host.CaptureGameDojoFrame(simulation.Snapshot, target.Id, clean)!;
                    var frameMs = tick.Elapsed.TotalMilliseconds;
                    var encoder = new JpegBitmapEncoder { QualityLevel = 84 };
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var frame = new MemoryStream(); encoder.Save(frame);
                    var observation = simulation.ObserveForGameDojo(target, visible);
                    var plan = runtime.DecideAsync(observation, frame.ToArray(), deadline.Token).GetAwaiter().GetResult();
                    tick.Stop();
                    for (var left = tick.Elapsed.TotalSeconds; left > 0; left -= .20)
                        simulation.Advance(Math.Min(.20, left), new());
                    var accepted = plan is { } order && simulation.TryApplyGameDojoOrder(observation, order);
                    if (accepted) applied++;
                    if (request == 0) File.WriteAllBytes(Path.Combine(output, $"wave-{size}-{clean}.jpg"), frame.ToArray());
                    records.Add(new { size, clean, target.Id, target.Role, initialVisible = seen.Count,
                        frameMs, latencyMs = tick.Elapsed.TotalMilliseconds, valid = plan is not null, accepted,
                        first = plan?.First.ToString(), second = plan?.Second.ToString() });
                }
            }
        });
        await runtime.DisposeAsync();
        var modelStopped = OwnedProcessRegistry.Shared.GetSnapshot().All(process => process.Pid != modelProcess.Pid);
        File.WriteAllLines(Path.Combine(output, "live-wave-engine.log"), engineLog);
        await File.WriteAllTextAsync(Path.Combine(output, "live-wave-probe.json"), JsonSerializer.Serialize(
            new { warmMs = warm.Elapsed.TotalMilliseconds, modelProcess, modelStopped, applied, records },
            LivingArcadeLevelPolicy.JsonOptions), deadline.Token);
        Assert.AreEqual(12, records.Count, "The adapter must reach each member of two small and one dense test pass.");
        Assert.IsTrue(applied >= 9, $"Only {applied} of {records.Count} fresh, valid native decisions reached the simulation.");
        Assert.IsTrue(modelStopped, $"Owned model process {modelProcess.Pid} remained after runtime disposal.");
    }

    private static GameDojoEnemy Candidate(string id, double health, bool boss = false) =>
        new(id, .4, .3, health, health, boss, 0, id, "", "", "", "", "", null, null, null, 0, true);

    private static (LivingArcadeSimulation Simulation, object Shooter, object Ally) FiringRange()
    {
        var simulation = CreateWave(2);
        var actors = (IList)Field("_enemies").GetValue(simulation)!;
        var shooter = actors[0]!;
        var ally = actors[1]!;
        var definition = (LivingArcadeEnemyDefinition)shooter.GetType().GetField("Definition")!.GetValue(shooter)!;
        definition.States[0].ShotCount = 3;
        definition.States[0].ShotSpread = 32;
        SetActor(shooter, "X", .5); SetActor(shooter, "Y", .55); SetActor(shooter, "FireClock", 0d);
        SetActor(ally, "X", .45); SetActor(ally, "Y", .72); SetActor(ally, "FireClock", 100d);
        ((IList)Field("_shots").GetValue(simulation)!).Clear();
        return (simulation, shooter, ally);
    }

    private static void SetActor(object actor, string field, object value) => actor.GetType().GetField(field)!.SetValue(actor, value);

    private static FieldInfo Field(string name) => typeof(LivingArcadeSimulation).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static LivingArcadeSimulation CreateWave(int count)
    {
        var roles = new[] { "Cautious scout", "Cover escort", "Rush attacker", "Flanking guard" };
        var scene = LivingArcadeLevelPolicy.CreateFirst(17) with
        {
            MiniEvents = [],
            EnemyTypes = roles.Select((role, i) => new LivingArcadeEnemyDefinition { Id = "unit" + i,
                TitleEn = role, Health = 7 + i * 7, Speed = .05, Color = i % 2 == 0 ? "#BC4E59" : "#E2AA63",
                Behavior = new(role, i % 2 == 0 ? "Change lane; avoid shots" : "Close distance on the player",
                    "Back away", "Keep to your side of the road"),
                States = [new() { ShotInterval = 2.5, ForwardSpeed = 1 }] }).ToList(),
            Waves = Enumerable.Range(0, count).Select(i => new LivingArcadeWave { At = 1 + .16 * (i / 4),
                EnemyId = "unit" + (i % 4), Count = 1, X = .14 + .22 * (i % 4) + .05 * (i / 4) }).ToList()
        };
        var simulation = new LivingArcadeSimulation(scene, new());
        for (var slice = 0; slice < 12; slice++) simulation.Advance(.25, new());
        return simulation;
    }
}
