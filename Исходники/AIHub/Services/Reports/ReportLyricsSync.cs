#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
using Lopata.Inspector;
#endif

namespace AIHub.Services.Reports;

// One failed synchronization per variant, even when both the worker and the
// caller report it. The variant and evidence fingerprints stay on this PC.
internal sealed record ReportLyricsIncident(string Code,string Stage,bool Finished = false);

internal sealed partial class ReportLedger
{
    private ReportJob? LyricsJob(string key) =>
        Choice.Flags.HasFlag(ReportFlags.Errors) && Jobs.TryGetValue(key,out var job) &&
        job.Allowed.HasFlag(ReportFlags.Errors) && job.Tool is "song" or "audio" ? job : null;

    internal void LyricsFailed(string key,int variant,string code,string? evidence,DateTimeOffset now,ReportEnvironment env)
    {
        if (variant < 0 || LyricsJob(key) is not { } job) return;
        if (evidence != null)
        {
            if (evidence == job.InheritedIssue || job.LyricsEvidence.Contains(evidence)) return;
            if (job.LyricsEvidence.Count < 256) job.LyricsEvidence.Add(evidence);
        }
        if (job.LyricsIncidents.ContainsKey(variant)) return;
        // A checkpoint can run before the catch block, on another execution
        // context. Keep that incident's original stage and only change who
        // determines its outcome. Reclassifying it would count a second error.
        if (evidence != null && job.PendingIssues.Remove(evidence,out var earlier))
        {
            job.LyricsIncidents.Add(variant,new(earlier,earlier == "WRITE" ? "save" : "generation"));
            return;
        }
        if (job.Failures.Count + job.PendingIssues.Count + job.LyricsIncidents.Count >= 256) return;
        var issue = new ReportLyricsIncident(code == "EXIT" ? "EXIT" : "OTHER","lyrics_sync");
        job.LyricsIncidents.Add(variant,issue);
        Batch(now,env,job.Allowed).Add(new ReportIssue(job.Tool,issue.Stage,issue.Code,"pending"));
    }

    internal void LyricsFinished(string key,int variant,bool? synchronized,DateTimeOffset now,ReportEnvironment env)
    {
        if (LyricsJob(key) is { } job) ResolveLyrics(job,variant,synchronized,now,env);
    }

    private void ResolveLyrics(ReportJob job,int variant,bool? synchronized,DateTimeOffset now,ReportEnvironment env)
    {
        if (!job.LyricsIncidents.TryGetValue(variant,out var issue) || issue.Finished) return;
        var result = synchronized switch { true => "resolved_ok", false => "resolved_failed", null => "resolved_unknown" };
        Batch(now,env,job.Allowed).Add(new ReportIssue(job.Tool,issue.Stage,issue.Code,result));
        job.LyricsIncidents[variant] = issue with { Finished=true };
    }

    private void FinishInterruptedLyrics(ReportJob job,DateTimeOffset now,ReportEnvironment env)
    {
        foreach (var variant in job.LyricsIncidents.Where(p => !p.Value.Finished).Select(p => p.Key).ToArray())
            ResolveLyrics(job,variant,null,now,env);
    }
}

internal static partial class ReportEvents
{
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
    private sealed record LyricsContext(string Operation,int? Variant = null,Guid? PreviousFailure = null);
    private static readonly AsyncLocal<LyricsContext?> Lyrics = new();
    private sealed class LyricsScope(LyricsContext previous) : IDisposable
    {
        public void Dispose() => Lyrics.Value = previous;
    }

    internal static IDisposable? EnterLyricsSync(int variant)
    {
        if (variant < 0 || Lyrics.Value is not { } current || _live?.Accepts(ReportFlags.Errors) != true) return null;
        Lyrics.Value = current with { Variant=variant, PreviousFailure=ApplicationInspector.LastFailure(current.Operation)?.Id };
        return new LyricsScope(current);
    }

    internal static void LyricsSyncWorkerExit()
    {
        if (Lyrics.Value?.Variant is int variant) LyricsFailure(variant,null,true);
    }

    internal static void LyricsSyncFailed(int variant,Exception? error = null) =>
        LyricsFailure(variant,error,error is MusicLyricsWorkerException { ExitCode: not 0 });

    private static void LyricsFailure(int variant,Exception? error,bool workerExit)
    {
        if (error is OperationCanceledException || Lyrics.Value is not { } current || current.Variant != variant ||
            _live is not { } center || !center.Accepts(ReportFlags.Errors)) return;
        try
        {
            var evidence = error == null ? null : GenerationInspectorAttempt.Evidence(error);
            evidence ??= ApplicationInspector.LastFailure(current.Operation);
            if (evidence == null || evidence.Id == Guid.Empty || evidence.Id == current.PreviousFailure ||
                evidence.InMemoryOnly || evidence.OperationId != current.Operation || !InspectorDiagnostics.IsFailure(evidence.Outcome))
                evidence = null;
            var id = evidence == null ? null : ReportTransition.LocalKey(evidence.Id.ToString("N"));
            var code = workerExit || evidence?.Outcome is InspectorOutcome.WorkerFailure or InspectorOutcome.Disconnected
                ? "EXIT" : "OTHER";
            var key = ReportTransition.LocalKey(current.Operation);
            var now = DateTimeOffset.UtcNow;
            center.Post(l => l.LyricsFailed(key,variant,code,id,now,center.Context));
        }
        catch { /* Optional reporting must not change synchronization or playback. */ }
    }

    internal static void LyricsSyncFinished(int variant,bool? synchronized)
    {
        if (Lyrics.Value is not { } current || current.Variant != variant ||
            _live is not { } center || !center.Accepts(ReportFlags.Errors)) return;
        try
        {
            var key = ReportTransition.LocalKey(current.Operation);
            var now = DateTimeOffset.UtcNow;
            center.Post(l => l.LyricsFinished(key,variant,synchronized,now,center.Context));
        }
        catch { /* Optional reporting must not change synchronization or playback. */ }
    }
#else
    internal static IDisposable? EnterLyricsSync(int variant) => null;
    internal static void LyricsSyncWorkerExit() { }
    internal static void LyricsSyncFailed(int variant,Exception? error = null) { }
    internal static void LyricsSyncFinished(int variant,bool? synchronized) { }
#endif
}
