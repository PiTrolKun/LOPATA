using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Lopata.Network;

namespace AIHub.Services;

internal sealed class NetworkPeerActivity
{
    private readonly Dictionary<(int Pid, DateTime Started), NetworkActivitySnapshot> _previous = [];
    private readonly string _hostPath;
    private readonly string _islandPath;
    private readonly int _sessionId;

    internal NetworkPeerActivity()
    {
        using var self = Process.GetCurrentProcess();
        _sessionId = self.SessionId;
        _hostPath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AIHub.exe");
        _islandPath = Path.Combine(AppContext.BaseDirectory, "NabyScape", "LopataIsland.exe");
    }

    internal Dictionary<int, DateTime> FindProcesses()
    {
        var result = new Dictionary<int, DateTime>();
        foreach (int pid in OwnedProcessRegistry.Shared.GetResourceProcessIds())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                result[pid] = process.StartTime.ToUniversalTime();
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or Win32Exception) { }
        }

        AddInstalledProcesses(_hostPath, result);
        AddInstalledProcesses(_islandPath, result);
        NetworkWebViewTracking.AddProcesses(result);
        return result;
    }

    private void AddInstalledProcesses(string executable, Dictionary<int, DateTime> result)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (process)
            {
                try
                {
                    if (!result.ContainsKey(process.Id) && process.SessionId == _sessionId &&
                        string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                        result[process.Id] = process.StartTime.ToUniversalTime();
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            }
        }
    }

    internal NetworkActivitySnapshot ReadActivity(Dictionary<int, DateTime> processes, long previousTime, long now)
    {
        long received = 0, sent = 0, lastReceive = 0, lastSend = 0;
        var after = DateTime.UtcNow - Stopwatch.GetElapsedTime(previousTime, now);
        foreach (var (pid, started) in processes)
        {
            if (pid == Environment.ProcessId || SharedNetworkActivity.Read(pid, started) is not { } sample) continue;
            var identity = (pid, started);
            if (_previous.TryGetValue(identity, out var previous) || started >= after)
            {
                received += Math.Max(0, sample.ReceivedBytes - previous.ReceivedBytes);
                sent += Math.Max(0, sample.SentBytes - previous.SentBytes);
            }
            _previous[identity] = sample;
            if (sample.ReceivedAt <= now) lastReceive = Math.Max(lastReceive, sample.ReceivedAt);
            if (sample.SentAt <= now) lastSend = Math.Max(lastSend, sample.SentAt);
        }

        foreach (var identity in _previous.Keys.ToArray())
            if (!processes.TryGetValue(identity.Pid, out var started) || started != identity.Started)
                _previous.Remove(identity);

        return new NetworkActivitySnapshot(received, sent, lastReceive, lastSend);
    }
}
