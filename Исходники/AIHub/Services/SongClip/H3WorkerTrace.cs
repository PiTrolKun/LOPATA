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
        int? Number(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number
            && item.TryGetInt32(out var n) ? n : null;
        string? Text(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String
            ? item.GetString() : null;
        switch (kind)
        {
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
                _tile = _tiles = _saved = null;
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
                    _scene = _restoring ? Number("index") : null;
                    _total = _restoring ? Number("total") : null;
                    _saved = _restoring && _scene is > 0 ? _scene - 1 : null;
                    _lastTileEvent = null;
                    _tile = _tiles = _offset = _width = _height = _step = _steps = null;
                    Track();
                }
                break;
            case "cached" or "chunk" when Number("index") is int saved:
                _analyzing = false;
                _activeScene = null;
                _total = Number("total") ?? _total;
                _scene = _total > saved ? saved + 1 : null;
                _saved = saved;
                _assembling = saved == _total;
                Track();
                break;
            case "chunk" or "cached" or "verified" or "complete" or "plan" or "analysis":
                _analyzing = _assembling = false;
                _activeScene = null;
                break;
            case "error" when ErrorType is null:
                // Preserve the first failure even when shutdown produces another event.
                ErrorType = Text("type") ?? "WorkerError";
                ErrorMessage = Text("message");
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
            : _restoring ? "ultra-restore" : _assembling ? "montage-assembly" : null,
        scene = _scene, promptIssue = PromptIssue,
        total = _total, tile = _tile, tiles = _tiles, tileEvent = _lastTileEvent, childPid = _childPid, childExit = _childExit, saved = _saved,
        requested = _requested, allocated = _allocated, reserved = _reserved, free = _free, limit = _limit,
        offset = _offset, width = _width, height = _height, step = _step, steps = _steps, preferOffload
    });
}
