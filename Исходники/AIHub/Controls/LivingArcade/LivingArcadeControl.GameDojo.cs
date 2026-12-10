using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.LivingArcade;

namespace AIHub.Controls;

public sealed partial class LivingArcadeControl
{
    private bool _gameDojoFailed;
    private LivingArcadeGameDojoRuntime? _gameDojoRuntime;
    private LivingArcadeGameDojoQueue? _gameDojoQueue;
    private CancellationTokenSource? _gameDojoCancellation;
    private Task? _gameDojoWork;
    private Task _gameDojoRetirement = Task.CompletedTask;
    private long _gameDojoLastRequest;
    private readonly Queue<double> _gameDojoLatency = new();
    private readonly HashSet<string> _gameDojoVisible = new(StringComparer.Ordinal);
    private readonly HashSet<string> _gameDojoServed = new(StringComparer.Ordinal);
    private int _gameDojoRequested, _gameDojoRejected, _gameDojoStale;

    private void UpdateGameDojo(LivingArcadeSnapshot snapshot)
    {
        if (_gameDojoFailed || !_gameDojoRetirement.IsCompleted
            || _paused || snapshot.IsPaused || snapshot.IsComplete || snapshot.IsDefeated
            || _simulation is not { } simulation || _host is not { IsRunning: true } host) return;
        if (GameDojoBlockedByOtherWork())
        {
            if (_gameDojoRuntime is not null) StopGameDojo();
            return;
        }
        var anyVisible = false;
        foreach (var enemy in snapshot.Enemies)
            if (enemy.Y is >= 0 and <= 1)
            { anyVisible = true; _gameDojoVisible.Add(enemy.Id); }
        if (!anyVisible || _gameDojoWork is { IsCompleted: false }) return;
        var now = Stopwatch.GetTimestamp();
        if (_gameDojoLastRequest != 0 && Stopwatch.GetElapsedTime(_gameDojoLastRequest, now).TotalMilliseconds < 100) return;
        _gameDojoLastRequest = now;
        var runtime = _gameDojoRuntime ??= new();
        try
        {
            if (!runtime.IsReady)
            {
                StartJob(null, null);
                return;
            }
            var enemies = simulation.GameDojoVisibleEnemies();
            var queue = _gameDojoQueue ??= new(simulation.GameDojoQueueSeed);
            var selected = queue.Next(enemies);
            if (selected is null) return;
            if (host.CaptureGameDojoFrame(snapshot, selected.Id, clean: true) is { } image)
                StartJob(simulation.ObserveForGameDojo(selected, enemies), image);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or COMException)
        {
            ReportUnavailable(error);
        }

        void StartJob(GameDojoObservation? scene, BitmapSource? image)
        {
            _gameDojoCancellation?.Dispose();
            _gameDojoCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
            _gameDojoWork = ExecuteGameDojoAsync(runtime, simulation, scene, image, _gameDojoCancellation.Token);
        }
    }

    private async Task ExecuteGameDojoAsync(LivingArcadeGameDojoRuntime runtime, LivingArcadeSimulation simulation,
        GameDojoObservation? scene, BitmapSource? image, CancellationToken token)
    {
        try
        {
            if (scene is null || image is null)
            {
                await Task.Run(() => runtime.WarmAsync(token), token);
                return;
            }
            _gameDojoRequested++;
            var watch = Stopwatch.StartNew();
            var plan = await Task.Run(async () =>
            {
                using var buffer = new MemoryStream();
                var encoder = new JpegBitmapEncoder { QualityLevel = 84 };
                encoder.Frames.Add(BitmapFrame.Create(image)); encoder.Save(buffer);
                return await runtime.DecideAsync(scene, buffer.ToArray(), token).ConfigureAwait(false);
            }, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_simulation, simulation)
                || !ReferenceEquals(_gameDojoRuntime, runtime)) return;
            _gameDojoLatency.Enqueue(watch.Elapsed.TotalMilliseconds);
            if (_gameDojoLatency.Count > 128) _gameDojoLatency.Dequeue();
            if (GameDojoBlockedByOtherWork()) _gameDojoStale++;
            else if (plan is null) _gameDojoRejected++;
            else if (!simulation.TryApplyGameDojoOrder(scene, plan.Value)) _gameDojoStale++;
            else _gameDojoServed.Add(scene.EnemyId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (OperationCanceledException) when (scene is not null) { _gameDojoStale++; }
        catch (HttpRequestException) when (GameDojoBlockedByOtherWork()) { _gameDojoStale++; }
        catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException
            or HttpRequestException or Win32Exception or JsonException or KeyNotFoundException or OperationCanceledException
            or UnauthorizedAccessException or ArgumentException or COMException)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(runtime, _gameDojoRuntime)) ReportUnavailable(error);
        }
    }

    private bool GameDojoBlockedByOtherWork() => _generating || _warming
        || ApplicationBackgroundOperations.Current?.IsRunning == true
        || ApplicationBackgroundOperations.Current?.State?.Phase is BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing;

    private void ReportUnavailable(Exception error)
    {
        _gameDojoFailed = true;
        OwnedProcessRegistry.Log("gamedojo_unavailable", "LivingArcade", detail: error.GetType().Name);
        StopGameDojo();
    }

    private void ResetGameDojoOrders()
    {
        _gameDojoCancellation?.Cancel();
        _simulation?.ClearGameDojoOrders();
        _gameDojoQueue = null;
        if (_gameDojoRequested > 0)
        {
            var timings = _gameDojoLatency.OrderBy(value => value).ToArray();
            var median = Percentile(.5);
            var tail = Percentile(.95);
            OwnedProcessRegistry.Log("gamedojo_battle_sample", "LivingArcade",
                detail: FormattableString.Invariant(
                    $"clean=True; requests={_gameDojoRequested}; seen={_gameDojoVisible.Count}; served={_gameDojoServed.Count}; rejected={_gameDojoRejected}; stale={_gameDojoStale}; median_ms={median:F0}; p95_ms={tail:F0}"));
            double Percentile(double part) => timings.Length == 0 ? 0 : timings[(int)Math.Ceiling(timings.Length * part) - 1];
        }
        _gameDojoLatency.Clear(); _gameDojoVisible.Clear(); _gameDojoServed.Clear();
        _gameDojoRequested = _gameDojoRejected = _gameDojoStale = 0;
    }

    private void StopGameDojo()
    {
        ResetGameDojoOrders();
        if (_gameDojoRuntime is not { } runtime) return;
        _gameDojoRuntime = null;
        var active = _gameDojoWork;
        var cancellation = _gameDojoCancellation;
        _gameDojoCancellation = null;
        _gameDojoRetirement = Task.Run(async () =>
        {
            try { if (active is not null) await active.ConfigureAwait(false); }
            finally
            {
                try { await runtime.DisposeAsync().ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or TimeoutException)
                { OwnedProcessRegistry.Log("gamedojo_retirement_failed", "LivingArcade", detail: error.GetType().Name); }
                finally { cancellation?.Dispose(); }
            }
        });
    }
}
