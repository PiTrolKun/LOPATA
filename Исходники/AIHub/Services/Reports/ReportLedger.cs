using System.Text;
using AIHub.Models;
using static AIHub.Services.Reports.ReportFlags;
using static AIHub.Models.BackgroundOperationPhase;

namespace AIHub.Services.Reports;

internal sealed record ReportPacket(string Id, string Body, ReportFlags Flags, DateTimeOffset Created,
    DateTimeOffset Next, int Attempts = 0);
internal enum ReportWork { Waiting, Begin, End }

internal sealed class ReportJob
{
    public ReportFlags Allowed { get; set; }
    public bool Paused { get; set; }
    public string Mode { get; set; } = "other";
    public string Output { get; set; } = "unknown";
    public double? Clip { get; set; }
    public List<string> Failures { get; set; } = [];
    // Local fingerprints only. A replayed checkpoint must not produce another incident.
    public Dictionary<string,string> PendingIssues { get; set; } = [];
    public Dictionary<int,ReportLyricsIncident> LyricsIncidents { get; set; } = [];
    public HashSet<string> LyricsEvidence { get; set; } = [];
    public string? InheritedIssue { get; set; }
    public Dictionary<string,ReportReference> Inputs { get; set; } = [];
    public string? Stop { get; set; }
    public bool StopReported { get; set; }
    public double? ActiveSeconds { get; set; }
    public double? ActiveFrom { get; set; }
    public string Tool { get; set; } = "other";
    public void Restrict(ReportFlags flags)
    {
        Allowed &= flags;
        if (!Allowed.HasFlag(Timings)) { Inputs.Clear(); Paused = false; }
        if (!Allowed.HasFlag(Performance)) { Mode = "other"; Output = "unknown"; Clip = null; }
        if (!Allowed.HasFlag(Errors))
        {
            Failures.Clear(); PendingIssues.Clear(); LyricsIncidents.Clear(); LyricsEvidence.Clear();
            InheritedIssue = null; Stop = null; StopReported = false;
        }
        if ((Allowed & (Performance|Timings)) == 0) ActiveSeconds = ActiveFrom = null;
    }

    // Both samples come from the same paused execution clock. Waiting for the
    // storage lease supersedes the outer callback's initial start marker.
    internal void Measure(ReportWork boundary, double elapsed)
    {
        if ((Allowed & (Performance|Timings)) == 0) return;
        ActiveSeconds ??= 0;
        if (boundary == ReportWork.End && ActiveFrom is double start)
            ActiveSeconds += Math.Max(0,elapsed-start);
        ActiveFrom = boundary == ReportWork.Begin ? elapsed : null;
    }
}

internal sealed record ReportEnvironment(string Version, string Os, string Language, Func<ReportHardware?> Hardware);
internal sealed partial class ReportLedger
{
    public ReportChoice Choice { get; set; } = new(false, None, "", null);
    public List<ReportHistory> History { get; set; } = [];
    public Dictionary<string, ReportJob> Jobs { get; set; } = [];
    public List<ReportPacket> Queue { get; set; } = [];
    public ReportBatch? Current { get; set; }

    internal void Change(ReportFlags flags, string alias, bool reset = false)
    {
        if (flags == None) alias = "";
        var id = flags.HasFlag(General) ? (!reset ? Choice.InstallId : null) ?? Guid.NewGuid().ToString("N") : null;
        var next = new ReportChoice(true,flags,alias,id);
        if (next == Choice) return;
        bool Drop(ReportFlags packet) => alias != Choice.Alias || (packet & ~flags) != 0 ||
            (packet.HasFlag(General) && id != Choice.InstallId);
        Queue.RemoveAll(p => Drop(p.Flags));
        if (Current != null && Drop(Current.Flags)) Current = null;
        foreach (var job in Jobs.Values) job.Restrict(flags);
        foreach (var key in Jobs.Where(p => (p.Value.Allowed & (Performance|Timings|Errors)) == None).Select(p => p.Key).ToArray()) Jobs.Remove(key);
        if (flags == None) { Jobs.Clear(); Current = null; Queue.Clear(); }
        Choice = next;
    }
    internal void Record(DateTimeOffset now, ReportFlags flags, ReportActivity result)
    {
        History.Insert(0,new(now,flags,result));
        if (History.Count > 100) History.RemoveRange(100, History.Count-100);
    }
    internal void Trim(DateTimeOffset now)
    {
        long size = Queue.Sum(p => (long)Encoding.UTF8.GetByteCount(p.Body)) +
            (Current is null ? 0 : Encoding.UTF8.GetByteCount(Current.Body()));
        while (Queue.Count != 0)
        {
            var first = Queue[0];
            bool expired = first.Created.AddDays(14) <= now;
            if (!expired && size <= 2097152) break;
            Record(now,first.Flags,expired ? ReportActivity.Expired : ReportActivity.Overflow);
            size -= Encoding.UTF8.GetByteCount(first.Body);
            Queue.RemoveAt(0);
        }
    }
    // Starts with more data to come stay in the durable draft. A checkpoint,
    // input attachment or pause alone must never produce a second packet.
    internal void SealReady(DateTimeOffset now, bool finished = false)
    {
        if (Current is not { Flags: not None } batch) return;
        if (!finished && Jobs.Count != 0 && batch.Performance.Count == 0 && batch.Timings.Count == 0 && batch.Errors.Count == 0) return;
        Seal(now);
    }
    internal void Seal(DateTimeOffset now)
    {
        if (Current is { Flags: not None } batch)
        {
            var body = batch.Body();
            if (Encoding.UTF8.GetByteCount(body) > ReportBatch.Limit) throw new InvalidOperationException();
            var created = new DateTimeOffset(batch.Day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            Queue.Add(new(batch.PacketId,body,batch.Flags,created,now));
        }
        Current = null;
        Trim(now);
    }
    internal void Rotate(DateTimeOffset now, string version)
    {
        if (Current != null && (Current.Day != DateOnly.FromDateTime(now.UtcDateTime) || Current.Version != version)) Seal(now);
        else Trim(now);
    }
    private ReportBatch Batch(DateTimeOffset now, ReportEnvironment env, ReportFlags flags)
    {
        Rotate(now,env.Version);
        if (Current?.Full == true) Seal(now);
        var batch = Current ??= new() { Day=DateOnly.FromDateTime(now.UtcDateTime), Version=env.Version, Alias=Choice.Alias };
        if (flags.HasFlag(General) && Choice.InstallId is string code)
            batch.General ??= new(env.Version,env.Os,env.Language,code);
        if (flags.HasFlag(Hardware)) batch.Hardware ??= env.Hardware();
        return batch;
    }
    internal void Apply(ReportTransition e, DateTimeOffset now, ReportEnvironment env)
    {
        if (Choice.Flags == None) return;
        if (!Jobs.TryGetValue(e.Key, out var job))
        {
            if (!e.Start && !e.RetryStarted) return;
            var flags = e.Start ? Choice.Flags : Choice.Flags & Errors;
            if (e.Start)
            {
                var batch = Batch(now,env,flags);
                if (flags.HasFlag(Usage)) batch.Usage[e.Tool] = batch.Usage.GetValueOrDefault(e.Tool) + 1;
            }
            if ((flags & (Performance|Timings|Errors)) == 0) return;
            Jobs[e.Key] = job = new() { Allowed=flags, Tool=e.Tool };
        }
        if (e.RetryStarted && Choice.Flags.HasFlag(Errors))
        {
            // Only new failures can be reported under newly enabled consent.
            // Retrying never reopens past timings or adds a second start.
            job.Allowed |= Errors;
            job.InheritedIssue = e.FailureKey;
        }
        var allowed = job.Allowed & Choice.Flags;
        if (allowed == None) return;
        if (allowed.HasFlag(Timings)) job.Paused |= e.Paused || e.Phase is Pausing or Paused or Waiting or Countdown;
        if (e.Phase != Running && job.ActiveFrom != null) job.Measure(ReportWork.End,e.Elapsed);
        if (allowed.HasFlag(Performance)) SetMode(job,e.Mode);
        if (allowed.HasFlag(Errors))
        {
            if (e.Failure is string failure && job.Failures.Count + job.PendingIssues.Count + job.LyricsIncidents.Count < 256)
            {
                if (e.FailureKey is not string key) job.Failures.Add(failure);
                else if (key != job.InheritedIssue && !job.PendingIssues.ContainsKey(key) && !job.LyricsEvidence.Contains(key))
                {
                    if (e.LyricsVariant is int variant)
                        LyricsFailed(e.Key,variant,failure,key,now,env);
                    else if (e.Phase is Completed or Failed or Canceled) job.Failures.Add(failure);
                    else
                    {
                        job.PendingIssues.Add(key,failure);
                        Batch(now,env,allowed).Add(Issue(job.Tool,failure,"pending"));
                    }
                }
            }
            if (job.Stop != null && e.Phase is Paused or Running or Completed)
                ResolveStop(job,"ok",now,env);
            if (e.Phase == Running) job.StopReported = false;
        }
        var result = e.Phase switch { Completed => "ok", Failed => "failed", Canceled => "canceled", _ => null };
        if (result == null) return;
        if (allowed.HasFlag(Errors))
        {
            FinishInterruptedLyrics(job,now,env);
            if (result == "failed" && job.Failures.Count == 0 && job.PendingIssues.Count == 0 &&
                !(e.FailureKey is string key && job.LyricsEvidence.Contains(key))) job.Failures.Add("OTHER");
            string outcome = result == "canceled" ? "unknown" : result;
            foreach (var code in job.Failures)
                Batch(now,env,allowed).Add(Issue(job.Tool,code,outcome));
            foreach (var code in job.PendingIssues.Values)
                Batch(now,env,allowed).Add(Issue(job.Tool,code,"resolved_" + outcome));
            ResolveStop(job,"unknown",now,env);
        }
        Jobs.Remove(e.Key);
        if (ReportProtocol.Seconds(job.ActiveSeconds ?? e.Elapsed) is not double active) return;
        if (allowed.HasFlag(Performance))
        {
            var output = job.Output == "unknown" ? e.Output : job.Output;
            Batch(now,env,allowed).Add(new ReportMetric(job.Tool,e.Engine,job.Mode,output,result,1,active,
                result == "ok" ? job.Clip : null));
        }
        if (allowed.HasFlag(Timings))
            Batch(now,env,allowed).Timings.Add(new(job.Tool,active,job.Paused,job.Inputs.Values.ToArray()));
    }
    private static ReportIssue Issue(string tool,string code,string recovery) =>
        new(tool,code == "WRITE" ? "save" : "generation",code,recovery);

    internal static void SetMode(ReportJob job, string mode)
    {
        if (mode != "other") job.Mode = job.Mode == "other" || job.Mode == mode ? mode : "mixed";
    }
    internal void StopIssue(string key,string tool,string issue,string recovery,DateTimeOffset now,ReportEnvironment env)
    {
        if (!Choice.Flags.HasFlag(Errors) || issue is not ("STOP_TIMEOUT" or "STOP_CHILD" or "STOP_SAVE" or "STOP_LOCK")) return;
        // A missing job was started without consent or its consent was withdrawn.
        if (!Jobs.TryGetValue(key,out var job) || job.Tool != tool || job.StopReported || !job.Allowed.HasFlag(Errors)) return;
        job.Stop ??= issue;
        if (recovery == "ok") ResolveStop(job,recovery,now,env);
    }
    internal void ResolveStop(ReportJob job,string recovery,DateTimeOffset now,ReportEnvironment env)
    {
        if (job.Stop is null) return;
        Batch(now,env,job.Allowed).Add(new ReportIssue(job.Tool,"stop",job.Stop,recovery));
        job.Stop = null;
        job.StopReported = true;
    }

    internal void Reconcile(IReadOnlyDictionary<string,(bool Stopped,double Elapsed)> saved, DateTimeOffset now, ReportEnvironment env)
    {
        foreach (var (key,job) in Jobs.ToArray())
        {
            bool found = saved.TryGetValue(key,out var state);
            if (job.Stop != null && (Choice.Flags & job.Allowed & Errors) != 0)
                ResolveStop(job,found && state.Stopped ? "ok" : "unknown",now,env);
            if (!found)
            {
                if ((Choice.Flags & job.Allowed & Errors) != 0) FinishInterruptedLyrics(job,now,env);
                Jobs.Remove(key);
                continue;
            }
            if (job.ActiveFrom != null) job.Measure(ReportWork.End,state.Elapsed);
            if (job.Allowed.HasFlag(Timings)) job.Paused = true;
        }
    }
}
