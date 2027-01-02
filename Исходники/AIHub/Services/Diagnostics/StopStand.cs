using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.Diagnostics;

// No shared scheduler, models, real projects or external processes. The child waits on a private stdin pipe.
internal static class StopStand
{
    internal const string Code = "STOP-01@1";
    internal const string FixtureHash = "7DD816B2A2D407D4B9C1AED0961DB11E1AFFF30E5EC4B8471A2EAF2D919E0E96";
    private const string Kind = "diagnostics.stop";
    private const string Fixture = """{"paused":4,"selected":2,"done":[1,2],"next":3}""";

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("StopFixture");
        run.Hash("stop", StandRecipe.Hash(Encoding.UTF8.GetBytes(Fixture)));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        var fixture = JsonSerializer.Deserialize<JsonElement>(Fixture);
        var store = new BackgroundOperationStore(Path.Combine(run.Folder, "stop", "operation.json"));
        var inputs = Enumerable.Range(0, fixture.GetProperty("paused").GetInt32()).Select(index =>
            new BackgroundOperationState { Kind = Kind, Title = Code, Private = true, UserPaused = true,
                Phase = BackgroundOperationPhase.Paused, Checkpoint = fixture, Input = JsonSerializer.SerializeToElement(index) }).ToArray();
        foreach (var input in inputs) store.Operation(input.Id).Save(input);
        using var registry = new OwnedProcessRegistry();
        var controller = new BackgroundOperationController(store);
        controller.Load();
        run.Pass("StopFixture");

        run.Begin("StopWorkers");
        using var worker = registry.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "/d", "/c", "more.com" }
        }, Code);
        var timer = Stopwatch.StartNew();
        int[] descendants;
        while ((descendants = registry.GetResourceProcessIds().Where(pid => pid != Environment.ProcessId && pid != worker.Id).ToArray()).Length == 0)
        {
            if (worker.HasExited || timer.Elapsed > TimeSpan.FromSeconds(5)) run.Fail("Mismatch");
            await Task.Delay(20, token);
        }
        var plan = BackgroundEmergencyStop.Capture(controller, registry);
        run.Metric("firstPlan", plan.Tasks.Count);
        if (plan.Tasks.Count != 4 || plan.Workers.Count != 1) run.Fail("Mismatch");
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, plan, () => Task.CompletedTask, token);
        var second = BackgroundEmergencyStop.Capture(controller, registry);
        run.Metric("secondPlan", second.Tasks.Count);
        run.Metric("workersLeft", second.Workers.Count);
        if (!worker.HasExited || second.Tasks.Count != 0 || second.Workers.Count != 0 || controller.BlocksNewWork)
            run.Fail("Mismatch");
        await BackgroundEmergencyStop.ExecuteAsync(controller, registry, second, () => Task.CompletedTask, token);
        run.Pass("StopWorkers");

        run.Begin("StopResume");
        controller.CheckpointForExit();
        var selected = inputs[fixture.GetProperty("selected").GetInt32()];
        controller = new BackgroundOperationController(store);
        var resumed = 0;
        controller.Register(Kind, (state, ct) => controller.RunAsync(state, _ =>
        {
            if (state.Id != selected.Id || state.Checkpoint is not { } checkpoint ||
                !JsonElement.DeepEquals(fixture, checkpoint) || !JsonElement.DeepEquals(state.Input, selected.Input)) run.Fail("Mismatch");
            return Task.FromResult(++resumed);
        }, () => Task.CompletedTask, ct));
        controller.Load();
        controller.SetCountdown(true);
        await controller.ResumeAsync(token);
        if (resumed != 0 || controller.StoppedFor(Kind).Count != 4 || controller.PendingOperations.Count != 0) run.Fail("Mismatch");
        var fresh = new BackgroundOperationState { Kind = Kind, Title = Code, Private = true, Input = fixture };
        if (await controller.RunAsync(fresh, _ => Task.FromResult(42), () => Task.CompletedTask, token) != 42) run.Fail("Mismatch");
        await controller.ResumeAsync(selected.Id, token);
        var remaining = controller.StoppedFor(Kind);
        run.Metric("resumed", resumed);
        run.Metric("remaining", remaining.Count);
        if (resumed != 1 || remaining.Count != 3 || remaining.Any(job => job.Id == selected.Id) || controller.BlocksNewWork)
            run.Fail("Mismatch");
        run.Pass("StopResume");
    }
}
