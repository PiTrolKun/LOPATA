using System.IO;
using System.Text.Json;
using AIHub.Services.Diagnostics;

namespace AIHub.Services.SongClip;

// Project only named, numeric observations. Raw worker logs and previews stay in scratch.
internal sealed class ClipStandEvidence(StandRun run)
{
    private int _starts, _saved, _first, _second, _sol, _completed, _restored, _preview1, _preview2;
    private int _cached, _verified;
    private bool _lipSync, _earlyCache, _memoryFailure;
    internal bool OutOfMemory => _memoryFailure;

    internal void BeginAttempt()
    {
        _memoryFailure = false;
        // A retry after assembly may reuse the committed scene. An unfinished
        // scene must supply its own SOL, sampling and preview evidence.
        if (_saved != 0) return;
        _first = _second = _sol = _preview1 = _preview2 = 0;
        _lipSync = false;
    }

    internal void Preview(SongClipPreviewFrame frame)
    {
        if (frame.Kind != SongClipPreviewKind.Deno || frame.Scene != 1 || frame.Jpeg.Length == 0) return;
        if (frame.Pass == 1) ++_preview1;
        if (frame.Pass == 2) ++_preview2;
    }

    internal async Task ReadAsync(string log, long position)
    {
        if (!File.Exists(log)) return;
        await using var stream = File.OpenRead(log);
        stream.Seek(position, SeekOrigin.Begin);
        using var input = new StreamReader(stream);
        while (await input.ReadLineAsync() is { } line)
        {
            if (!line.StartsWith("@motion ", StringComparison.Ordinal)) continue;
            try
            {
                using var record = JsonDocument.Parse(line.AsMemory(8));
                Observe(record.RootElement);
            }
            catch (JsonException) { run.Metric("incomplete_worker_event", 1); }
        }
    }

    internal void Observe(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return;
        string? Text(string name) => item.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;
        long? Number(string name) => H3WorkerMemory.Count(item, name);
        void Numbers(string prefix, params string[] keys)
        {
            foreach (var key in keys)
                if (Number(key) is long value) run.Metric(prefix + key, value);
        }
        switch (Text("kind"))
        {
            case "worker-start":
                Numbers("worker.", "pid");
                break;
            case "chunk-start" when Number("index") == 1: ++_starts; break;
            case "chunk" when Number("index") == 1: ++_saved; break;
            case "cached" when Number("index") == 1:
                _earlyCache |= _saved == 0;
                ++_cached;
                break;
            case "verified": ++_verified; break;
            case "complete": ++_completed; break;
            case "deno-pass" when Number("index") == 1:
                if (Number("offset") == 0 && Number("steps") == 10 && Number("width") == 512 && Number("height") == 288)
                    ++_first;
                if (Number("offset") == 10 && Number("steps") == 3 && Number("width") == 2048 && Number("height") == 1152)
                    ++_second;
                Numbers("pass.", "index", "offset", "steps", "width", "height");
                break;
            case "deno-lip-sync" when Number("index") == 1:
                _lipSync = Text("mode") == "enhanced" && Number("step") == 3;
                Numbers("lip.", "step");
                break;
            case "vovr" when Text("phase") == "saved" && Number("index") == 1:
                ++_restored;
                break;
            case "ultra-vram":
                Numbers("gpu.", "totalMiB", "rows");
                if (H3WorkerMemory.Flag(item, "retry") is bool retry) run.Metric("gpu.retry", retry ? 1 : 0);
                break;
            case "ultra-sol" when Number("index") == 1 && Number("passIndex") == 1:
                if (Number("tokens") > 0 && Number("solHeadsPerGroup") > 0) ++_sol;
                if (Number("step") == 9) run.Metric("sol.step9", 1);
                Numbers("sol.", "step", "evaluation", "block", "tokens", "solHeadsPerGroup", "rows");
                Numbers("sol.bytes.", "allocated", "reserved", "free", "peak", "limit", "requested");
                break;
            case "ultra-oom":
                Numbers("oom.", "step", "evaluation", "block", "tokens", "solHeadsPerGroup", "rows");
                Numbers("oom.bytes.", "allocated", "reserved", "free", "peak", "limit", "requested");
                break;
            case "ultra-sol-blocked" when Text("type") == "SolRetryUnavailable":
                _memoryFailure = true;
                run.Metric("sol.retry_blocked", 1);
                Numbers("sol.blocked.", "step", "tokens", "solHeadsPerGroup", "rows");
                break;
            case "worker-failure":
                _memoryFailure |= Text("failureType") is "OutOfMemoryError" or "SolRetryUnavailable";
                Numbers("fault.", "scene", "offset", "step", "steps", "exitCode");
                Numbers("fault.bytes.", "allocated", "reserved", "free", "peak", "limit", "requested");
                if (item.TryGetProperty("approximateBytes", out var fields) && fields.ValueKind == JsonValueKind.Array)
                    run.Metric("fault.rounded", fields.GetArrayLength());
                if (Text("failureType") == "OutOfMemoryError") run.Metric("fault.oom", 1);
                break;
        }
    }

    internal void ValidateRender()
    {
        run.Metric("starts", _starts);
        run.Metric("saved", _saved);
        run.Metric("pass1", _first);
        run.Metric("pass2", _second);
        run.Metric("sol_events", _sol);
        run.Metric("vovr_saved", _restored);
        run.Metric("preview_pass1", _preview1);
        run.Metric("preview_pass2", _preview2);
        if (_earlyCache || _starts == 0 || _saved != 1 || _first == 0 || _second == 0
            || _sol == 0 || _restored == 0 || !_lipSync || _completed == 0)
            run.Fail("ClipRoute");
        if (_preview1 == 0 || _preview2 == 0) run.Unavailable("ClipPreview");
    }

    internal void ValidateResume()
    {
        run.Metric("resume.cached", _cached);
        run.Metric("resume.verified", _verified);
        run.Metric("resume.generated", _starts);
        if (_cached != 1 || _verified != 1 || _starts != 0 || _saved != 0 || _sol != 0 || _completed != 0
            || _first != 0 || _second != 0 || _restored != 0 || _preview1 + _preview2 != 0)
            run.Fail("ClipResume");
    }
}
