using Lopata.Inspector;

namespace Lopata.PcInspector;

// One worker, adapter, scene and pass. Keep the last moving baseline across sparse
// block completions during a long stall. Do not compare idle and working devices.
internal sealed class DenoTemperatureHistory
{
    private readonly Queue<(DateTimeOffset At, double Degrees)> _recent = new();
    private (int Pid, DateTimeOffset? Start, int Scene, int Pass)? _scope;
    private string? _adapter;
    private DateTimeOffset _lastProgress;
    private DateTimeOffset? _lastMeasurement;
    private (double Median, int Count)? _working;

    private void Reset()
    {
        _scope = null;
        _adapter = null;
        _lastMeasurement = null;
        _working = null;
        _recent.Clear();
    }

    internal void Update(InspectorEvent item)
    {
        if (item.Stage != "generating" || item.Engine != "SongClip.Deno" || item.ProcessId <= 0)
        {
            Reset();
            return;
        }
        if (item.DenoProgress is not { PassIndex: > 0, IdleSeconds: 0 } progress) return;
        var scope = (item.ProcessId, item.ProcessStartedUtc, progress.Scene, progress.PassIndex);
        if (_scope != scope)
        {
            Reset();
            _scope = scope;
        }
        else if (item.TimestampUtc - _lastProgress >= TimeSpan.FromMinutes(2))
        {
            // A single late block after a delay must not redefine normal working temperature.
            _recent.Clear();
        }
        else if (progress.Step > 0 && _recent.Count >= 15 && _lastMeasurement is { } measured &&
            Math.Abs((item.TimestampUtc - measured).TotalSeconds) <= 5 &&
            item.TimestampUtc - _recent.Peek().At >= TimeSpan.FromSeconds(15))
        {
            var sorted = _recent.Select(v => v.Degrees).Order().ToArray();
            _working = (sorted[sorted.Length / 2], sorted.Length);
        }
        _lastProgress = item.TimestampUtc;
    }

    internal void Sample(DateTimeOffset now, GpuConsumer? worker, InspectorGpuSample? gpu)
    {
        if (_scope is not { } scope || worker is null || worker.Pid != scope.Pid ||
            gpu is null || !worker.Adapter.Equals(gpu.Adapter, StringComparison.OrdinalIgnoreCase)) return;
        if (!gpu.Adapter.Equals(_adapter, StringComparison.OrdinalIgnoreCase))
        {
            _adapter = gpu.Adapter;
            _lastMeasurement = null;
            _recent.Clear();
            _working = null;
        }
        if (gpu.TemperatureCelsius is not (> 0 and <= 150)) return;
        // Missing telemetry, sleep and repeated snapshots are not sustained cooling.
        if (_lastMeasurement is { } last)
        {
            if (now <= last) return;
            if (now - last > TimeSpan.FromSeconds(5)) _recent.Clear();
        }
        _lastMeasurement = now;
        while (_recent.TryPeek(out var oldest) && now - oldest.At > TimeSpan.FromMinutes(2))
            _recent.Dequeue();
        _recent.Enqueue((now, gpu.TemperatureCelsius.Value));
    }

    internal InspectorDenoTemperature? Compare(InspectorEvent item)
    {
        if (_scope is not { } scope || _working is not { } baseline || _adapter is null ||
            !InspectorObserver.IsDenoDelay(item) || item.DenoProgress is not { IdleSeconds: >= 120 } p ||
            (p.Scene, p.PassIndex) != (scope.Scene, scope.Pass) ||
            item.ProcessId > 0 && item.ProcessId != scope.Pid ||
            item.ProcessStartedUtc is { } start && start != scope.Start ||
            item.TimestampUtc - _lastProgress < TimeSpan.FromMinutes(2) || _recent.Count < 60) return null;
        var end = _recent.Last().At;
        var span = (int)(end - _recent.Peek().At).TotalSeconds;
        if (span < 90 || Math.Abs((item.TimestampUtc - end).TotalSeconds) > 5) return null;
        var sorted = _recent.Select(v => v.Degrees).Order().ToArray();
        return new(_adapter, baseline.Median, sorted[sorted.Length / 2], sorted[sorted.Length * 9 / 10],
            baseline.Count, sorted.Length, span);
    }
}
