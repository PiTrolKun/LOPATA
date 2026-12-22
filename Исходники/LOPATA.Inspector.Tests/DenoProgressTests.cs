using Lopata.PcInspector;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lopata.Inspector.Tests;

[TestClass]
public sealed class DenoProgressTests
{
    [TestMethod]
    public async Task JournalRetainsTheDelayWhenTheUserLaterStopsTheAttempt()
    {
        var root = Directory.CreateTempSubdirectory("lopata-deno-delay-");
        try
        {
            var store = new InspectorStore(root.FullName);
            store.InitializeState();
            var observer = new InspectorObserver(store, (_, _) => true);
            var position = new InspectorDenoProgress(2, 2, 2, 3, 10, 50, 300);
            var item = new InspectorEvent
            {
                OperationId = "test-deno", AttemptId = Guid.NewGuid(), Engine = "SongClip.Deno",
                Stage = "generating", Kind = InspectorEventKind.Progress,
                DenoProgress = position, Detail = position.JournalDetail()
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var run = observer.RunAsync(DateTimeOffset.UtcNow, timeout.Token);
            try
            {
                Assert.IsTrue(store.Publish(item with { TimestampUtc = DateTimeOffset.UtcNow }));
                while (store.ReadReport().Notices.Length == 0) await Task.Delay(50, timeout.Token);
                Assert.IsTrue(store.Publish(item with { Id = Guid.NewGuid(), TimestampUtc = DateTimeOffset.UtcNow,
                    Kind = InspectorEventKind.AttemptFinished, Outcome = InspectorOutcome.Cancelled }));
                while (store.ReadReport().Events.Count(e => e.OperationId == item.OperationId) < 2)
                    await Task.Delay(50, timeout.Token);
            }
            finally
            {
                store.RequestStop();
                await run;
            }
            var events = store.ReadReport().Events.Where(e => e.OperationId == item.OperationId).ToArray();
            Assert.IsTrue(events.Any(e => e.Kind == InspectorEventKind.Progress && e.DenoProgress == position));
            Assert.IsTrue(events.Any(e => e.Outcome == InspectorOutcome.Cancelled));
            Assert.IsFalse(events.Any(e => e.Outcome == InspectorOutcome.OutOfVideoMemory));
            Assert.AreEqual(1, store.ReadReport().Notices.Count(n => n.Code == "deno_delay"));
        }
        finally { root.Delete(recursive: true); }
    }

    [TestMethod]
    public void DenoUpdatesReplaceLoadingStageAndOnlyExplicitLiveDelaysQualify()
    {
        var start = new InspectorEvent { Engine = "SongClip.Deno", Stage = "model_loading",
            Kind = InspectorEventKind.ProcessStarted, OperationId = "test" };
        var attempt = new ObservedAttempt(start);
        var progress = start with { Kind = InspectorEventKind.Progress, Stage = "generating",
            DenoProgress = new(2, 2, 1, 3, 5, 50), Width = 2048, Height = 1152 };
        attempt.Update(progress);
        Assert.AreEqual("generating", attempt.Item.Stage);
        Assert.IsTrue(attempt.ProgressObserved);
        Assert.IsFalse(InspectorObserver.IsDenoDelay(progress));
        var warning = progress with { DenoProgress = progress.DenoProgress! with { IdleSeconds = 300 } };
        Assert.IsTrue(InspectorObserver.IsDenoDelay(warning));
        Assert.AreEqual("step 1/3 scene=2 pass=2 blocks=5/50 idleSeconds=0", progress.DenoProgress!.JournalDetail());
        Assert.AreEqual("delay 1/3 scene=2 pass=2 blocks=5/50 idleSeconds=300", warning.DenoProgress!.JournalDetail());
        Assert.IsFalse(InspectorObserver.IsDenoDelay(warning with { Engine = "OtherEngine" }));
        Assert.IsFalse(InspectorObserver.IsDenoDelay(warning with { Stage = "paused" }));
        Assert.IsFalse(InspectorObserver.IsDenoDelay(warning with { Kind = InspectorEventKind.AttemptFinished,
            Outcome = InspectorOutcome.Cancelled }));
        Assert.IsFalse(InspectorDiagnostics.IsFailure(warning.Outcome));
        attempt.Update(warning with { Stage = "paused" });
        Assert.IsFalse(attempt.Active);
        StringAssert.Contains(InspectorMessages.Get("deno_delay", null, null, false, true), "журнале");
        StringAssert.Contains(InspectorMessages.Get("deno_delay", null, null, false, false), "generation log");
    }
}
