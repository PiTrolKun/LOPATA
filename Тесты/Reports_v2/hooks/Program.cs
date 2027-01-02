// Exercises the actual compiled-in callbacks using a synthetic journal and
// no production startup, exchange, user settings or real model invocation.
using AIHub.Models;
using AIHub.Services.Reports;
using System.IO;
using System.Text.Json;
using static AIHub.Models.BackgroundOperationPhase;

static void Require(bool value)
{
    if (!value) throw new InvalidDataException("Unexpected report event");
}
static void RequireLyrics(string body, string tool, string code, string outcome)
{
    Require(!body.Contains("PRIVATE") && !body.Contains("variant",StringComparison.OrdinalIgnoreCase));
    using var data = JsonDocument.Parse(body);
    Require(data.RootElement.EnumerateObject().All(p => p.Name is "schema" or "packetId" or "day" or "errors"));
    var error = data.RootElement.GetProperty("errors").EnumerateArray().Single();
    Require(error.GetProperty("tool").GetString() == tool && error.GetProperty("stage").GetString() == "lyrics_sync" &&
        error.GetProperty("code").GetString() == code && error.GetProperty("recovery").GetString() == outcome &&
        error.GetProperty("count").GetInt32() == 1);
}
var folder = Directory.CreateTempSubdirectory("Lopata-synthetic-reports-");
try
{
    var calls=0;
    using var center = new ReportCenter(folder.FullName,ReportCenter.ExampleEnvironment,
        (_,_) => { ++calls; throw new InvalidOperationException("No network expected"); }, () => false);
    Require(await center.SaveAsync(ReportFlags.All,""));
    ReportEvents.Attach(center);
    double clock=0;
    var state = new BackgroundOperationState { Kind="song.clip.h3_music_context", Title="PRIVATE_TITLE" };
    var hidden = new BackgroundOperationState { Private=true,Kind=state.Kind,Title="PRIVATE_TASK" };
    ReportEvents.Observe(null,hidden);
    using (ReportEvents.Enter(hidden,()=>clock))
    {
        ReportEvents.Measure(ReportWork.Begin);
        ReportEvents.Audio("PRIVATE_AUDIO",999);
        ReportEvents.StopIssue(hidden,"STOP_LOCK","ok");
        ReportEvents.Measure(ReportWork.End);
    }
    ReportEvents.Observe(hidden,hidden with {Phase=Completed,ElapsedSeconds=999});
    await center.DrainAsync();
    Require(center.Preview().Length == 0);

    ReportEvents.Observe(null,state);
    using (ReportEvents.Enter(state,()=>clock))
    {
        ReportEvents.Measure(ReportWork.Begin);
        ReportEvents.Measure(ReportWork.Waiting,state.Id);
        clock=25;
        ReportEvents.Measure(ReportWork.Begin,state.Id);
        ReportEvents.Audio("PRIVATE_REFERENCE_NAME",14);
        using (ReportEvents.Enter(hidden,()=>clock)) ReportEvents.Audio("PRIVATE_NESTED",999);
        clock=65;
        ReportEvents.Measure(ReportWork.End);
        ReportEvents.StopIssue(state,"STOP_TIMEOUT","failed");
        var paused = state with {Phase=Paused,ManuallyStopped=true,ElapsedSeconds=65};
        ReportEvents.Observe(state,paused);
        ReportEvents.StopIssue(paused,"STOP_CHILD","ok");
        ReportEvents.Observe(paused,state with {ElapsedSeconds=65});
        clock=100;
        ReportEvents.Measure(ReportWork.Begin);
        clock=120;
        ReportEvents.Measure(ReportWork.End);
        ReportEvents.Observe(state,state with {Phase=Completed,ElapsedSeconds=121});
    }
    await center.DrainAsync();
    var packet=center.Preview().Single();
    Require(!packet.Contains("PRIVATE") && !packet.Contains(state.Id) && calls==0);
    using var doc=JsonDocument.Parse(packet);
    var root = doc.RootElement;
    Require(root.GetProperty("usage").GetProperty("clip").GetInt32()==1);
    var errors = root.GetProperty("errors").EnumerateArray().Single();
    Require(errors.GetProperty("code").GetString()=="STOP_TIMEOUT" && errors.GetProperty("count").GetInt32()==1);
    Require(errors.GetProperty("recovery").GetString()=="ok");
    var timing = root.GetProperty("timings").EnumerateArray().Single();
    Require(timing.GetProperty("activeSec").GetDouble()==60 && timing.GetProperty("hadPause").GetBoolean());
    Require(timing.GetProperty("references").EnumerateArray().Single().GetProperty("durationSec").GetDouble()==14);
    Require(await center.SaveAsync(ReportFlags.None,"") && await center.SaveAsync(ReportFlags.All,""));
    ReportEvents.StopIssue(state,"STOP_CHILD","ok");
    await center.DrainAsync();
    Require(center.Preview().Length==0 && calls==0);
    // Use real callbacks with only error consent. Explicit sealing keeps the
    // journal offline while testing both sides of the fallback boundary.
    foreach (var (kind,tool,success,withdraw) in new[] {
        ("music.generate","song",true,false),
        ("music.generate","song",false,false),
        ("music.lyrics-sync","audio",true,false),
        ("music.lyrics-sync","audio",false,true) })
    {
        Require(await center.SaveAsync(ReportFlags.None,"") && await center.SaveAsync(ReportFlags.Errors,""));
        var music = new BackgroundOperationState { Kind=kind, Title="PRIVATE_TITLE" };
        ReportEvents.Observe(null,music);
        using (ReportEvents.Enter(music,()=>0))
        using (ReportEvents.EnterLyricsSync(1))
        {
            using (ReportEvents.Enter(music with { Private=true },()=>0))
            using (ReportEvents.EnterLyricsSync(1))
            {
                ReportEvents.LyricsSyncFailed(1,new IOException("PRIVATE_ERROR"));
                ReportEvents.LyricsSyncFinished(1,false);
            }
            await center.DrainAsync();
            Require(center.Preview().Length == 0);
            if (success) await Task.Run(ReportEvents.LyricsSyncWorkerExit);
            else ReportEvents.LyricsSyncFailed(1,new IOException("PRIVATE_ERROR"));
            ReportEvents.LyricsSyncFailed(1);
            center.Post(l => l.SealReady(DateTimeOffset.UtcNow));
            await center.DrainAsync();
            RequireLyrics(center.Preview().Single(),tool,success ? "EXIT" : "OTHER","pending");
            if (withdraw)
                Require(await center.SaveAsync(ReportFlags.None,"") && await center.SaveAsync(ReportFlags.Errors,""));
            ReportEvents.LyricsSyncFinished(1,success);
            ReportEvents.LyricsSyncFinished(1,!success);
        }
        ReportEvents.Observe(music,music with { Phase=Completed, ElapsedSeconds=35 });
        await center.DrainAsync();
        var packets = center.Preview();
        Require(packets.Length == (withdraw ? 0 : 2) && calls == 0);
        if (!withdraw) RequireLyrics(packets[1],tool,success ? "EXIT" : "OTHER",success ? "resolved_ok" : "resolved_failed");
    }
    Console.WriteLine("Verified private and public reports, execution intervals, STOP replay, lyrics sync and withdrawal. No network.");
}
finally
{
    foreach (var file in folder.GetFiles("reports-v2.local*")) file.Delete();
    folder.Delete(false);
}
