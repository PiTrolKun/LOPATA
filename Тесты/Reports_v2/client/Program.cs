using AIHub.Services.Reports;
using static AIHub.Services.Reports.ReportFlags;

// Links the production sample, ledger, serializer and acknowledgement parser. No UI,
// live event collector, transport, user settings or real hardware access.
var expected = new List<(string Id, bool Ping, ReportActivity Activity)>();
int sequence = 1;
foreach (var language in new[] {"ru","en"})
foreach (var alias in new[] {"", "Проба 1"})
for (int n = 0; n <= (int)All; n++)
{
    var flags = (ReportFlags)n;
    var now = new DateTimeOffset(2027,1,2,12,0,0,TimeSpan.Zero);
    var env = new ReportEnvironment("0.11.80-beta","Windows 11",language,
        () => new ReportHardware(ReportProtocol.Chip("13th Gen Intel(R) Core(TM) i9 @ 3.4GHz"),null,64,null));
    var ledger = new ReportLedger();
    ledger.Change(flags,alias);
    ReportSamples.Example(ledger,now,env);
    if (flags == None)
    {
        if (ledger.Current != null || ledger.Queue.Count != 0) throw new InvalidDataException("empty");
        continue;
    }
    var packet = ledger.Current ?? throw new InvalidDataException("missing");
    if (packet.Flags != flags || packet.Alias != alias) throw new InvalidDataException("flags");
    packet.PacketId = (sequence++).ToString("x32");
    if (flags.HasFlag(Timings) && packet.Timings.Single() is not { ActiveSec:60, HadPause:true, References.Length:3 })
        throw new InvalidDataException("timing");
    ledger.Seal(now);
    expected.Add((packet.PacketId,false,ReportActivity.Delivered));
    Console.WriteLine(ledger.Queue.Single().Body);
}

// Only the failure and its independent outcome leave the errors-only client.
foreach (string tool in new[] { "song", "audio" })
foreach (bool recovered in new[] { true, false })
{
    var now = new DateTimeOffset(2027,1,3,12,0,0,TimeSpan.Zero);
    var env = new ReportEnvironment("0.11.80-beta","Windows 11","ru",() => throw new InvalidOperationException());
    var ledger = new ReportLedger();
    ledger.Change(Errors,"");
    var run = new ReportTransition("private-key",tool,true,AIHub.Models.BackgroundOperationPhase.Running,0);
    ledger.Apply(run,now,env);
    ledger.LyricsFailed(run.Key,1,tool == "song" ? "EXIT" : "OTHER","private-evidence",now,env);
    ledger.Current!.PacketId = (sequence++).ToString("x32");
    ledger.SealReady(now);
    ledger.LyricsFinished(run.Key,1,recovered,now,env);
    ledger.Current!.PacketId = (sequence++).ToString("x32");
    ledger.SealReady(now);
    ledger.Apply(run with { Start=false, Phase=AIHub.Models.BackgroundOperationPhase.Completed, Elapsed=55 },now,env);
    ledger.SealReady(now);
    if (ledger.Queue.Count != 2 || ledger.Queue.Any(x => x.Flags != Errors || x.Body.Contains("private-")))
        throw new InvalidDataException("lyrics");
    foreach (var item in ledger.Queue)
    {
        expected.Add((item.Id,false,ReportActivity.Delivered));
        Console.WriteLine(item.Body);
    }
}

var ping = 1001.ToString("x32");
expected.Add((ping,true,ReportActivity.Ready));
Console.WriteLine(ReportProtocol.Ping(ping));
if (args is ["verify"])
    foreach (var (id,isPing,activity) in expected)
        if (ReportProtocol.Reply(Console.ReadLine()!,id,isPing) != activity)
            throw new InvalidDataException("reply");

// Minimal input event shape. Live state extraction is covered in AIHub.Tests.
namespace AIHub.Models
{
    public enum BackgroundOperationPhase { Running, Pausing, Paused, Waiting, Countdown, Completed, Failed, Canceled }
}
namespace AIHub.Services.Reports
{
    internal sealed record ReportTransition(string Key,string Tool,bool Start,AIHub.Models.BackgroundOperationPhase Phase,
        double Elapsed,bool Paused=false,string? Failure=null,string Engine="other",string Mode="other",string Output="unknown",
        string? FailureKey=null,bool RetryStarted=false,int? LyricsVariant=null);
}
