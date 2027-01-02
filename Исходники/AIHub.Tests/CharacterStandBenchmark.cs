using System.Windows;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class CharacterStandBenchmark
{
    // WPF owns one Application per process. MSTest gives each STA method a
    // different dispatcher, so run all opted-in recipes on the same thread.
    [STATestMethod]
    public void OwnerBenchmarkOptIn()
    {
        var ran = false;
        foreach (var (code, environment) in new[] {
            (CharacterStand.Code, "LOPATA_CHARACTER_STAND_ROOT"),
            (CharacterFitStand.Code, "LOPATA_CHARACTER_FIT_STAND_ROOT"),
            (CharacterPoseStand.Code, "LOPATA_CHARACTER_POSE_STAND_ROOT"),
            (CharacterSketchStand.Code, "LOPATA_CHARACTER_SKETCH_STAND_ROOT"),
            (CharacterContactsStand.Code, "LOPATA_CHARACTER_CONTACTS_STAND_ROOT"),
            (CharacterAdvisorStand.Code, "LOPATA_CHARACTER_ADVISOR_STAND_ROOT") })
        {
            var root = Environment.GetEnvironmentVariable(environment);
            if (string.IsNullOrEmpty(root)) continue;
            Assert.IsTrue(Path.IsPathFullyQualified(root) && Directory.Exists(root), environment);
            var host = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var dispatcher = host.Dispatcher;
            Assert.IsTrue(dispatcher.CheckAccess(), "Run this benchmark in its own test process.");
            var frame = new DispatcherFrame();
            var action = dispatcher.InvokeAsync(() => RunAsync(root, code)).Task.Unwrap();
            _ = action.ContinueWith(_ => dispatcher.InvokeAsync(() => frame.Continue = false), TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            action.GetAwaiter().GetResult();
            ran = true;
        }
        if (!ran) Assert.Inconclusive("Manual 3D stand only.");
    }

    private static async Task RunAsync(string root, string code)
    {
        await EngineSetService.Shared.InitializeForRunAsync();
        var history = Path.Combine(root, "history");
        using var settings = StandServiceTests.OwnerAudit();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(root, "audit"), ComponentAudit.Enabled);
        var result = await StandService.RunAtAsync(code, "", 1,
            new Progress<StandProgress>(p => Console.WriteLine($"{p.Step} {p.Value:P0}")),
            default, history, Path.Combine(root, "scratch"));
        var exported = Path.Combine(root, result.FileName);
        await StandJournal.ExportAsync(history, result, exported, default);
        Console.WriteLine(exported);
        Assert.AreEqual("passed", result.Status, $"{result.Reason} / {result.Step}");
        Assert.IsTrue(File.Exists(exported));
        Assert.IsFalse(Directory.Exists(Path.Combine(root, "scratch", result.RunId)));
    }
}
