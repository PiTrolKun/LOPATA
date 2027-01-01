using System.Text.Json;

namespace AIHub.Services.SongClip;

// Keep only the last reported pass, without prompts, paths or checkpoint payloads.
internal sealed class H3WorkerTrace
{
    private int? _scene, _offset, _width, _height, _step, _steps;
    internal string? ErrorType { get; private set; }
    internal string? ErrorMessage { get; private set; }
    internal string? PromptIssue { get; private set; }
    private bool _analyzing, _assembling, _restoring;
    private int? _total, _tile, _tiles, _childPid, _childExit, _saved;
    private string? _requested, _lastTileEvent;
    private long? _allocated, _reserved, _free, _limit;
    private H3WorkerMemory? _memory;
    private object? _beforeSol, _failedSol;
    private long? _rows, _totalMiB;
    private bool? _retryRows;
    private bool _montagePlan;
    internal bool InnerFailed => _childExit is not (null or 0);
    private void Track() => SongClipRecovery.Current?.Work(
        _restoring ? "restore" : _assembling ? "assembly" : "render",
        _scene ?? 0, _total ?? 0, _tile ?? 0, _tiles ?? 0, _saved);
    internal bool AssemblyImportFailed => _assembling && ErrorType is "ModuleNotFoundError" or "ImportError";
    internal bool BeatIteratorFailed => _analyzing && ErrorType == "TypeError"
        && ErrorMessage == "'tuple_iterator' object is not callable";
    private int? _activeScene;
    internal int? RetryScene { get; private set; }

    internal void Observe(string? kind, JsonElement value)
    {
        // Shutdown can emit an additional error or stale progress after the
        // actual failure. VOVR still needs to report its child exit code.
        if (ErrorType is not null && !(kind == "vovr" && _restoring && Text("phase") == "exit")) return;
        int? Number(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number
            && item.TryGetInt32(out var n) ? n : null;
        string? Text(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String
            ? item.GetString() : null;
        switch (kind)
        {
            case "ultra-vram":
                _totalMiB = H3WorkerMemory.Count(value, "totalMiB");
                _rows = H3WorkerMemory.Count(value, "rows");
                _retryRows = H3WorkerMemory.Flag(value, "retry");
                break;
            case "ultra-sol" when !_restoring && _activeScene is not null
                && (Number("index") is null || Number("index") == _activeScene):
                _beforeSol = H3WorkerMemory.Sol(value);
                break;
            case "prompt-invalid" when ErrorType is null && PromptIssue is null
                && Number("index") is int index && index > 0 && Number("total") is int total && total >= index:
                // Only known categories may reach the UI. Never include a prompt in a retry record.
                PromptIssue = Text("reason") switch
                {
                    "reference" => "PromptReference",
                    "framing" => "PromptFraming",
                    "voice" => "PromptVoice",
                    "action" => "PromptAction",
                    _ => null
                };
                if (PromptIssue is null) break;
                _scene = index;
                _total = total;
                SongClipRecovery.Current?.Work("prompt", index, total);
                break;
            case "vovr" when _restoring:
                long? Bytes(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number
                    && item.TryGetInt64(out var n) && n >= 0 ? n : null;
                _childPid = Number("childPid") ?? _childPid;
                switch (Text("phase"))
                {
                    case "tile-start" when Number("index") == _scene:
                        _lastTileEvent = "tile-start";
                        _tile = Number("tile");
                        _tiles = Number("tiles");
                        Track();
                        break;
                    case "tile-done" when Number("index") == _scene && Number("tile") == _tile:
                        _lastTileEvent = "tile-done";
                        break;
                    case "saved" when Number("index") == _scene:
                        _saved = _scene;
                        Track();
                        break;
                    case "exit":
                        _childExit = Number("childExit");
                        break;
                    case "failed":
                        ErrorType ??= Text("type") ?? "WorkerError";
                        _requested = Text("requested");
                        _allocated = Bytes("allocated");
                        _reserved = Bytes("reserved");
                        _free = Bytes("free");
                        _limit = Bytes("limit");
                        break;
                }
                break;
            case "chunk-start":
            case "deno-pass":
                _analyzing = _assembling = _restoring = false;
                _scene = Number("index");
                _total = Number("total") ?? _total;
                _tile = _tiles = null;
                _beforeSol = null;
                // A fresh montage emits chunk-start only after checking for
                // a committed shot. Do not infer completion from previews.
                if (_montagePlan && kind == "chunk-start" && _scene == 1 && _saved is null)
                    _saved = 0;
                if (_saved != _scene - 1) _saved = null;
                Track();
                _activeScene = _scene is > 0 ? _scene : null;
                _offset = Number("offset");
                _width = Number("width");
                _height = Number("height");
                _step = null;
                _steps = Number("steps");
                break;
            case "progress":
                _scene = Number("index") ?? _scene;
                _step = Number("step");
                _steps = Number("steps") ?? _steps;
                break;
            case "stage":
                _activeScene = null;
                _analyzing = Text("stage") == "montage-analysis";
                _assembling = Text("stage") == "montage-assembly";
                _restoring = Text("stage") == "ultra-restore";
                if (_assembling || _restoring)
                {
                    _beforeSol = null;
                    _scene = _restoring ? Number("index") : null;
                    _total = _restoring ? Number("total") : null;
                    _saved = _restoring && _scene is > 0 ? _scene - 1 : null;
                    _lastTileEvent = null;
                    _tile = _tiles = _offset = _width = _height = _step = _steps = null;
                    Track();
                }
                break;
            case "cached" or "chunk" when Number("index") is int saved:
                _beforeSol = null;
                _analyzing = false;
                _activeScene = null;
                _total = Number("total") ?? _total;
                _scene = _total > saved ? saved + 1 : null;
                _saved = saved;
                _assembling = saved == _total;
                Track();
                break;
            case "chunk" or "cached" or "verified" or "complete" or "plan" or "analysis":
                _montagePlan = kind == "plan" && Text("generationMode") == "montage";
                _beforeSol = null;
                _analyzing = _assembling = false;
                _activeScene = null;
                break;
            case "ultra-sol-blocked" when !_restoring && Text("type") == "SolRetryUnavailable":
                ErrorType = "SolRetryUnavailable";
                _failedSol = H3WorkerMemory.Sol(value);
                SongClipRecovery.Current?.MemoryRetryUnavailable();
                break;
            case "ultra-oom" when !_restoring && Text("type") == "OutOfMemoryError":
            case "error":
                ErrorType = Text("type") ?? "WorkerError";
                ErrorMessage = Text("message");
                if (ErrorType == "OutOfMemoryError" && !_restoring)
                {
                    _memory = new H3WorkerMemory(value, ErrorMessage);
                    if (kind == "ultra-oom")
                    {
                        _failedSol = H3WorkerMemory.Sol(value);
                        if (Number("passIndex") != 2 && _offset is 0 or null
                            && _memory.FirstSolRetry(value, _activeScene, _retryRows == true) is int tokens)
                            SongClipRecovery.Current?.FirstSolRetry(tokens);
                    }
                    if (_memory.RetryPossible == false || _retryRows == true)
                        SongClipRecovery.Current?.MemoryRetryUnavailable();
                }
                if (ErrorType == "SystemError" && ErrorMessage == "bad BUILD_CONST_KEY_MAP keys argument")
                    RetryScene = _activeScene;
                break;
        }
    }

    internal bool CanRestart(string? worker, bool analyze, bool verify, string? action, bool localRetry) =>
        RetryScene.HasValue && !analyze && !verify && !localRetry && action is null
        && (worker is null || H3DenoMemory.IsRenderer(worker));

    internal string Failure(int pid, int exitCode, bool preferOffload) => JsonSerializer.Serialize(new
    {
        kind = "worker-failure", pid, exitCode, failureType = ErrorType,
        stage = PromptIssue is not null ? "prompt" : _analyzing ? "montage-analysis"
            : _restoring ? "ultra-restore" : _assembling ? "montage-assembly" : _activeScene.HasValue ? "render" : null,
        scene = _scene, promptIssue = PromptIssue,
        total = _total, tile = _tile, tiles = _tiles, tileEvent = _lastTileEvent, childPid = _childPid, childExit = _childExit, saved = _saved,
        requested = (object?)_memory?.Requested ?? _requested, allocated = _memory?.Allocated ?? _allocated,
        reserved = _memory?.Reserved ?? _reserved, free = _memory?.Free ?? _free, limit = _memory?.Limit ?? _limit,
        peak = _memory?.Peak, memoryUnit = _memory is null ? null : "bytes",
        capacity = _memory?.Capacity, reservedUnused = _memory?.ReservedUnused,
        reportedText = _memory?.FromMessage, approximateBytes = _memory?.Approximate, missingMemory = _memory?.Missing,
        totalMiB = _totalMiB, rows = _rows, retryRows = _retryRows, retryPossible = _memory?.RetryPossible,
        beforeSol = _beforeSol, failedSol = _failedSol,
        offset = _offset, width = _width, height = _height, step = _step, steps = _steps, preferOffload
    });
}
