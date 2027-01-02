using System.Text.Json;
using AIHub.Models;
using AIHub.Services.Reports;
using static AIHub.Models.BackgroundOperationPhase;
using static AIHub.Services.Reports.ReportFlags;

namespace AIHub.Tests;

[TestClass]
public sealed class ReportLyricsSyncTests
{
    private static readonly DateTimeOffset Now = new(2027,1,3,12,0,0,TimeSpan.Zero);
    private static readonly ReportEnvironment Env = ReportCenter.ExampleEnvironment;
    private static readonly ReportTransition Begin = new(ReportTransition.LocalKey("private-session"),"song",true,Running,0,Engine:"ACE");
    private static readonly string Evidence = ReportTransition.LocalKey("private-inspector-event");

    private static ReportLedger Start(ReportFlags consent,ReportTransition? start = null)
    {
        var ledger = new ReportLedger();
        ledger.Change(consent,"");
        ledger.Apply(start ?? Begin,Now,Env);
        return ledger;
    }

    [TestMethod]
    [DataRow(true,"resolved_ok")]
    [DataRow(false,"resolved_failed")]
    [DataRow(null,"resolved_unknown")]
    public void ActualKaraokeOutcomeIsIndependentOfSuccessfulSong(bool? synchronized,string expected)
    {
        var ledger = Start(All);
        ledger.LyricsFailed(Begin.Key,7,"EXIT",Evidence,Now,Env);
        ledger.SealReady(Now);
        using var first = JsonDocument.Parse(ledger.Queue.Single().Body);
        var issue = first.RootElement.GetProperty("errors").EnumerateArray().Single();
        Assert.AreEqual("lyrics_sync",issue.GetProperty("stage").GetString());
        Assert.AreEqual("pending",issue.GetProperty("recovery").GetString());
        Assert.AreEqual("EXIT",issue.GetProperty("code").GetString());
        Assert.AreEqual(1,issue.GetProperty("count").GetInt32());
        Assert.IsFalse(first.RootElement.TryGetProperty("performance",out _));

        // Rehydrate the same journal before the fallback attempt finishes.
        var saved = JsonSerializer.Serialize(ledger,ReportBatch.Json);
        ledger = JsonSerializer.Deserialize<ReportLedger>(saved,ReportBatch.Json)!;
        ledger.LyricsFailed(Begin.Key,7,"EXIT",Evidence,Now,Env);
        ledger.LyricsFinished(Begin.Key,7,synchronized,Now,Env);
        ledger.LyricsFinished(Begin.Key,7,true,Now,Env);
        ledger.SealReady(Now);
        ledger.Apply(Begin with { Start=false,Phase=Completed,Elapsed=23,Failure="EXIT",FailureKey=Evidence },Now,Env);
        ledger.SealReady(Now);
        Assert.AreEqual(3,ledger.Queue.Count);
        using var outcome = JsonDocument.Parse(ledger.Queue[1].Body);
        var result = outcome.RootElement.GetProperty("errors").EnumerateArray().Single();
        Assert.AreEqual(expected,result.GetProperty("recovery").GetString());
        Assert.AreEqual("lyrics_sync",result.GetProperty("stage").GetString());
        Assert.AreEqual(1,result.GetProperty("count").GetInt32());
        using var final = JsonDocument.Parse(ledger.Queue[2].Body);
        Assert.IsFalse(final.RootElement.TryGetProperty("errors",out _));
        Assert.AreEqual("ok",final.RootElement.GetProperty("performance")[0].GetProperty("result").GetString());
        Assert.IsFalse(ledger.Queue.Any(x => x.Body.Contains(Begin.Key) || x.Body.Contains(Evidence) ||
            x.Body.Contains("variant",StringComparison.OrdinalIgnoreCase) || x.Body.Contains("private-session")));
    }

    [TestMethod]
    public void InspectorBeforeCatchAndRepeatedCheckpointsCountOneIncidentPerVariant()
    {
        var ledger = Start(Errors);
        var fault = Begin with { Start=false,Failure="EXIT",FailureKey=Evidence,LyricsVariant=0 };
        ledger.Apply(fault,Now,Env);
        ledger.Apply(fault,Now,Env);
        ledger.LyricsFailed(Begin.Key,0,"EXIT",Evidence,Now,Env);
        ledger.LyricsFailed(Begin.Key,0,"OTHER",null,Now,Env);
        ledger.LyricsFinished(Begin.Key,0,true,Now,Env);
        ledger.LyricsFailed(Begin.Key,1,"sensitive message",null,Now,Env);
        ledger.LyricsFinished(Begin.Key,1,false,Now,Env);
        ledger.Apply(Begin with { Start=false,Phase=Completed,Elapsed=27 },Now,Env);
        var batch = ledger.Current!;
        Assert.AreEqual(Errors,batch.Flags);
        Assert.AreEqual(4,batch.Errors.Sum(x => x.Count));
        Assert.IsTrue(batch.Errors.All(x => x.Stage == "lyrics_sync" && x.Tool == "song"));
        Assert.AreEqual("EXIT",batch.Errors.Single(x => x.Recovery == "resolved_ok").Code);
        Assert.AreEqual("OTHER",batch.Errors.Single(x => x.Recovery == "resolved_failed").Code);
        Assert.IsFalse(batch.Body().Contains("sensitive"));
    }

    [TestMethod]
    public void EarlierUnscopedInspectorEntryKeepsItsStageButNotTheSongOutcome()
    {
        var ledger = Start(Errors);
        ledger.Apply(Begin with { Start=false,Failure="EXIT",FailureKey=Evidence },Now,Env);
        ledger.LyricsFailed(Begin.Key,0,"EXIT",Evidence,Now,Env);
        ledger.LyricsFinished(Begin.Key,0,false,Now,Env);
        ledger.Apply(Begin with { Start=false,Phase=Completed },Now,Env);
        var issues = ledger.Current!.Errors;
        Assert.AreEqual(2,issues.Count);
        Assert.IsTrue(issues.All(x => x.Stage == "generation" && x.Count == 1));
        Assert.AreEqual("pending",issues[0].Recovery);
        Assert.AreEqual("resolved_failed",issues[1].Recovery);
    }

    [TestMethod]
    public void PlaybackSyncAndInterruptedSyncNeverAssumeRecovery()
    {
        var state = new BackgroundOperationState { Kind="music.lyrics-sync",Title="private title" };
        var e = ReportTransition.Read(null,state)!;
        Assert.AreEqual("audio",e.Tool);
        var ledger = Start(Errors,e);
        ledger.LyricsFinished(e.Key,0,true,Now,Env);
        Assert.AreEqual(None,ledger.Current!.Flags);
        ledger.LyricsFailed(e.Key,0,"OTHER",null,Now,Env);
        ledger.Reconcile(new Dictionary<string,(bool,double)>(),Now,Env);
        Assert.IsEmpty(ledger.Jobs);
        var issues = ledger.Current.Errors;
        Assert.AreEqual(2,issues.Count);
        Assert.AreEqual("resolved_unknown",issues[1].Recovery);
        Assert.IsTrue(issues.All(x => x.Stage == "lyrics_sync" && x.Tool == "audio"));
    }

    [TestMethod]
    public void NoPrivateBackfillConsentExpansionOrReportsAfterRevocation()
    {
        var state = new BackgroundOperationState { Kind="music.generate",Title="private",Private=true };
        Assert.IsNull(ReportTransition.Read(null,state));
        var ledger = Start(Timings);
        ledger.Change(All,"");
        ledger.LyricsFailed(Begin.Key,0,"EXIT",Evidence,Now,Env);
        ledger.LyricsFinished(Begin.Key,0,false,Now,Env);
        Assert.AreEqual(None,ledger.Current!.Flags);
        ledger = Start(Errors|Timings);
        ledger.LyricsFailed(ReportTransition.LocalKey(state.Id),0,"EXIT",Evidence,Now,Env);
        Assert.AreEqual(None,ledger.Current!.Flags);
        ledger.LyricsFailed(Begin.Key,0,"EXIT",Evidence,Now,Env);
        ledger.SealReady(Now);
        Assert.AreEqual(1,ledger.Queue.Count);
        ledger.Change(Timings,"");
        Assert.IsEmpty(ledger.Queue);
        Assert.IsEmpty(ledger.Jobs[Begin.Key].LyricsIncidents);
        Assert.IsEmpty(ledger.Jobs[Begin.Key].LyricsEvidence);
        ledger.Change(Errors|Timings,"");
        ledger.LyricsFinished(Begin.Key,0,false,Now,Env);
        ledger.LyricsFailed(Begin.Key,0,"EXIT",Evidence,Now,Env);
        ledger.Apply(Begin with { Start=false,Phase=Completed,Elapsed=13 },Now,Env);
        Assert.AreEqual(Timings,ledger.Current!.Flags);
    }
}
