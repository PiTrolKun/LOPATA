using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.Diagnostics;
using AIHub.Services.Reports;
using static AIHub.Services.Reports.ReportFlags;
using static AIHub.Services.Reports.ReportActivity;
using static AIHub.Models.BackgroundOperationPhase;

namespace AIHub.Tests;

[TestClass,DoNotParallelize]
public sealed class VoluntaryReportTests
{
    private readonly DateTimeOffset _time = new(2027,1,1,0,0,0,TimeSpan.Zero);
    private readonly ReportEnvironment _env = ReportCenter.ExampleEnvironment;
    [TestMethod]
    [DataRow("REPORTS-01@1")]
    [DataRow("STOP-01@1")]
    public async Task IsolatedRecipeAndArchive(string code)
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-stand-");
        try
        {
            var store=Path.Combine(temp.FullName,"journal");
            var result=await StandService.RunAtAsync(code,"",1,null,default,store,Path.Combine(temp.FullName,"scratch"));
            Assert.AreEqual("passed",result.Status,$"{result.Reason} at {result.Step}");
            var path=Path.Combine(temp.FullName,"stand.zip");
            await StandJournal.ExportAsync(store,result,path,default);
            Assert.IsTrue(File.Exists(path));
            var evidence=Environment.GetEnvironmentVariable("LOPATA_REPORTS_TEST_EVIDENCE");
            if (!string.IsNullOrEmpty(evidence))
            {
                var job=StandRecipe.Create(code,[StandService.Cases.Single(c => c.Code == code)]);
                File.Copy(path,Path.Combine(evidence,code+"-"+result.RunId+".zip"));
                File.WriteAllText(Path.Combine(evidence,code+".txt"), $"{job.Hash} {result.RunId} {result.Status}");
            }
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void DevIsOfflineEvenWithCopiedConsent()
    {
        Assert.IsNull(ReportCenter.Open(() => throw new InvalidOperationException()));
        Assert.IsNull(typeof(ReportCenter).Assembly.GetType("AIHub.Services.Reports.OfficialReports"));
        Assert.IsFalse(ReportCenter.ValidAlias("=SHEET()"));
        Assert.IsFalse(ReportCenter.ValidAlias("x@example.org"));
        Assert.IsFalse(ReportCenter.ValidAlias("x\ny"));
        Assert.IsTrue(ReportCenter.ValidAlias("Тест 1"));
    }

    [TestMethod]
    public void TimingOnlyNeverUsesUserStringsOrBackfillsAndDoesNotCountWait()
    {
        var l = new ReportLedger();
        var job = new BackgroundOperationState { Kind="character_3d.frame",Title="PRIVATE",Project="PRIVATE",Input=JsonSerializer.SerializeToElement(new {Model="PRIVATE"}) };
        var first = ReportTransition.Read(null,job)!;
        var last = first with { Start=false,Phase=Completed,Elapsed=60 };
        l.Change(Timings,"");
        l.Apply(last,_time,_env);
        Assert.IsNull(l.Current);
        l.Apply(first,_time,_env);
        l.Apply(last,_time.AddSeconds(60),_env);
        Assert.AreEqual(Timings,l.Current!.Flags);
        Assert.IsFalse(l.Current.Body().Contains("PRIVATE"));
        Assert.IsFalse(l.Current.Timings.Single().HadPause);
        l.Apply(first,_time,_env);
        l.Change(Usage,"");
        l.Change(Timings,"");
        l.Apply(last,_time,_env);
        Assert.IsNull(l.Current);
    }

    [TestMethod]
    public void LimitsExpiryAndProfileChangeAreExplicit()
    {
        var l=new ReportLedger();
        l.Change(All,"Example");
        for (int i=0;i<320;i++) ReportSamples.Example(l,_time,_env);
        l.Seal(_time);
        Assert.IsTrue(l.Queue.Count>1);
        Assert.AreEqual(320,l.Queue.Sum(p => JsonDocument.Parse(p.Body).RootElement.TryGetProperty("timings",out var a)?a.GetArrayLength():0));
        Assert.IsTrue(l.Queue.All(p => Encoding.UTF8.GetByteCount(p.Body)<=32768));
        l.Trim(_time.AddDays(14));
        Assert.AreEqual(0,l.Queue.Count);
        Assert.AreEqual(Expired,l.History[0].Result);
        ReportSamples.Example(l,_time,_env);
        l.Seal(_time);
        l.Change(All,"Another");
        Assert.IsEmpty(l.Queue);
        var e = new ReportTransition("1","clip",true,Running,0,Engine:"H3",Mode:"speed");
        l.Apply(e,_time,_env);
        l.Apply(e with { Start=false,Mode="balance",Failure="BUDGET" },_time,_env);
        l.Apply(e with { Start=false,Phase=Completed,Elapsed=20 },_time,_env);
        Assert.AreEqual("mixed",l.Current!.Performance.Single().Mode);
        Assert.AreEqual("ok",l.Current.Errors.Single().Recovery);
    }

    [TestMethod]
    public async Task WithdrawWhileRequestInFlightAndCorruptStorage()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-withdraw-");
        try
        {
            var now = _time;
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var c = new ReportCenter(temp.FullName,_env,async (_,token) =>
            {
                started.TrySetResult();
                await Task.Delay(TimeSpan.FromMinutes(1),token);
                return "";
            },() => true,() => now))
            {
                Assert.IsTrue(await c.SaveAsync(All,"old"));
                c.Post(l => ReportSamples.Example(l,now,_env));
                await c.DrainAsync();
                now=now.AddDays(1);
                var request = c.DeliverAsync();
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.IsTrue(await c.SaveAsync(None,""));
                Assert.AreEqual(Disabled,await request);
                Assert.IsTrue(await c.SaveAsync(All,"new"));
                Assert.AreEqual(Idle,await c.DeliverAsync());
                Assert.IsEmpty(c.Preview());
            }
            File.WriteAllText(Path.Combine(temp.FullName,"reports-v2.local"),"{\"Decided\":true}");
            using var broken = new ReportCenter(temp.FullName,_env,(_,_)=>throw new Exception(),()=>true);
            Assert.IsFalse(broken.Choice.Decided);
            Assert.AreEqual(Disabled,await broken.DeliverAsync());
        }
        finally { temp.Delete(true); }
    }
    [TestMethod]
    public async Task FailedWithdrawalCannotRestorePreviousOptInOnRestart()
    {
        var temp = Directory.CreateTempSubdirectory("Lopata-consent-");
        try
        {
            ReportCenter Open() => new(temp.FullName,_env,(_,_)=>throw new InvalidOperationException(),()=>true);
            using (var c = Open())
            {
                Assert.IsTrue(await c.SaveAsync(All,"old"));
                c.Post(l => ReportSamples.Example(l,_time,_env));
                await c.DrainAsync();
                Directory.CreateDirectory(Path.Combine(temp.FullName,"reports-v2.local.new"));
                Assert.IsFalse(await c.SaveAsync(None,""));
                Assert.IsFalse(c.Accepts(All));
            }
            using var next = Open();
            Assert.IsFalse(next.Choice.Decided);
            Assert.AreEqual(Disabled,await next.DeliverAsync());
            Assert.IsEmpty(next.Preview());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void OnlyExactAcksAndReadyRepliesAccepted()
    {
        Assert.AreEqual(Unavailable,ReportProtocol.Reply("{}", "a",false));
        Assert.AreEqual(Unavailable,ReportProtocol.Reply("""{"ok":true,"id":"b"}""","a",false));
        Assert.AreEqual(Unavailable,ReportProtocol.Reply("""{"ok":true,"id":"a","ready":true}""","a",false));
        Assert.AreEqual(Conflict,ReportProtocol.Reply("""{"ok":false,"error":"conflict"}""","a",false));
        Assert.AreEqual(Disabled,ReportProtocol.Reply("""{"ok":true,"id":"a","ready":false}""","a",true));
    }
}
