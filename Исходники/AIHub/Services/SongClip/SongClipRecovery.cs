using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

// One scope per execution of a saved operation. A late callback keeps the old scope.
internal sealed class SongClipRecovery : IDisposable
{
    private static readonly AsyncLocal<SongClipRecovery?> Slot = new();
    private readonly SongClipRecovery? _previous = Slot.Value;
    private readonly List<SongClipRepeat> _history;
    private readonly SongClipRepeat? _failedPlan;
    private Action<double, string>? _report;
    internal Func<Exception, bool>? ReserveRepair { get; set; }
    internal static bool BeginRepair(Exception error) => Current?.ReserveRepair?.Invoke(error) ?? true;
    internal bool AlreadyRepeated => _history.Any(r => r.Stage == _stage && r.Scene == _scene);
    private string _stage;
    private int _scene, _total, _tile, _tiles;
    private int? _saved, _firstSolTokens;
    private string? _reason, _worker;
    internal void WorkerFailure(string trace) => _worker = trace;
    private bool _offload, _closed, _noMemoryRetry;
    private const string First = "SongClip.Recovery.First", Last = "SongClip.Recovery.Last";
    private const string Event = "clip-recovery ";

    internal static SongClipRecovery? Current => Slot.Value is { _closed: false } value ? value : null;
    internal static bool Supports(string kind) => kind is SongClipAttempt.Kind or H3MusicRunner.Kind
        or InfiniteTalkRunner.Kind or SongClipScreenwriter.Kind;
    internal static SongClipRecovery? Open(string kind, SongClipRepeat[]? saved) =>
        Supports(kind) ? new(kind, saved) : null;

    private SongClipRecovery(string kind, SongClipRepeat[]? saved)
    {
        _stage = kind == SongClipScreenwriter.Kind ? "writer" : "prepare";
        // Old builds reported both a truncated board and a context refusal as Unknown.
        // Keep only a sizing hint. Explicit Continue still starts a fresh retry pair.
        _failedPlan = saved?.LastOrDefault(r => r.Stage == "plan" && r.Status == "failed"
            && r.Reason is "Unknown" or "Incomplete" or "ContextLimit");
        _history = saved?.Where(r => r.Status != "failed").ToList() ?? [];
        Slot.Value = this;
    }

    internal bool ResumingFailedPlan(int saved, int total) =>
        _failedPlan is { } plan && plan.Saved == saved && plan.Scene == saved + 1 && plan.Total == total;

    internal SongClipRepeat[] Records => [.. _history];
    internal SongClipRepeat? Pending => _history.LastOrDefault(r => r.Status is "pending" or "running");
    internal string Detail => JsonSerializer.Serialize(_history[^1]);
    internal bool PreferOffload => Pending is { Offload: true, Stage: "render" };
    internal bool RetryWithSmallerRows => Pending is { Stage: "render", Reason: "Memory" };
    internal string? FirstSolTarget => Pending is
        { Stage: "render", Reason: "Memory", Scene: > 0, FirstSolTokens: > 0 } item
        ? FormattableString.Invariant($"{item.Scene}:{item.FirstSolTokens}") : null;
    internal void FirstSolRetry(int tokens) => _firstSolTokens = tokens;
    internal void MemoryRetryUnavailable() => _noMemoryRetry = true;
    internal void Listen(Action<double, string> report) => _report = report;
    internal void Work(string stage, int scene = 0, int total = 0, int tile = 0, int tiles = 0, int? saved = null)
    {
        if (_closed) return;
        (_stage, _scene, _total, _tile, _tiles, _saved) = (stage, scene, total, tile, tiles, saved);
        _offload = _noMemoryRetry = false;
        _firstSolTokens = null;
        _reason = _worker = null;
    }

    internal void Fault(string? type, bool offload = false)
    {
        _offload = offload;
        _reason = type switch
        {
            "OutOfMemoryError" or "SolRetryUnavailable" => "Memory",
            "ModuleNotFoundError" or "ImportError" => "Library",
            "DiskSpaceError" => "Disk",
            "PromptReference" or "PromptFraming" or "PromptVoice" or "PromptAction" when _stage == "prompt" => type,
            _ => null
        };
    }

    internal bool IsFailure(Exception error, CancellationToken token) =>
        !token.IsCancellationRequested && error is not (BackgroundOperationWaitingException or InspectorDeferredException);

    internal SongClipRepeat[] Started()
    {
        var index = _history.FindLastIndex(r => r.Status is "pending" or "running");
        if (index >= 0)
        {
            _history[index] = _history[index] with { Status = "running" };
            VideoFailureReport.Recovery("second attempt " + Detail);
        }
        return Records;
    }

    internal bool Fail(Exception error)
    {
        var reason = _reason ?? error.Message switch
        {
            "SongClip.CudaOutOfMemoryError" => "Memory",
            "SongClip.MontageLibraryUnavailable" => "Library",
            "SongClip.MuxDiskSpace" => "Disk",
            "VideoPrep.AiIncomplete" => "Incomplete",
            "VideoPrep.AiContextLimit" => "ContextLimit",
            SongClipMontageProtocol.InvalidReply or "SongClip.Direction.BadStory" or "SongClip.Screenwriter.TranslationInvalid" => "Reply",
            _ => "Unknown"
        };
        var first = _history.LastOrDefault(r => r.Stage == _stage && r.Scene == _scene);
        // A retry can carry the reduced memory policy into a later scene.
        // A fresh scene budget alone does not make an identical attempt useful.
        var retry = first is null && !(reason == "Memory" && _stage == "render" && _noMemoryRetry);
        var item = new SongClipRepeat(_stage, _scene, _total, _tile, _tiles, reason,
            retry ? "pending" : "failed", _offload, _saved, _worker)
        {
            FirstSolTokens = retry && reason == "Memory" && _stage == "render" ? _firstSolTokens : null
        };
        if (first is not null) error.Data[First] = first;
        error.Data[Last] = item;
        if (Pending is { } previous && first is null)
        {
            // A different checkpoint has its own budget. Keep the consumed key even after a restart.
            _history[_history.IndexOf(previous)] = previous with { Status = "used" };
        }
        _history.Add(item);
        if (!retry)
            _history.RemoveAll(r => r.Stage == _stage && r.Scene == _scene && r.Status != "failed");
        var phase = retry ? "first failure " : first is null ? "no lower memory policy " : "repeat exhausted ";
        VideoFailureReport.Recovery(phase + Detail + " " + error.GetType().Name);
        return retry;
    }

    internal void Notify(Exception error)
    {
        Report(() =>
        {
            if (error is VideoGenerationWorkerCrashException { OnRetryReserved: { } notify }) notify();
            else _report?.Invoke(0, Event + JsonSerializer.Serialize(_history[^1] with { Worker = null }));
        });
    }

    internal void Succeeded()
    {
        if (Pending is null) return;
        VideoFailureReport.Recovery("recovered " + Detail);
        Report(() => _report?.Invoke(0, "SongClip.Recovery.Success"));
    }

    private static void Report(Action display)
    {
        try { display(); }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("clip_progress_listener_failed", "Application", detail: error.GetType().Name);
        }
    }

    internal SongClipRepeat[]? Completed() => _history.Count == 0 ? null
        : _history.Select(r => r with { Status = "recovered" }).ToArray();

    internal static string? Display(string message, Func<string, string> localize)
    {
        if (!message.StartsWith(Event, StringComparison.Ordinal)) return null;
        try
        {
            var record = JsonSerializer.Deserialize<SongClipRepeat>(message[Event.Length..]);
            return record is null ? null : Describe(record, localize) + " " + localize("SongClip.Recovery.Again");
        }
        catch (JsonException) { return null; }
    }

    internal static int? SavedPlanCells(Exception error) =>
        error.Data[Last] is SongClipRepeat { Stage: "plan" } plan ? plan.Saved : null;

    internal static string Attempts(Exception error, Func<string, string> localize) =>
        error.Data[First] is SongClipRepeat prior
            ? Describe(prior, localize) + " " + localize("SongClip.Recovery.Second") + " " : "";

    internal static string? Failure(Exception error, Func<string, string> localize)
    {
        if (error.Data[Last] is not SongClipRepeat last || last.Status != "failed") return null;
        var report = error.Data[VideoFailureReport.SavedPath] is string { Length: > 0 } path
            ? " " + string.Format(CultureInfo.CurrentCulture, localize("SongClip.Screenwriter.ReportSaved"), path) : "";
        if (last.Stage == "prompt")
            return Describe(last, localize) + " " + localize("SongClip.Recovery.Second") + report;
        var restart = last is { Stage: "render", Reason: "Memory", Scene: 1, Saved: 0 }
            ? " " + localize("SongClip.Recovery.FirstSceneRestart") : "";
        return Attempts(error, localize) + Describe(last, localize) + restart
            + " " + localize("SongClip.Recovery.Continue") + report;
    }

    private static string Describe(SongClipRepeat action, Func<string, string> localize)
    {
        string Format(string key, params object[] values) =>
            string.Format(CultureInfo.CurrentCulture, localize("SongClip.Recovery." + key), values);
        var work = Format(action.Stage);
        if (action.Scene > 0)
        {
            var unit = action.Stage switch { "roles" => "Photo", "plan" => "Cell", _ => "Scene" };
            work += " · " + Format(unit, action.Scene) + (action.Total > 0 ? "/" + action.Total : "");
        }
        if (action.Tile > 0) work += " · " + Format("Tile", action.Tile, action.Tiles);
        if (action.Saved is int saved && !(action.Stage == "render" && saved == 0))
            work += " · " + Format(action.Stage == "plan" ? "PlanSaved" : "Saved", saved);
        return work + ". " + Format(action.Reason);
    }

    public void Dispose()
    {
        _closed = true;
        Slot.Value = _previous;
    }
}
