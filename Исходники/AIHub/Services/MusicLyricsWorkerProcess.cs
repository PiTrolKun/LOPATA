using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AIHub.Services;

/// <summary>One owned acoustic process. A verified GPU probe can continue exactly once with the same Python environment.</summary>
internal sealed class MusicLyricsWorkerProcess(Action<string> emit) : IAsyncDisposable
{
    internal sealed record Outcome(int ExitCode, string Error);
    private readonly StringBuilder _errors = new();
    private Process? _process;
    private Task? _stderr;
    private Task? _stdout;
    private string? _selectedDevice;
    internal bool Ready => _selectedDevice is not null;

    internal static async Task<Outcome> RunAsync(string python, string script, string request,
        Action<string> emit, CancellationToken token, string operation = "Music.LyricsAlignment", TimeSpan? timeoutLimit = null)
    {
        await using var worker = new MusicLyricsWorkerProcess(emit);
        worker.Start(python, [script, "--request", request], operation, false, token);
        return await worker.WaitAsync(operation, timeoutLimit, token);
    }

    private void Start(string python, string[] arguments, string operation, bool waitForRequest, CancellationToken token)
    {
        if (_process is not null) throw new InvalidOperationException("The music worker has already started.");
        var info = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(python)! };
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        info.Environment["PYTHONUTF8"] = "1"; info.Environment["PYTHONUNBUFFERED"] = "1";
        info.Environment["HF_HUB_OFFLINE"] = "1"; info.Environment["TRANSFORMERS_OFFLINE"] = "1";
        if (waitForRequest)
        {
            info.RedirectStandardInput = true;
            info.StandardInputEncoding = new UTF8Encoding(false);
        }
        ManagedPythonLaunch.ScriptArguments(info, arguments);
        token.ThrowIfCancellationRequested();
        _process = OwnedProcessRegistry.Shared.Start(info, operation);
        _stderr = PumpAsync(_process.StandardError, true);
    }

    internal async Task<PythonHardwareSnapshot> ProbeAsync(PythonRuntimeProfile profile, string directory,
        string requested, CancellationToken token)
    {
        var root = Path.GetFullPath(directory);
        const string continuation = """
            sys.stdout.flush()
            line=sys.stdin.readline()
            if line:
                script=sys.argv[1]
                sys.argv=[script,'--request',json.loads(line)]
                runpy.run_path(script,run_name='__main__')
            """;
        var script = ManagedPythonHardwareProbe.Script(profile, requested) + continuation;
        Start(Path.Combine(root, "python.exe"), ["-c", script, MusicLyricsComponentCatalog.WorkerPath],
            "Music.LyricsAlignment", true, token);
        var process = _process!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(ManagedPythonHardwareProbe.ProbeTimeout);
        try
        {
            var output = await PythonRuntimeHealthProbe.ReadBoundedAsync(process.StandardOutput, limit.Token, singleReply: true);
            if (output.Length == 0)
            {
                await process.WaitForExitAsync(limit.Token);
                await _stderr!;
                throw new PythonHardwareProbeException($"Python hardware probe exit {process.ExitCode}: {_errors}");
            }
            var probe = ManagedPythonHardwareProbe.Parse(root, output);
            if (probe.Device != "cpu" && probe.FreeBytes >= MusicLyricsDevicePolicy.MinimumGpuFreeBytes)
                _selectedDevice = probe.Device;
            return probe;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new PythonHardwareProbeException("Python hardware probe timed out.", timedOut: true); }
        finally
        {
            if (!Ready) await DisposeAsync();
        }
    }

    internal async Task<Outcome> ContinueAsync(ManagedPythonSelection runtime, string request, CancellationToken token)
    {
        if (_process is not { } process || _selectedDevice != runtime.Device ||
            !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(runtime.Python), process.StartInfo.FileName) ||
            !Path.IsPathFullyQualified(request)) throw new InvalidOperationException("Python probe and music worker differ.");
        token.ThrowIfCancellationRequested();
        _selectedDevice = null;
        emit("[Probe] reuse_probe=true pid=" + process.Id);
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(), token);
        process.StandardInput.Close();
        return await WaitAsync("Music.LyricsAlignment", null, token);
    }

    private async Task PumpAsync(StreamReader reader, bool error)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            emit(line[..Math.Min(line.Length, 4096)]);
            if (error)
            {
                _errors.AppendLine(line);
                if (_errors.Length > 8192) _errors.Remove(0, _errors.Length - 8192);
            }
        }
    }

    private async Task<Outcome> WaitAsync(string operation, TimeSpan? timeoutLimit, CancellationToken token)
    {
        var process = _process!;
        _stdout = PumpAsync(process.StandardOutput, false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(timeoutLimit ?? TimeSpan.FromMinutes(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(_stdout, _stderr!);
            token.ThrowIfCancellationRequested();
            return new(MusicWorkerExit.Read(process, operation), _errors.ToString());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("Music worker timed out: " + operation); }
        finally { await DisposeAsync(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _process, null) is not { } process) return;
        _selectedDevice = null;
        using (process)
        {
            if (!process.HasExited)
            {
                try { process.Kill(true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(_stdout ?? Task.CompletedTask, _stderr ?? Task.CompletedTask);
        }
    }
}
