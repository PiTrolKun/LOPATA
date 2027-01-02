using System.Text.Json;
using AIHub.Models;
using AIHub.Services.Reports;
using static AIHub.Models.BackgroundOperationPhase;
using static AIHub.Services.Reports.ReportFlags;
using static AIHub.Services.Reports.ReportWork;

namespace AIHub.Tests;

[TestClass]
public sealed class ReportLifecycleTests
{
    private static readonly DateTimeOffset Now = new(2027,1,2,12,0,0,TimeSpan.Zero);
    private static readonly ReportEnvironment Env = ReportCenter.ExampleEnvironment;
    private static BackgroundOperationState State() => new() { Kind="song.clip.h3_music_context", Title="PRIVATE_TITLE" };

    [TestMethod]
    public void NoStopFromBeforeConsentOrAcrossWithdrawal()
    {
        var ledger = new ReportLedger();
        var e = ReportTransition.Read(null,State())!;
        void Fail() => ledger.StopIssue(e.Key,e.Tool,"STOP_CHILD","ok",Now,Env);
        ledger.Change(Errors,"");
        Fail();
        Assert.IsNull(ledger.Current);
        ledger.Apply(e,Now,Env);
        ledger.StopIssue(e.Key,e.Tool,"STOP_TIMEOUT","failed",Now,Env);
        ledger.Change(None,"");
        ledger.Change(Errors,"");
        Fail();
        Assert.IsNull(ledger.Current);
        ledger.Change(Timings,"");
        ledger.Apply(e,Now,Env);
        ledger.Change(Errors | Timings,"");
        Fail();
        Assert.AreEqual(0,ledger.Current!.Errors.Count);
    }

    [TestMethod]
    [DataRow(true,true,"ok")]
    [DataRow(true,false,"unknown")]
    [DataRow(false,false,"unknown")]
    public void DeferredStopReconcilesOnce(bool found,bool stopped,string recovery)
    {
        var state = State();
        var e = ReportTransition.Read(null,state)!;
        var ledger = new ReportLedger();
        ledger.Change(Errors,"");
        ledger.Apply(e,Now,Env);
        ledger.StopIssue(e.Key,e.Tool,"STOP_TIMEOUT","failed",Now,Env);
        ledger.StopIssue(e.Key,e.Tool,"STOP_SAVE","failed",Now,Env);
        Assert.IsEmpty(ledger.Current!.Errors);
        ledger = Restart(ledger);
        var snapshot = ReportEvents.Checkpoints(found
            ? [state with { Phase=Paused, ManuallyStopped=stopped, ManualStopRequested=!stopped }] : []);
        ledger.Reconcile(snapshot,Now,Env);
        ledger.Reconcile(snapshot,Now,Env);
        ledger.StopIssue(e.Key,e.Tool,"STOP_CHILD","ok",Now,Env);
        Assert.AreEqual(new ReportIssue("clip","stop","STOP_TIMEOUT",recovery),ledger.Current!.Errors.Single());
        Assert.AreEqual(found,ledger.Jobs.ContainsKey(e.Key));
        if (found)
        {
            ledger.Apply(e with { Start=false },Now,Env);
            ledger.StopIssue(e.Key,e.Tool,"STOP_SAVE","ok",Now,Env);
            Assert.AreEqual(2,ledger.Current.Errors.Count);
        }
    }

    [TestMethod]
    public void ForcedChildAndSuccessfulCheckpointAreOneRecovery()
    {
        var e = ReportTransition.Read(null,State())!;
        var ledger = new ReportLedger();
        ledger.Change(Errors,"");
        ledger.Apply(e,Now,Env);
        ledger.StopIssue(e.Key,e.Tool,"STOP_LOCK","failed",Now,Env);
        ledger.Apply(e with { Phase=Paused, Start=false },Now,Env);
        ledger.StopIssue(e.Key,e.Tool,"STOP_CHILD","ok",Now,Env);
        Assert.AreEqual(new ReportIssue("clip","stop","STOP_LOCK","ok"),ledger.Current!.Errors.Single());
    }

    [TestMethod]
    public void OnlyExecutionIntervalsAreMeasuredAcrossWaitRetryAndRestart()
    {
        var state = State();
        var e = ReportTransition.Read(null,state)!;
        var ledger = new ReportLedger();
        ledger.Change(Timings|Performance|Usage,"");
        ledger.Apply(e,Now,Env);
        void Mark(ReportWork step,double elapsed) => ReportEvents.Measure(ledger,e.Key,step,elapsed);
        Mark(Begin,1);
        Mark(ReportWork.Waiting,1);
        Mark(Begin,21);
        Mark(End,61);
        Mark(End,67); // Duplicate callback cannot add work twice.
        Mark(Begin,77);
        ledger = Restart(ledger);
        ledger.Reconcile(ReportEvents.Checkpoints([state with {Phase=BackgroundOperationPhase.Waiting,ElapsedSeconds=82}]),Now,Env);
        ledger.Apply(e with { Start=false, Elapsed=82 },Now,Env);
        Mark(Begin,112);
        Mark(End,127);
        ledger.Apply(e with { Start=false, Phase=Completed, Elapsed=140 },Now,Env);
        Assert.AreEqual(60d,ledger.Current!.Timings.Single().ActiveSec);
        Assert.IsTrue(ledger.Current.Timings.Single().HadPause);
        Assert.AreEqual(60d,ledger.Current.Performance.Single().ActiveSec);
        Assert.AreEqual(1,ledger.Current.Usage["clip"]);
        Assert.IsFalse(ledger.Current.Body().Contains(state.Title,StringComparison.Ordinal));
    }

    [TestMethod]
    public void BlockedStorageAndPrivateOperationsProduceNoTiming()
    {
        var state = State();
        var old = State() with { Private=true };
        Assert.IsNull(ReportTransition.Read(null,old));
        Assert.IsNull(ReportTransition.Read(old,old with { Private=false }));
        Assert.IsEmpty(ReportEvents.Checkpoints([old]));
        var e = ReportTransition.Read(old,state)!;
        Assert.IsTrue(e.Start);
        var ledger = new ReportLedger();
        ledger.Change(Timings|Performance,"");
        ledger.Apply(e,Now,Env);
        ReportEvents.Measure(ledger,e.Key,Begin,0);
        ReportEvents.Measure(ledger,e.Key,ReportWork.Waiting,0);
        ReportEvents.Measure(ledger,e.Key,End,50);
        ledger.Apply(e with { Start=false, Phase=Canceled, Elapsed=50 },Now,Env);
        Assert.AreEqual(None,ledger.Current!.Flags);
        Assert.IsEmpty(ledger.Jobs);
    }

    [TestMethod]
    [DataRow("video.preparation.concept","video_prepare")]
    [DataRow("video.preparation.world_card","video_prepare")]
    [DataRow("video.preparation.reference_prompts","video_prepare")]
    [DataRow("image_generation.professional.selection","pro_image")]
    [DataRow("game.living_arcade.generate","game")]
    [DataRow("game-sounds","audio")]
    [DataRow("visual-constructor.gemma","code")]
    [DataRow("chat.let_it_out.warmup",null)]
    [DataRow("song.clip.download",null)]
    public void ScenarioNamesAndServiceFilters(string kind,string? expected)
        => Assert.AreEqual(expected,ReportTransition.ToolFor(kind));

    [TestMethod]
    [DataRow("{\"IsAce\":true}","ACE")]
    [DataRow("{\"IsAce\":false}","other")]
    [DataRow("{\"IsAce\":\"true\"}","other")]
    [DataRow("{\"JobId\":\"ACE\"}","other")]
    [DataRow("null","other")]
    public void MusicEngineRequiresAnExplicitWorkerMarker(string input,string expected)
    {
        var state = State() with { Kind="music.generate", Input=JsonSerializer.Deserialize<JsonElement>(input) };
        var ledger = new ReportLedger();
        ledger.Change(Performance,"");
        ledger.Apply(ReportTransition.Read(null,state)!,Now,Env);
        ledger.Apply(ReportTransition.Read(state,state with { Phase=Completed,ElapsedSeconds=42 })!,Now,Env);
        var metric = ledger.Current!.Performance.Single();
        Assert.AreEqual("song",metric.Tool);
        Assert.AreEqual(expected,metric.Engine);
        Assert.IsFalse(ledger.Current.Body().Contains("IsAce",StringComparison.Ordinal));
    }

    private static ReportLedger Restart(ReportLedger ledger)
        => JsonSerializer.Deserialize<ReportLedger>(JsonSerializer.Serialize(ledger,ReportBatch.Json),ReportBatch.Json)!;
}
