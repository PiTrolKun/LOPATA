using System.Diagnostics;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using Lopata.Inspector;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicWorkerExitTests
{
    [TestMethod]
    public void RetryIsOnlyOfferedForTheCurrentFailure()
    {
        var state = new BackgroundOperationState
        {
            Kind = MusicGenerationRunner.BackgroundKind, Title = "Music", Id = "current",
            Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true, InspectorAttempts = 2,
            LastInspectorFailure = new InspectorEvent { OperationId = "current", Attempt = 2, Outcome = InspectorOutcome.Failure }
        };
        Assert.IsTrue(MusicGenerationSession.WaitingAfterFailure(state));
        Assert.IsFalse(MusicGenerationSession.WaitingAfterFailure(state with { UserPaused = true }));
        Assert.IsFalse(MusicGenerationSession.WaitingAfterFailure(state with { ManualStopRequested = true }));
        Assert.IsFalse(MusicGenerationSession.WaitingAfterFailure(state with { Phase = BackgroundOperationPhase.Paused }));
        Assert.IsFalse(MusicGenerationSession.WaitingAfterFailure(state with { InspectorAttempts = 3 }));
        Assert.IsFalse(MusicGenerationSession.WaitingAfterFailure(state with { Id = "other" }));
        Assert.IsFalse(MusicGenerationSession.WaitingAfterFailure(state with { LastInspectorFailure = null }));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(42)]
    [DataRow(259)]
    public async Task OriginalHandlePreservesFinalStatusWithoutTerminatingAnEmptyJob(int code)
    {
        using var owner = new OwnedProcessRegistry();
        using var job = new WindowsProcessJob();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var worker = owner.Start(new ProcessStartInfo
        {
            FileName = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "/d", "/q" }
        }, "Music.ExitTest");
        job.Assign(worker);
        Assert.Throws<InvalidOperationException>(() => MusicWorkerExit.Read(worker, "Music.ExitTest"));
        worker.StandardInput.WriteLine($"exit {code}");
        worker.StandardInput.Close();
        await worker.WaitForExitAsync(timeout.Token);
        bool forced = false;
        await job.RetireDescendantsAsync(worker.Id, () => forced = true);
        Assert.IsFalse(forced);
        Assert.AreEqual(code, MusicWorkerExit.Read(worker, "Music.ExitTest"));
    }
}
