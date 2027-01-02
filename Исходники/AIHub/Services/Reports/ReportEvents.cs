using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.SongClip;
using Lopata.Inspector;
using static AIHub.Models.BackgroundOperationPhase;

namespace AIHub.Services.Reports;

// Normalize at the boundary. Never send titles, IDs, exception text or arbitrary fields.
internal sealed record ReportTransition(string Key,string Tool,bool Start,BackgroundOperationPhase Phase,
    double Elapsed,bool Paused=false,string? Failure=null,string Engine="other",string Mode="other",string Output="unknown",
    string? FailureKey=null, bool RetryStarted=false, int? LyricsVariant=null)
{
    internal static string? ToolFor(string kind) => kind switch
    {
        _ when kind.StartsWith("diagnostics.",StringComparison.Ordinal) || kind.EndsWith(".warmup",StringComparison.Ordinal)
            || kind.Contains("download",StringComparison.Ordinal) => null,
        "music.generate" => "song", "music.cover" => "cover", "music.video" => "music_video",
        "image_generation.professional" or "image_generation.professional.text" or "image_generation.professional.selection" => "pro_image",
        "image-layers.analysis" => "image", "game-sounds" => "audio", "video.external-song" => "video_prepare",
        "image_generation.simple" or "image-utility" or "image-shell" or "image.single" or "image.batch" or
            "image_generation.reference" or "image_generation.prompt" => "image",
        "character_3d.frame" => "character3d", "character-cards.operation" => "character2d",
        "video.shorts" => "shorts", "video.editor" => "video_editor",
        "video-converter" => "video_convert", "video-upscale" or "video-upscale-partial" => "video_upscale",
        VideoRepair.VideoRepairSession.Kind => "video_repair",
        "video.h3.generate" or "video.vace13.generate" => "video",
        _ when kind.StartsWith("video.preparation.",StringComparison.Ordinal) => "video_prepare",
        "animated-assets.model" => "animated", "vector-graphics.generate" or "vector-editor.generate" => "vector",
        "visual_scenario.drawing" => "visual",
        "throwing_games.round_target_image" or "throwing_games.part_texture" or "game.living_arcade.generate" => "game",
        _ when kind.StartsWith("song.clip.", StringComparison.Ordinal) => "clip",
        _ when kind.StartsWith("literary.", StringComparison.Ordinal) => "literature",
        _ when kind.StartsWith("chat.", StringComparison.Ordinal) => "chat",
        _ when kind.StartsWith("voice.", StringComparison.Ordinal) || kind.StartsWith("speech.",StringComparison.Ordinal) => "voice",
        _ when kind.StartsWith("audio.", StringComparison.Ordinal) || kind.StartsWith("music.",StringComparison.Ordinal) => "audio",
        _ when kind.StartsWith("onec.", StringComparison.Ordinal) || kind.StartsWith("visual_constructor.",StringComparison.Ordinal)
            || kind.StartsWith("visual-constructor.",StringComparison.Ordinal) => "code",
        _ => "other"
    };
    internal static string ModeFor(string? profile) => profile switch
    {
        "SS12" => "speed", "RV91C" => "balance", "RG91" => "detail", "RV91" => "detail_plus", _ => "other"
    };
    internal static string LocalKey(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    internal static ReportTransition? Read(BackgroundOperationState? old, BackgroundOperationState state)
    {
        if (old?.Id != state.Id) old = null;
        if (state.Private || old?.Private == true || ToolFor(state.Kind) is not string tool) return null;
        bool start = old == null && state.Phase == Running && state.ElapsedSeconds == 0;
        bool retry = old != null && (state.ClipRepeats?.Length ?? 0) > (old.ClipRepeats?.Length ?? 0);
        bool crash = old != null && state.VideoCrashRetryUsed && !old.VideoCrashRetryUsed;
        var failure = state.LastInspectorFailure;
        bool resumed = state.Phase == Running && old is { Phase: Waiting or Countdown, RequiresDecision: true,
            UserPaused: false, ManualStopRequested: false, ManuallyStopped: false };
        bool current = failure is { InMemoryOnly: false } && failure.Id != Guid.Empty &&
            failure.OperationId == state.Id && failure.Attempt == state.InspectorAttempts &&
            InspectorDiagnostics.IsFailure(failure.Outcome);
        // The controller can save evidence in Running just before parking the job.
        // On resume it also carries the previous diagnosis into a new attempt.
        bool parked = state.Phase == Waiting && state.RequiresDecision;
        bool incident = current && !resumed && !state.UserPaused && !state.ManualStopRequested &&
            !state.ManuallyStopped && (parked || retry || crash || (state.Phase is Running or Failed or Completed &&
            old != null && failure!.Id != old.LastInspectorFailure?.Id));
        if (!start && old?.Phase == state.Phase && !retry && !crash && !incident) return null;
        string? code = (incident ? failure?.Outcome : null) switch
        {
            InspectorOutcome.OutOfVideoMemory => "GPU_OOM", InspectorOutcome.OutOfMemory => "RAM_OOM",
            InspectorOutcome.VideoMemoryAdmissionDenied => "BUDGET", InspectorOutcome.SaveFailure => "WRITE",
            InspectorOutcome.WorkerFailure or InspectorOutcome.Disconnected => "EXIT",
            InspectorOutcome.Failure or InspectorOutcome.DriverFailure => "OTHER", _ when retry => state.ClipRepeats![^1].Reason switch
            {
                "Disk" => "WRITE", "Crash" => "EXIT", _ => "OTHER"
            },
            _ when crash => "EXIT", _ => null
        };
        var engine = state.Kind switch
        {
            H3MusicRunner.Kind or "video.h3.generate" => "H3",
            MusicGenerationRunner.BackgroundKind when state.Input.ValueKind == JsonValueKind.Object &&
                state.Input.TryGetProperty("IsAce",out var ace) && ace.ValueKind == JsonValueKind.True => "ACE",
            "video.vace13.generate" => "VACE", _ => "other"
        };
        var mode = "other";
        var output = "unknown";
        if (tool == "clip" && Object(state.Input,"Settings",out var settings) && Object(settings,"Deno",out var deno))
        {
            if (deno.TryGetProperty("UltraProfile",out var profile) && profile.ValueKind == JsonValueKind.String)
                mode = ModeFor(profile.GetString());
            if (Size(deno,"Width") is int width && Size(deno,"Height") is int height)
                output = FormattableString.Invariant($"{width}x{height}");
        }
        string? key = (incident || resumed) && failure != null ? LocalKey(failure.Id.ToString("N")) :
            retry ? $"repeat-{state.UpdatedUtc.UtcTicks}-{state.ClipRepeats!.Length}" : crash ? "crash" : null;
        return new(LocalKey(state.Id),tool,start,state.Phase,state.ElapsedSeconds,
            state.Phase is Pausing or BackgroundOperationPhase.Paused or Waiting or Countdown || state.UserPaused,
            code,engine,mode,output,key,resumed);
    }
    private static bool Object(JsonElement item,string name,out JsonElement value)
    {
        value = default;
        return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name,out value) && value.ValueKind == JsonValueKind.Object;
    }
    private static int? Size(JsonElement item,string name) => item.TryGetProperty(name,out var v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n is >0 and <=131072 ? n : null;
}

internal static partial class ReportEvents
{
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
    private static volatile ReportCenter? _live;
    internal static void Attach(ReportCenter center)
    {
        _live = center;
        if (!center.Accepts(ReportFlags.Errors|ReportFlags.Timings|ReportFlags.Performance) ||
            ApplicationBackgroundOperations.Current is not { } operations) return;
        try
        {
            var saved = Checkpoints(operations.PendingOperations.Concat(operations.StoppedOperations));
            center.Post(l => l.Reconcile(saved,DateTimeOffset.UtcNow,center.Context));
        }
        catch { /* Leave the previous journal intact if the scheduler is unavailable. */ }
    }
    private static readonly AsyncLocal<string?> Current = new();
    private static readonly AsyncLocal<Func<double>?> Clock = new();
    private sealed class Scope(string? previous, Func<double>? previousClock, LyricsContext? previousLyrics) : IDisposable
    {
        public void Dispose() { Current.Value = previous; Clock.Value = previousClock; Lyrics.Value = previousLyrics; }
    }
    internal static void Detach(ReportCenter center) => Interlocked.CompareExchange(ref _live,null,center);
    internal static void Observe(BackgroundOperationState? old,BackgroundOperationState next)
    {
        try
        {
            if (_live is { } c && c.Accepts(ReportFlags.All) && ReportTransition.Read(old,next) is { } e)
            {
                if (e.Failure != null && Lyrics.Value is { Variant: int variant } context &&
                    context.Operation == next.Id && next.LastInspectorFailure?.Id != context.PreviousFailure)
                    e = e with { LyricsVariant=variant };
                c.Observe(e);
            }
        }
        catch { /* Optional reporting must not break checkpoint commits. */ }
    }
    internal static IDisposable? Enter(BackgroundOperationState state,Func<double> elapsed)
    {
        var scope = new Scope(Current.Value,Clock.Value,Lyrics.Value);
        Lyrics.Value = !state.Private && _live?.Accepts(ReportFlags.Errors) == true &&
            state.Kind is MusicGenerationRunner.BackgroundKind or MusicLyricsSynchronization.BackgroundKind
            ? new(state.Id) : null;
        Current.Value = !state.Private && _live?.Accepts(ReportFlags.Timings | ReportFlags.Performance) == true
            && ReportTransition.ToolFor(state.Kind) != null ? ReportTransition.LocalKey(state.Id) : null;
        Clock.Value = Current.Value == null ? null : elapsed;
        Measure(ReportWork.Waiting);
        return scope;
    }
    internal static void Measure(ReportWork boundary,string? operationId=null)
    {
        if (Current.Value is not string key || Clock.Value is not { } clock ||
            _live is not { } center || !center.Accepts(ReportFlags.Performance | ReportFlags.Timings)) return;
        try
        {
            if (operationId != null && ReportTransition.LocalKey(operationId) != key) return;
            var elapsed = clock();
            center.Post(l => Measure(l,key,boundary,elapsed));
        }
        catch { /* Never change the outcome of an attempt. */ }
    }
    internal static void StopIssue(BackgroundOperationState? state,string issue,string recovery)
    {
        if (state is {Private:false} && _live is { } c && c.Accepts(ReportFlags.Errors)
            && ReportTransition.ToolFor(state.Kind) is string tool)
            c.Issue(ReportTransition.LocalKey(state.Id),tool,issue,recovery);
    }
    internal static void Result<T>(T result)
    {
        if (Current.Value is not string key || _live is not { } center || !center.Accepts(ReportFlags.Performance) ||
            result is not SongClipResult clip) return;
        var seconds = ReportProtocol.Seconds(clip.Seconds);
        var mode = ReportTransition.ModeFor(clip.UltraProfile);
        var output = clip.OutputResolution switch { 2160 => "4K", 1080 => "1080p", _ => "unknown" };
        center.Post(l =>
        {
            if (!l.Jobs.TryGetValue(key,out var job) || !job.Allowed.HasFlag(ReportFlags.Performance)) return;
            job.Clip = seconds;
            ReportLedger.SetMode(job,mode);
            job.Output = output;
        });
    }
#else
    internal static void Detach(ReportCenter center) { }
    internal static void Observe(BackgroundOperationState? old,BackgroundOperationState next) { }
    internal static IDisposable? Enter(BackgroundOperationState state,Func<double> elapsed) => null;
    internal static void Measure(ReportWork boundary,string? operationId=null) { }
    internal static void StopIssue(BackgroundOperationState? state,string issue,string recovery) { }
    internal static void Result<T>(T result) { }
#endif
    internal static void Measure(ReportLedger ledger,string key,ReportWork boundary,double elapsed)
    {
        if (ledger.Jobs.TryGetValue(key,out var job)) job.Measure(boundary,elapsed);
    }

    internal static Dictionary<string,(bool Stopped,double Elapsed)> Checkpoints(IEnumerable<BackgroundOperationState> states)
    {
        var result = new Dictionary<string,(bool,double)>();
        foreach (var state in states)
            if (!state.Private && ReportTransition.ToolFor(state.Kind) != null)
                result[ReportTransition.LocalKey(state.Id)] = (state.ManuallyStopped && state.Phase == Paused &&
                    !state.ManualStopRequested, state.ElapsedSeconds);
        return result;
    }
}
