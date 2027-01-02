using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.Reports;
using static AIHub.Models.BackgroundOperationPhase;
using static AIHub.Services.Reports.ReportFlags;

namespace AIHub.Tests;

[TestClass,DoNotParallelize]
public sealed class ImmediateReportTests
{
    private static readonly DateTimeOffset StartTime = new(2027,1,1,12,0,0,TimeSpan.Zero);
    private static readonly ReportTransition Begin = new("song-key","song",true,Running,0,Engine:"ACE");
    [TestMethod]
    public void NormalWorkspaceRecoveryKeepsReportsAvailableOnlyForInteractiveSessions()
    {
        Assert.IsTrue(ReportCenter.IsReportSession([]));
        Assert.IsTrue(ReportCenter.IsReportSession(["--background"]));
        Assert.IsTrue(ReportCenter.IsReportSession(["--recover-session"]));
        Assert.IsTrue(ReportCenter.IsReportSession(["--background","--recover-session"]));
        Assert.IsFalse(ReportCenter.IsReportSession(["--recover-safe"]));
        Assert.IsFalse(ReportCenter.IsReportSession(["--recover-session","--dictation-worker"]));
        Assert.IsFalse(ReportCenter.IsReportSession(["--recover-session","--recover-safe"]));
        Assert.IsFalse(ReportCenter.IsReportSession(["--unknown"]));
    }

    private static BackgroundOperationState Song() => new()
    {
        Kind="music.generate", Title="PRIVATE_TITLE", Project="PRIVATE_PROJECT",
        Input=JsonSerializer.SerializeToElement(new { IsAce=true, Lyrics="PRIVATE_LYRICS" })
    };

    private static BackgroundOperationState Park(BackgroundOperationState s) => s with
    {
        Phase=Waiting, RequiresDecision=true, ElapsedSeconds=103, InspectorAttempts=s.InspectorAttempts+1,
        Detail="PRIVATE_DETAIL", LastInspectorFailure=new()
        {
            OperationId=s.Id, Attempt=s.InspectorAttempts+1, Outcome=Lopata.Inspector.InspectorOutcome.Failure
        }
    };

    [TestMethod]
    [DataRow(Completed,"resolved_ok")]
    [DataRow(Failed,"resolved_failed")]
    [DataRow(Canceled,"resolved_unknown")]
    public async Task ResumableErrorIsSentBeforeRetryAndResolvedOnceAcrossRestart(BackgroundOperationPhase end,string outcome)
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-incident-");
        try
        {
            var song = Song();
            var wait = Park(song);
            var evidence = wait with { Phase=Running, RequiresDecision=false };
            using (var c = Open(temp))
            {
                c.RunDeliveryLoop();
                Assert.IsTrue(await c.SaveAsync(All,""));
                c.Observe(ReportTransition.Read(null,song)!);
                c.Observe(ReportTransition.Read(song,evidence)!);
                c.Observe(ReportTransition.Read(evidence,wait)!);
                await WaitForHistory(c,1);
                var body = _sent.Single();
                Assert.IsFalse(body.Contains("PRIVATE") || body.Contains(song.Id) ||
                    body.Contains(ReportTransition.LocalKey(song.Id)) || body.Contains(wait.LastInspectorFailure!.Id.ToString("N")));
                using var first = JsonDocument.Parse(body);
                var packet = first.RootElement;
                Assert.AreEqual(1,packet.GetProperty("usage").GetProperty("song").GetInt32());
                Assert.IsFalse(packet.TryGetProperty("timings",out _) || packet.TryGetProperty("performance",out _));
                var issue = packet.GetProperty("errors").EnumerateArray().Single();
                Assert.AreEqual("pending",issue.GetProperty("recovery").GetString());
                Assert.AreEqual("OTHER",issue.GetProperty("code").GetString());
                Assert.AreEqual(1,issue.GetProperty("count").GetInt32());
            }

            using var next = Open(temp);
            next.RunDeliveryLoop();
            next.Observe(ReportTransition.Read(evidence,wait)!);
            var run = wait with { Phase=Running, RequiresDecision=false };
            next.Observe(ReportTransition.Read(wait,run)!);
            await next.DrainAsync();
            Assert.AreEqual(1,_sent.Count);
            var final = ReportTransition.Read(run,run with { Phase=end, ElapsedSeconds=110 })!;
            next.Observe(final);
            next.Observe(final);
            await WaitForHistory(next,2);
            using var last = JsonDocument.Parse(_sent.Last());
            var result = last.RootElement;
            Assert.IsFalse(result.TryGetProperty("usage",out _));
            var resolution = result.GetProperty("errors").EnumerateArray().Single();
            Assert.AreEqual(outcome,resolution.GetProperty("recovery").GetString());
            Assert.AreEqual(1,resolution.GetProperty("count").GetInt32());
            Assert.AreEqual(1,result.GetProperty("performance")[0].GetProperty("jobs").GetInt32());
            Assert.IsTrue(result.GetProperty("timings")[0].GetProperty("hadPause").GetBoolean());
            Assert.AreEqual(110,result.GetProperty("timings")[0].GetProperty("activeSec").GetInt32());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void ConsentOnRetryNeverBackfillsPreviousAttemptOrRepeatsUsage()
    {
        var ledger = new ReportLedger();
        var song = Song();
        void Observe(BackgroundOperationState? old, BackgroundOperationState s)
        {
            if (ReportTransition.Read(old,s) is { } e) ledger.Apply(e,StartTime,ReportCenter.ExampleEnvironment);
            ledger.SealReady(StartTime);
        }
        ledger.Change(Performance | Timings | Usage,"");
        Observe(null,song);
        var wait = Park(song);
        Observe(song,wait);
        ledger.Change(All,"");
        Observe(song,wait);
        var retry = wait with { Phase=Running, RequiresDecision=false };
        Observe(wait,retry);
        Observe(retry,wait);
        Assert.IsEmpty(ledger.Queue);
        Observe(wait,retry);
        var second = Park(retry);
        Observe(retry,second);
        Observe(retry,second);
        Assert.AreEqual(1,ledger.Queue.Count);
        Assert.AreEqual(1,ledger.Jobs.Single().Value.PendingIssues.Count);
        var run = second with { Phase=Running, RequiresDecision=false };
        Observe(second,run);
        Observe(run,Park(run));
        Assert.AreEqual(2,ledger.Queue.Count);
        Assert.AreEqual(2,ledger.Jobs.Single().Value.PendingIssues.Count);
        Assert.IsFalse(ledger.Queue.Last().Body.Contains("usage"));
        ledger.Change(Timings,"");
        Assert.IsEmpty(ledger.Queue);
        Assert.IsEmpty(ledger.Jobs.Single().Value.PendingIssues);
        ledger.Change(All,"");
        Observe(run,run with { Phase=Completed });
        Assert.IsFalse(ledger.Queue.Single().Body.Contains("errors"));
    }

    [TestMethod]
    public void AWaitByItselfOrAnUnrelatedDiagnosisNeverOpensAnIncident()
    {
        var song = Song();
        var wait = Park(song);
        var issue = wait.LastInspectorFailure!;
        foreach (var other in new[] {
            wait with { RequiresDecision=false }, wait with { UserPaused=true },
            wait with { ManualStopRequested=true }, wait with { ManuallyStopped=true },
            wait with { LastInspectorFailure=null }, wait with { Phase=Paused },
            wait with { LastInspectorFailure=issue with { OperationId="another" } },
            wait with { LastInspectorFailure=issue with { Attempt=2 } },
            wait with { LastInspectorFailure=issue with { InMemoryOnly=true } },
            wait with { LastInspectorFailure=issue with { Outcome=Lopata.Inspector.InspectorOutcome.Unknown } }
        }) Assert.IsNull(ReportTransition.Read(song,other)?.Failure);
        Assert.IsNull(ReportTransition.Read(song,wait with { Private=true }));
    }

    [TestMethod]
    public void ErrorsOnlyReportsEvenIfProcessClosesWhileUserIsDeciding()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-retry-");
        try
        {
            var store = new ReportStore(temp.FullName);
            var ledger = new ReportLedger();
            var song = Song();
            var wait = Park(song);
            var now = StartTime;
            ledger.Change(Errors,"");
            void Step(BackgroundOperationState? old, BackgroundOperationState next)
            {
                if (ReportTransition.Read(old,next) is { } e) ledger.Apply(e,now,ReportCenter.ExampleEnvironment);
                ledger.SealReady(now);
            }
            Step(null,song);
            Step(song,wait);
            var first = ledger.Queue.Single();
            Assert.AreEqual(Errors,first.Flags);
            store.Write(ledger);
            ledger = store.Read();
            ledger.Reconcile(ReportEvents.Checkpoints([wait]),now,ReportCenter.ExampleEnvironment);
            Step(null,wait);
            Step(song,wait);
            Assert.AreEqual(first,ledger.Queue.Single());
            var retry = wait with { Phase=Running, RequiresDecision=false };
            Step(wait,retry);
            Step(retry,retry with { Phase=Completed });
            Assert.AreEqual(2,ledger.Queue.Count);
            Assert.AreEqual(Errors,ledger.Queue.Last().Flags);
            StringAssert.Contains(ledger.Queue.Last().Body,"resolved_ok");
            Assert.IsEmpty(ledger.Jobs);
        }
        finally { temp.Delete(true); }
    }

    private readonly ConcurrentQueue<string> _sent = new();
    private int _minutes;
    private DateTimeOffset Now() => StartTime.AddMinutes(Volatile.Read(ref _minutes));
    private Task<string> Reply(string body,CancellationToken _)
    {
        _sent.Enqueue(body);
        using var doc = JsonDocument.Parse(body);
        return Task.FromResult(JsonSerializer.Serialize(new {ok=true,id=doc.RootElement.GetProperty("packetId").GetString()}));
    }
    private ReportCenter Open(DirectoryInfo temp, ReportExchange? send = null,bool demo = false)
        => new(temp.FullName,ReportCenter.ExampleEnvironment,send ?? Reply,() => true,Now,demo);

    private static async Task WaitForHistory(ReportCenter c,int count)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (c.History().Length < count) await Task.Delay(10,timeout.Token);
        await c.DrainAsync();
        Assert.AreEqual(count,c.History().Length);
    }

    [TestMethod]
    [DataRow(Completed,"ok")]
    [DataRow(Failed,"failed")]
    [DataRow(Canceled,"canceled")]
    public async Task OneDurablePacketWhenWorkEnds(BackgroundOperationPhase phase,string expected)
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-immediate-");
        try
        {
            using var c = Open(temp);
            c.RunDeliveryLoop();
            c.RunDeliveryLoop();
            Assert.IsTrue(await c.SaveAsync(All,""));
            c.Observe(Begin);
            c.Observe(Begin with { Start=false,Phase=Paused,Paused=true,Elapsed=5 });
            c.Observe(Begin with { Start=false,Elapsed=5 });
            await c.DrainAsync();
            var state = new ReportStore(temp.FullName).Read();
            Assert.IsEmpty(state.Queue);
            Assert.AreEqual(1,state.Current!.Usage["song"]);
            Assert.IsEmpty(_sent);
            c.Observe(Begin with { Start=false,Phase=phase,Elapsed=15 });
            await WaitForHistory(c,1);
            Assert.IsEmpty(c.Preview());
            using var doc = JsonDocument.Parse(_sent.Single());
            var root = doc.RootElement;
            Assert.AreEqual(1,root.GetProperty("usage").GetProperty("song").GetInt32());
            Assert.AreEqual("ACE",root.GetProperty("performance")[0].GetProperty("engine").GetString());
            Assert.AreEqual(expected,root.GetProperty("performance")[0].GetProperty("result").GetString());
            Assert.AreEqual(15,root.GetProperty("timings")[0].GetProperty("activeSec").GetInt32());
            Assert.IsTrue(root.GetProperty("timings")[0].GetProperty("hadPause").GetBoolean());
            Assert.AreEqual(phase == Failed,root.TryGetProperty("errors",out _));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task StartOnlyConsentDoesNotDuplicateOnResumeOrCompletion()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-start-");
        try
        {
            using var c = Open(temp);
            Assert.IsTrue(await c.SaveAsync(Usage,""));
            c.RunDeliveryLoop();
            c.Observe(Begin);
            await WaitForHistory(c,1);
            c.Observe(Begin with { Start=false,Phase=Paused });
            c.Observe(Begin with { Start=false });
            c.Observe(Begin with { Start=false,Phase=Completed,Elapsed=12 });
            await c.DrainAsync();
            Assert.IsEmpty(c.Preview());
            Assert.AreEqual(1,_sent.Count);
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task StartupFlushesPreviousDraftAndBacklogWithoutWaitingForNextDay()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-backlog-");
        try
        {
            string[] pending;
            using (var old = Open(temp))
            {
                Assert.IsTrue(await old.SaveAsync(Usage,""));
                old.Observe(Begin);
                old.Post(l => l.Seal(Now()));
                old.Observe(Begin with { Key="new" });
                await old.DrainAsync();
                pending = old.Preview();
                Assert.AreEqual(2,pending.Length);
                Assert.IsEmpty(_sent);
            }
            using var c = Open(temp);
            c.RunDeliveryLoop();
            await WaitForHistory(c,2);
            CollectionAssert.AreEqual(pending,_sent.ToArray());
            Assert.IsEmpty(c.Preview());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task NewWorkBypassesDelayedRetryAndRetryKeepsOriginalBytes()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-retry-");
        try
        {
            using var c = Open(temp,(body,token) =>
            {
                if (!_sent.IsEmpty) return Reply(body,token);
                _sent.Enqueue(body);
                return Task.FromResult("""{"ok":false,"error":"retry"}""");
            });
            Assert.IsTrue(await c.SaveAsync(Usage,""));
            c.RunDeliveryLoop();
            c.Observe(Begin);
            await WaitForHistory(c,1);
            Assert.AreEqual(ReportActivity.Retry,c.History()[0].Result);
            string first = c.Preview().Single();
            c.Observe(Begin with { Key="second" });
            await WaitForHistory(c,2);
            Assert.AreEqual(first,c.Preview().Single());
            Assert.AreNotEqual(first,_sent.Last());
            Volatile.Write(ref _minutes,15);
            Assert.IsTrue(await c.SaveAsync(Usage,""));
            await WaitForHistory(c,3);
            Assert.AreEqual(first,_sent.Last());
            Assert.IsEmpty(c.Preview());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task ClosingFlushesAcceptedCompletionWhileFirstRequestHasNoReply()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-last-write-");
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var c = Open(temp,async (_,token) =>
            {
                started.TrySetResult();
                await Task.Delay(TimeSpan.FromMinutes(1),token);
                return "";
            }))
            {
                Assert.IsTrue(await c.SaveAsync(Usage|Timings,""));
                c.RunDeliveryLoop();
                c.Observe(Begin);
                c.Observe(Begin with { Start=false,Phase=Completed,Elapsed=10 });
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                c.Observe(Begin with { Key="last" });
                await c.DrainAsync();
                // Leave the terminal write queued behind a short local operation.
                c.Post(_ => Thread.Sleep(25));
                c.Observe(Begin with { Key="last",Start=false,Phase=Completed,Elapsed=20 });
            }
            var saved = new ReportStore(temp.FullName).Read();
            Assert.IsEmpty(saved.Jobs);
            Assert.AreEqual(2,saved.Queue.Count);
            using var doc = JsonDocument.Parse(saved.Queue[1].Body);
            Assert.AreEqual(20,doc.RootElement.GetProperty("timings")[0].GetProperty("activeSec").GetInt32());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task UnchangedDecisionKeepsRunningTransferAndFollowingCompletion()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-reapply-");
        try
        {
            var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var c = Open(temp,async (body,token) =>
            {
                started.TrySetResult(token);
                await release.Task.WaitAsync(token);
                return await Reply(body,token);
            });
            c.RunDeliveryLoop();
            Assert.IsTrue(await c.SaveAsync(All,"test"));
            c.Observe(Begin);
            c.Observe(Begin with { Start=false,Phase=Completed,Elapsed=10 });
            var request = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            c.Observe(Begin with { Key="next" });
            await c.DrainAsync();
            var same = c.SaveAsync(All," test ");
            c.Observe(Begin with { Key="next",Start=false,Phase=Completed,Elapsed=20 });
            Assert.IsTrue(await same);
            Assert.IsFalse(request.IsCancellationRequested);
            release.TrySetResult();
            await WaitForHistory(c,2);
            Assert.AreEqual(2,_sent.Count);
            Assert.IsEmpty(c.Preview());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task RemovingTimingsSendsOnlyRemainingUsageWithoutAnotherEvent()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-restrict-");
        try
        {
            using var c = Open(temp);
            c.RunDeliveryLoop();
            Assert.IsTrue(await c.SaveAsync(None,""));
            Assert.IsTrue(new ReportStore(temp.FullName).Read().Choice.Decided);
            Assert.IsTrue(await c.SaveAsync(Usage|Timings,""));
            c.Observe(Begin);
            await c.DrainAsync();
            Assert.IsEmpty(_sent);
            Assert.IsTrue(await c.SaveAsync(Usage,""));
            await WaitForHistory(c,1);
            Assert.AreEqual(Usage,c.History().Single().Flags);
            using var doc = JsonDocument.Parse(_sent.Single());
            Assert.AreEqual(1,doc.RootElement.GetProperty("usage").GetProperty("song").GetInt32());
            Assert.IsFalse(doc.RootElement.TryGetProperty("timings",out _));
            c.Observe(Begin with { Start=false,Phase=Completed,Elapsed=15 });
            await c.DrainAsync();
            Assert.IsEmpty(c.Preview());
            Assert.AreEqual(1,_sent.Count);
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public async Task DemoAndRefusalDoNotStartTransfers()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-no-send-");
        try
        {
            using (var demo = Open(temp,demo:true))
            {
                Assert.IsTrue(await demo.SaveAsync(Usage,""));
                demo.RunDeliveryLoop();
                demo.Observe(Begin);
                await demo.DrainAsync();
                Assert.IsEmpty(new ReportStore(temp.FullName).Read().Queue);
                Assert.IsTrue(await demo.SaveAsync(None,""));
            }
            using var c = Open(temp);
            c.RunDeliveryLoop();
            c.Observe(Begin);
            await c.DrainAsync();
            Assert.IsEmpty(c.Preview());
            Assert.IsEmpty(_sent);
        }
        finally { temp.Delete(true); }
    }
}
