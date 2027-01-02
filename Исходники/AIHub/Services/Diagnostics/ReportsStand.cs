using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services.Reports;
using static AIHub.Services.Reports.ReportFlags;
using static AIHub.Services.Reports.ReportActivity;

namespace AIHub.Services.Diagnostics;

internal static class ReportsStand
{
    internal const string Code = "REPORTS-01@1";
    internal const string FixtureHash = "E584A3EB5DB107B50D8DC8B2D183A28B7E438BE0A997F5B1ACCBA24F2D317CA9";
    private const string Fixture = "v2|64x2x2|40+600+20|retry|revoke|ping|private|utc|bytes|pause|stop";
    private static readonly string[] Fields = ["general","hardware","usage","performance","errors","timings"];
    private static void Require(bool ok) { if (!ok) throw new StandFailure("Reports"); }
    internal static async Task RunAsync(StandRun run,CancellationToken token)
    {
        run.Begin("prepare");
        run.Hash("reports",StandRecipe.Hash(Encoding.UTF8.GetBytes(Fixture)));
        if (!StandRecipe.MatchesInputs(Code,run.Hashes)) run.Unavailable("Mismatch");
        var now = new DateTimeOffset(2027,1,2,12,0,0,TimeSpan.Zero);
        int accepted = 0;
        foreach (var language in new[] {"ru","en"})
        foreach (var alias in new[] {"","Пример 1"})
        for (int mask=0;mask<=63;mask++)
        {
            token.ThrowIfCancellationRequested();
            var ledger = new ReportLedger();
            ledger.Change((ReportFlags)mask,alias);
            ReportSamples.Example(ledger,now,ReportCenter.ExampleEnvironment with { Language=language });
            var preview = ledger.Current?.Body();
            ledger.Seal(now);
            if (mask == 0) { Require(ledger.Queue.Count == 0 && ledger.Choice.InstallId == null); continue; }
            var packet = ledger.Queue.Single();
            Require(packet.Body == preview && ReportStore.Allowed(packet,ledger.Choice));
            using var doc = JsonDocument.Parse(packet.Body);
            var p = doc.RootElement;
            for (int i=0;i<Fields.Length;i++) Require(p.TryGetProperty(Fields[i],out _) == ((mask & 1<<i) != 0));
            Require((p.TryGetProperty("alias",out var a) ? a.GetString() : "") == alias);
            if (p.TryGetProperty("general",out var g)) Require(g.GetProperty("lang").GetString() == language);
            if (p.TryGetProperty("timings",out var times))
                Require(times.GetArrayLength()==1 && times[0].GetProperty("activeSec").GetInt32()==60 &&
                    times[0].GetProperty("hadPause").GetBoolean() && times[0].GetProperty("references").GetArrayLength()==3);
            if (p.TryGetProperty("errors",out var errors)) Require(errors.GetArrayLength()==1 && errors[0].GetProperty("recovery").GetString()=="ok");
            if (p.TryGetProperty("usage",out var usage)) Require(usage.GetProperty("clip").GetInt32()==1);
            if (p.TryGetProperty("performance",out var metrics)) Require(metrics.GetArrayLength()==1 && metrics[0].GetProperty("jobs").GetInt32()==1);
            accepted++;
        }
        run.Metric("choices",256);
        run.Metric("packets",accepted);
        Require(accepted == 252);
        run.Pass("prepare");
        run.Begin("validate");
        var folder = Path.Combine(run.Folder,"reports");
        await Replay(folder,now,token).ConfigureAwait(false);
        var ui = System.Windows.Application.Current?.Dispatcher;
        if (ui != null) Require(await ui.InvokeAsync(ReportUiChecks.Verify));
        else
        {
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try { result.TrySetResult(ReportUiChecks.Verify()); }
                catch (Exception ex) { result.TrySetException(ex); }
            }) { IsBackground=true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Require(await result.Task.WaitAsync(TimeSpan.FromSeconds(15),token));
        }
        run.Metric("ui",1);
        run.Metric("activeSeconds",60);
        run.Metric("networkRequests",0);
        run.Pass("validate");
    }

    private static async Task Replay(string directory,DateTimeOffset now,CancellationToken token)
    {
        const string sentinel = "PRIVATE_FILE_MARKER";
        var state = new BackgroundOperationState { Kind="literary.studio",Title=sentinel,Project=sentinel };
        Require(ReportTransition.Read(null,state with { Private=true }) == null);
        string? bytes = null;
        int visits = 0;
        bool online = false;
        Task<string> Reply(string body,CancellationToken cancellation)
        {
            using var doc = JsonDocument.Parse(body);
            var p = doc.RootElement;
            string id = p.GetProperty("packetId").GetString()!;
            if (p.TryGetProperty("type",out _)) return Task.FromResult(JsonSerializer.Serialize(new {ok=true,id,ready=true}));
            visits++;
            bytes ??= body;
            return Task.FromResult(visits == 1 || bytes != body ? "<html>" : JsonSerializer.Serialize(new {ok=true,id}));
        }
        ReportCenter Open() => new(directory,ReportCenter.ExampleEnvironment,Reply,() => online,() => now);
        var running = ReportTransition.Read(null,state)!;
        var done = running with { Phase=BackgroundOperationPhase.Completed, Start=false, Elapsed=60 };
        using (var c = Open())
        {
            Require(await c.PingAsync()==Offline);
            online = true;
            Require(await c.PingAsync()==Ready && !c.Choice.Decided && !Directory.Exists(directory));
            Require(await c.SaveAsync(All,""));
            c.Observe(running);
            c.Observe(running with { Start=false,Paused=true,Phase=BackgroundOperationPhase.Paused,Elapsed=40 });
            await c.DrainAsync();
        }
        using (var c = Open())
        {
            token.ThrowIfCancellationRequested();
            now=now.AddSeconds(600);
            c.Observe(running with { Start=false,Elapsed=40 });
            c.Observe(done);
            c.Observe(done);
            await c.DrainAsync();
            var preview = c.Preview().Single();
            using var doc = JsonDocument.Parse(preview);
            var timings = doc.RootElement.GetProperty("timings");
            Require(!preview.Contains(sentinel) && !preview.Contains(state.Id) && timings.GetArrayLength()==1 &&
                timings[0].GetProperty("hadPause").GetBoolean() && timings[0].GetProperty("activeSec").GetInt32()==60);
            now=now.AddDays(1);
            Require(await c.DeliverAsync()==Unavailable && bytes==preview);
            Require(await c.DeliverAsync()==Waiting && visits==1);
        }
        using (var c = Open())
        {
            now=now.AddMinutes(15);
            Require(await c.DeliverAsync()==Delivered && visits==2 && c.Preview().Length==0);
            c.Observe(running);
            await c.DrainAsync();
            Require(await c.ResetCodeAsync() && c.Preview().Length==0);
            c.Observe(done);
            await c.DrainAsync();
            Require(await c.SaveAsync(None,"") && c.Preview().Length==0 && c.Choice.InstallId==null);
            Require(await c.ClearHistoryAsync() && c.History().Length==0);
        }
        using var last=Open();
        Require(last.Choice.Decided && last.Choice.Flags==None && await last.DeliverAsync()==Disabled && visits==2);
    }
}
