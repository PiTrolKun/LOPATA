using System.ComponentModel;
using System.Diagnostics;
using Lopata.Updates;

namespace Lopata.Updater;

internal sealed class IslandServicingException(string message, Exception? inner = null) : IOException(message, inner);

internal sealed class IslandUpdateHandoff(Mutex guard, bool restartAfterUpdate) : IDisposable
{
    private const string Instance = @"Local\LOPATA.NabyScape";

    public bool RestartAfterUpdate { get; } = restartAfterUpdate;

    public static async Task<IslandUpdateHandoff?> CloseAsync(string applicationDirectory, Action closing,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var executable = SafeUpdatePath.Resolve(applicationDirectory, "NabyScape/LopataIsland.exe");
        if (!File.Exists(executable)) return null;

        // The Island accepts startup only when it creates this object. Keep it alive until servicing finishes.
        var guard = new Mutex(false, Instance + ".Desktop");
        try
        {
            using var current = Process.GetCurrentProcess();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            bool notified = false;
            bool exitRequested = false;
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var (installed, other) = RunningIslands(executable, current.SessionId);
                if (!installed)
                {
                    if (!other) return new(guard, exitRequested);
                    guard.Dispose();
                    return null;
                }
                if (other)
                    throw new IslandServicingException("A different Island uses the same session exit signal.");
                if (!notified)
                {
                    closing();
                    notified = true;
                }
                if (!exitRequested && EventWaitHandle.TryOpenExisting(Instance + ".Exit", out var signal))
                {
                    using (signal) exitRequested = signal.Set();
                }
                await Task.Delay(150, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            guard.Dispose();
            throw new IslandServicingException("The Island did not release its installation files.");
        }
        catch
        {
            guard.Dispose();
            throw;
        }
    }

    private static (bool Installed, bool Other) RunningIslands(string executable, int session)
    {
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        bool installed = false;
        bool other = false;
        try
        {
            foreach (var process in candidates)
            {
                try
                {
                    if (process.SessionId != session || process.HasExited) continue;
                    var path = process.MainModule?.FileName;
                    if (string.Equals(path, executable, StringComparison.OrdinalIgnoreCase)) installed = true;
                    else other = true;
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception error)
                {
                    throw new IslandServicingException("Could not verify the running Island executable.", error);
                }
            }
            return (installed, other);
        }
        finally
        {
            foreach (var process in candidates) process.Dispose();
        }
    }

    public void Dispose() => guard.Dispose();
}
