using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AIHub.Services;

/// <summary>Sequential requests over the private stdin/stdout of an owned Python process.</summary>
internal sealed class ResidentPythonWorker : IAsyncDisposable
{
    private const string Reply = "@resident ";
    private readonly Process _process;
    private readonly Task _stderr;
    private readonly StringBuilder _errors = new();

    private ResidentPythonWorker(Process process)
    {
        _process = process;
        _stderr = DrainErrorsAsync();
    }

    internal static async Task<ResidentPythonWorker> StartAsync(ProcessStartInfo info, string operation,
        CancellationToken token, string? inspectedDevice = null)
    {
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        info.StandardOutputEncoding = Encoding.UTF8;
        info.StandardErrorEncoding = Encoding.UTF8;
        token.ThrowIfCancellationRequested();
        return new(await ApplicationInspector.StartWorkerAsync(info, operation, token, backend: "python",
            device: inspectedDevice, inspect: inspectedDevice is not null));
    }

    internal int Pid => _process.Id;
    internal bool IsAlive => !_process.HasExited;

    internal async Task RunAsync<T>(T request, Action<string> log, CancellationToken token)
    {
        try { await RequestAsync(request, log, token); }
        catch (Exception error)
        {
            await ApplicationInspector.WorkerFailedAsync(_process, error, token, reportDiagnostic: false);
            throw;
        }
    }

    private async Task RequestAsync<T>(T request, Action<string> log, CancellationToken token)
    {
        await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token);
        await _process.StandardInput.FlushAsync(token);
        while (await _process.StandardOutput.ReadLineAsync(token) is { } line)
        {
            if (!line.StartsWith(Reply, StringComparison.Ordinal))
            {
                log(line);
                continue;
            }
            using var json = JsonDocument.Parse(line.AsSpan(Reply.Length).ToString());
            if (json.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return;
            throw new IOException(json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String
                ? error.GetString() : "Invalid worker acknowledgement.");
        }
        token.ThrowIfCancellationRequested();
        lock (_errors) throw new IOException($"Worker {Pid} exited before completing its request. {_errors}");
    }

    private async Task DrainErrorsAsync()
    {
        while (await _process.StandardError.ReadLineAsync() is { } line)
            lock (_errors)
            {
                _errors.AppendLine(line);
                if (_errors.Length > 8192) _errors.Remove(0, _errors.Length - 8192);
            }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            try { _process.StandardInput.Close(); } catch (IOException) { }
            try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)); }
            catch (TimeoutException)
            {
                try { _process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (_process.HasExited) { }
                catch (System.ComponentModel.Win32Exception) when (_process.HasExited) { }
                await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            }
            await _stderr;
            ApplicationInspector.WorkerFinished(_process);
        }
        finally { _process.Dispose(); }
    }
}
