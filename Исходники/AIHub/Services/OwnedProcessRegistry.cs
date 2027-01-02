using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace AIHub.Services;

/// <summary>Owns only processes started here; never adopts or kills by executable name.</summary>
public sealed class OwnedProcessRegistry : IDisposable
{
    public static OwnedProcessRegistry Shared { get; } = new();
    private readonly object _gate = new();
    private readonly Dictionary<int, Entry> _entries = [];
    private bool _disposed, _emergencyActive, _emergencyBlocked;
    public static string LogDirectory => Path.Combine(AppDataPaths.BaseDirectory, "Diagnostics", "Processes");
    private static readonly object LogGate = new();
    private sealed record Entry(Process Monitor, WindowsProcessJob Job, string Component, DateTime Started)
    {
        internal TaskCompletionSource Removed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    public sealed record Snapshot(int Pid, string Component, DateTime Started, long MemoryBytes);

    public Process Start(ProcessStartInfo info, string component)
    {
        var process = new Process { StartInfo = info };
        try { Start(process, component); return process; }
        catch { process.Dispose(); throw; }
    }

    public bool Start(Process process, string component)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            GuardStart(component);
            if (process.StartInfo.UseShellExecute) throw new ArgumentException("External shell launches cannot be owned workers.");
            process.StartInfo.CreateNoWindow = true;
            process.StartInfo.WindowStyle = ProcessWindowStyle.Hidden;
            ManagedWorkStorage.Current.SetWorkerTemporary(process.StartInfo);
            var job = new WindowsProcessJob();
            try
            {
                if (!process.Start()) throw new InvalidOperationException("Worker did not start.");
                // Attach immediately, before readiness checks, output pumps or user callbacks.
                // Process.Start cannot atomically assign a Job; native console launches below use suspension.
                try { job.Assign(process); }
                catch (Win32Exception) when (process.HasExited) { job.Dispose(); return true; }
                Register(process, job, component);
                return true;
            }
            catch (Exception ex)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception stop) when (stop is InvalidOperationException or Win32Exception) { }
                job.Dispose();
                Log("start_failed", component, null, ex.GetType().Name);
                throw;
            }
        }
    }

    public Process StartConsole(ProcessStartInfo info, string component, string logPath, int? cpuMaxPercent = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            GuardStart(component);
            ManagedWorkStorage.Current.SetWorkerTemporary(info);
            var job = new WindowsProcessJob(cpuMaxPercent);
            try
            {
                var process = WindowsConsoleProcess.Start(info, job, logPath);
                try { Register(process, job, component); return process; }
                catch { job.Dispose(); process.Dispose(); throw; }
            }
            catch { job.Dispose(); throw; }
        }
    }

    internal TimeSpan? AccountedCpuTime(int pid)
    {
        lock (_gate) return _entries.TryGetValue(pid, out var entry) ? entry.Job.AccountedCpuTime() : null;
    }

    private void Register(Process process, WindowsProcessJob job, string component)
    {
        if (process.HasExited) { Log("exited", component, process.Id, process.ExitCode.ToString()); job.Dispose(); return; }
        Process monitor;
        try { monitor = Process.GetProcessById(process.Id); }
        catch (ArgumentException) when (process.HasExited) { job.Dispose(); Log("exited", component, process.Id); return; }
        try
        {
            _ = monitor.SafeHandle; // Pin identity now; PID reuse must never redirect cleanup.
            var started = process.StartTime.ToUniversalTime();
            if (monitor.StartTime.ToUniversalTime() != started) throw new InvalidOperationException("Background.Stop.PlanChanged");
            _entries.Add(process.Id, new(monitor, job, component, started));
            Log("started", component, process.Id, $"started={started:O}");
        }
        catch (Exception ex) when ((ex is InvalidOperationException or Win32Exception) && process.HasExited)
        { monitor.Dispose(); job.Dispose(); Log("exited", component, process.Id); return; }
        catch { monitor.Dispose(); throw; }
        var pid = process.Id;
        // A blocked dispatcher must not delay orphan retirement or registry cleanup.
        _ = Task.Run(() => ObserveExitAsync(pid, monitor));
    }

    private async Task ObserveExitAsync(int pid, Process monitor)
    {
        try
        {
            await monitor.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // A failed wait does not grant permission to terminate a still-running root.
            // A concurrent explicit STOP can also have disposed the monitor.
            lock (_gate)
            {
                if (!_entries.TryGetValue(pid, out var current) || !ReferenceEquals(current.Monitor, monitor)) return;
                Log("worker_wait_failed", current.Component, pid, ex.GetType().Name);
            }
            try { await Task.Run(monitor.WaitForExit).ConfigureAwait(false); }
            catch (Exception retry) when (retry is InvalidOperationException or Win32Exception) { return; }
        }
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(pid, out entry!) || !ReferenceEquals(entry.Monitor, monitor)) return;
        }
        // The parent exiting is not proof its children exited. Keep the Job and entry
        // until its kernel active count is zero, including if STOP races this callback.
        try
        {
            if (entry.Job.HasActiveProcesses())
            {
                // A signalled root can still count as active during kernel teardown.
                // Give accounting time to settle. Explicit STOP has its own immediate path.
                await entry.Job.RetireDescendantsAsync(pid, () =>
                    Log("retiring_descendants", entry.Component, pid)).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is ObjectDisposedException or Win32Exception or TimeoutException)
        {
            lock (_gate) if (!_disposed)
            {
                Log("worker_retirement_unconfirmed", entry.Component, pid, error.GetType().Name);
                return; // A retry can still stop the pinned Job.
            }
        }
        Remove(pid, entry);
    }

    private void Remove(int pid, Entry entry)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(pid, out var current) || !ReferenceEquals(current, entry)) return;
            var monitor = entry.Monitor;
            int? exit = null;
            try { exit = monitor.ExitCode; } catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            Log("exited", entry.Component, pid, exit?.ToString());
            _entries.Remove(pid);
            entry.Job.Dispose();
            monitor.Dispose();
            entry.Removed.TrySetResult();
        }
    }

    internal HashSet<int> GetResourceProcessIds()
    {
        var result = new HashSet<int> { Environment.ProcessId };
        lock (_gate)
            foreach (var (pid, entry) in _entries)
            {
                if (!entry.Monitor.HasExited) result.Add(pid);
                entry.Job.CollectProcessIds(result);
            }
        return result;
    }

    public IReadOnlyList<Snapshot> GetSnapshot()
    {
        lock (_gate)
        {
            var result = new List<Snapshot>();
            foreach (var (pid, entry) in _entries)
            {
                try { entry.Monitor.Refresh(); if (!entry.Monitor.HasExited) result.Add(new(pid, entry.Component, entry.Started, entry.Monitor.WorkingSet64)); }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            }
            return result;
        }
    }

    public Task StopAndWaitAsync(int pid)
    {
        lock (_gate) {
            // Only a pinned identity started by this registry may be stopped.
            return _entries.TryGetValue(pid, out var entry) ? StopEntryAsync(pid, entry) : Task.CompletedTask;
        }
    }

    private async Task StopEntryAsync(int pid, Entry entry)
    {
        Task stopped;
        lock (_gate)
        {
            if (!_entries.TryGetValue(pid, out var current) || !ReferenceEquals(current, entry)) return;
            stopped = entry.Job.TerminateAndWaitAsync();
        }
        await stopped.ConfigureAwait(false);
        Remove(pid, entry);
    }

    internal Task DrainForExitAsync()
    {
        lock (_gate) return Task.WhenAll(_entries.ToArray().Select(pair => StopEntryAsync(pair.Key, pair.Value)));
    }

    internal static bool IsEmergencyExempt(string component) => component.StartsWith("VoiceInput.", StringComparison.Ordinal);
    private void GuardStart(string component)
    {
        if (!IsEmergencyExempt(component)) BackgroundOperationExecution.CheckAttempt();
        if ((_emergencyActive || _emergencyBlocked) && !IsEmergencyExempt(component))
            throw new InvalidOperationException("Background.Stop.InProgress");
    }

    internal IReadOnlyList<EmergencyStopWorker> EmergencyWorkers()
    {
        lock (_gate) return _entries.Where(pair => !IsEmergencyExempt(pair.Value.Component))
            .Select(pair => new EmergencyStopWorker(pair.Key, pair.Value.Component, pair.Value.Started)).ToArray();
    }

    internal EmergencyLease FreezeForEmergencyStop(IReadOnlyList<EmergencyStopWorker> reviewed)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_emergencyActive) throw new InvalidOperationException("Background.Stop.InProgress");
            var identities = reviewed.ToHashSet();
            var current = _entries.Where(pair => !IsEmergencyExempt(pair.Value.Component)).ToArray();
            if (current.Any(pair => !identities.Contains(new(pair.Key, pair.Value.Component, pair.Value.Started))))
                throw new InvalidOperationException("Background.Stop.PlanChanged");
            _emergencyActive = true;
            return new(this, current.Select(pair => new EmergencyStopWorker(pair.Key, pair.Value.Component, pair.Value.Started)).ToArray());
        }
    }

    internal sealed class EmergencyLease(OwnedProcessRegistry owner, EmergencyStopWorker[] workers) : IDisposable
    {
        private bool _mutated, _complete;
        internal bool Forced { get; private set; }
        internal void MarkStopping() => _mutated = true;
        internal async Task StopAndWaitAsync()
        {
            Task drained;
            lock (owner._gate)
                drained = Task.WhenAll(workers.Select(worker => owner._entries.GetValueOrDefault(worker.Pid)?.Removed.Task ?? Task.CompletedTask));
            // Give cancellation handlers a bounded opportunity to complete normal shutdown.
            if (!drained.IsCompleted) await Task.WhenAny(drained, Task.Delay(350)).ConfigureAwait(false);
            var tasks = new List<Task>();
            lock (owner._gate)
            {
                // The registry pins a process and its Job at start. An exited/reused PID
                // can never redirect this operation to another process or to dictation.
                foreach (var worker in workers)
                {
                    if (!owner._entries.TryGetValue(worker.Pid, out var entry)) continue;
                    if (entry.Component != worker.Component || entry.Started != worker.Started)
                        throw new InvalidOperationException("Background.Stop.PlanChanged");
                    Forced = true;
                    Log("stop_force_worker", worker.Component, worker.Pid, $"started={worker.Started:O}");
                    tasks.Add(owner.StopEntryAsync(worker.Pid, entry));
                }
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
            await drained.ConfigureAwait(false);
            if (owner.EmergencyWorkers().Count > 0) throw new InvalidOperationException("Background.Stop.WorkerActive");
        }
        internal void Complete() => _complete = true;
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._emergencyActive = false;
                if (_mutated) owner._emergencyBlocked = !_complete;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var (pid, entry) in _entries)
            {
                Log("owner_shutdown", entry.Component, pid);
                entry.Job.Dispose();
                // ObserveExit owns disposal of the monitor after its wait completes.
            }
        }
    }

    internal static void Log(string kind, string component, int? pid = null, string? detail = null)
    {
        try
        {
            lock (LogGate)
            {
                Directory.CreateDirectory(LogDirectory);
                var path = Path.Combine(LogDirectory, "processes.jsonl");
                if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
                    File.Move(path, path + ".previous", true);
                File.AppendAllText(path, JsonSerializer.Serialize(new { at = DateTime.UtcNow, owner = Environment.ProcessId, kind, component, pid, detail }) + "\n");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        VoiceNotifications.VoiceNotificationEvents.ModelLog(kind, component);
    }
}
