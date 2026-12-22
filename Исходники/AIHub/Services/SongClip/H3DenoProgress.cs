using System.Text.Json;
using Lopata.Inspector;

namespace AIHub.Services.SongClip;

// One instance per renderer process. A resumed scene gets a new clock and a new attempt.
internal sealed class H3DenoProgress(bool ultra, Action<string, InspectorDenoProgress, int, int> publish,
    TimeProvider? clock = null)
{
    internal static readonly TimeSpan WarningAfter = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private InspectorDenoProgress? _position;
    private long? _lastProgress;
    private int _offset = -1, _width, _height, _completed, _total;

    private void Report(string stage, InspectorDenoProgress position, bool watch = false)
    {
        _position = position;
        _lastProgress = watch ? _clock.GetTimestamp() : null;
        publish(stage, position, _width, _height);
    }

    // The global Comfy hook repeats the whole scene's fraction for every pass. Only ULTRA has
    // exactly two passes. Give each half the scene's range and keep the raw worker log intact.
    private double? Fraction(double withinPass) =>
        ultra && _position is { PassIndex: 1 or 2 } p && _total >= p.Scene
            ? .08 + .77 * (p.Scene - 1 + (p.PassIndex - 1 + withinPass) / 2) / _total
            : null;

    internal double? Observe(string? kind, JsonElement value)
    {
        int Number(string key, int fallback = 0) => value.TryGetProperty(key, out var item)
            && item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var n) ? n : fallback;
        if (kind == "error") { _lastProgress = null; return null; }
        var index = Number("index");
        if (index <= 0) return null;
        if (kind == "chunk-start")
        {
            _total = Number("total");
            _offset = -1;
            _width = _height = _completed = 0;
            Report("preparing", new(index, 0, 0, 0));
            return null;
        }
        if (_position is not { } current || current.Scene != index) return null;
        if (kind == "deno-pass" && Number("offset", -1) > _offset && Number("steps") > 0)
        {
            _offset = Number("offset");
            _width = Number("width");
            _height = Number("height");
            _completed = 0;
            Report("generating", new(index, current.PassIndex + 1, 0, Number("steps")), watch: true);
            return Fraction(0);
        }
        if (kind is "deno-accelerated" or "chunk")
        {
            Report(kind == "chunk" ? "output_write" : "image_decoding", current with { IdleSeconds = 0 });
            _completed = current.Steps;
            return null;
        }
        var step = Number("step");
        if (kind == "progress")
        {
            // A repeated callback or a different inner counter must not overwrite ULTRA's two-pass scale.
            if (step <= _completed || step > current.Steps || step < current.Step || Number("steps") != current.Steps)
                return ultra ? 0 : null;
            _completed = step;
            Report("generating", new(index, current.PassIndex, step, current.Steps), watch: step < current.Steps);
            return Fraction((double)step / current.Steps);
        }
        var done = Number("blocksDone");
        var total = Number("blocksTotal");
        if (kind != "deno-block" || Number("passIndex") != current.PassIndex ||
            step <= _completed || step > current.Steps || step < current.Step ||
            done <= 0 || done > total || step == current.Step && done <= current.BlocksDone) return null;
        Report("generating", new(index, current.PassIndex, step, current.Steps, done, total), watch: true);
        return Fraction((step - 1 + (double)done / total) / current.Steps);
    }

    // Wait on the same pending read after the notice. Neither a busy GPU nor an unrelated
    // stdout line or preview counts as progress. Never cancel or restart a slow renderer.
    internal async Task<string?> ReadAsync(Task<string?> read, Func<string, Task> warn, CancellationToken token)
    {
        if (_lastProgress is { } since && _position is { } current && !token.IsCancellationRequested)
        {
            var remaining = WarningAfter - _clock.GetElapsedTime(since);
            if (remaining > TimeSpan.Zero)
            {
                try { return await read.WaitAsync(remaining, _clock, CancellationToken.None); }
                catch (TimeoutException) when (!read.IsFaulted)
                {
                    if (read.IsCompleted) return await read;
                }
            }
            if (!token.IsCancellationRequested && !(read.IsCompletedSuccessfully && read.Result is null))
            {
                var elapsed = (int)_clock.GetElapsedTime(since).TotalSeconds;
                Report("generating", current with { IdleSeconds = elapsed });
                await warn(JsonSerializer.Serialize(new
                {
                    kind = "deno-delay", timestampUtc = _clock.GetUtcNow(),
                    index = current.Scene, passIndex = current.PassIndex,
                    step = current.Step, steps = current.Steps, blocksDone = current.BlocksDone,
                    blocksTotal = current.BlocksTotal, idleSeconds = elapsed
                }));
            }
        }
        return await read;
    }
}
