using AIHub.Models;
using static AIHub.Models.BackgroundOperationPhase;

namespace AIHub.Services.Reports;

// Fixed synthetic fixture used by the local UI demonstration and the repeatable test.
internal static class ReportSamples
{
    internal static readonly ReportReference[] Inputs =
        [new("image",1920,1080),new("video",1280,720,8),new("audio",DurationSec:180)];
    internal static void Example(ReportLedger ledger,DateTimeOffset now,ReportEnvironment env)
    {
        var e = new ReportTransition("fixture","clip",true,Running,0,Engine:"H3",Mode:"detail_plus",Output:"4K");
        ledger.Apply(e,now,env);
        if (ledger.Jobs.TryGetValue(e.Key,out var job))
        {
            if (job.Allowed.HasFlag(ReportFlags.Timings))
                for (int i=0;i<Inputs.Length;i++) job.Inputs[i.ToString()] = Inputs[i];
            if (job.Allowed.HasFlag(ReportFlags.Performance)) job.Clip = 12;
        }
        ledger.Apply(e with { Start=false,Phase=Paused,Elapsed=40,Paused=true },now,env);
        ledger.StopIssue(e.Key,e.Tool,"STOP_TIMEOUT","ok",now,env);
        ledger.Apply(e with { Start=false,Elapsed=40 },now,env);
        ledger.Apply(e with { Start=false,Phase=Completed,Elapsed=60 },now,env);
    }
}
