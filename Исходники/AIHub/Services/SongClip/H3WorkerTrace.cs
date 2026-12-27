using System.Text.Json;

namespace AIHub.Services.SongClip;

// Keep only the last reported pass, without prompts, paths or checkpoint payloads.
internal sealed class H3WorkerTrace
{
    private int? _scene, _offset, _width, _height, _step, _steps;
    internal string? ErrorType { get; private set; }
    internal string? ErrorMessage { get; private set; }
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
            case "chunk-start":
            case "deno-pass":
                _scene = Number("index");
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
            case "chunk" or "cached" or "verified" or "complete" or "stage" or "plan":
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
        kind = "worker-failure", pid, exitCode, failureType = ErrorType, scene = _scene,
        offset = _offset, width = _width, height = _height, step = _step, steps = _steps, preferOffload
    });
}
