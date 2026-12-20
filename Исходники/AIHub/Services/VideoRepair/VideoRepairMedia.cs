using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using AIHub.Services.ImageLayers;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VideoRepair;

// The CPU media worker uses the existing OpenCV interpreter and the same PyAV
// wheel as the H3 worker. It never imports torch or reserves a GPU.
internal class VideoRepairMedia(string libraries)
{
    internal virtual string Python => LayerRasterRuntime.Python;
    internal string Cv => Path.Combine(Path.GetDirectoryName(LayerRasterRuntime.Python)!, "Lib", "site-packages");
    internal string Libraries { get; } = libraries;
    internal string Ffmpeg => Path.Combine(VideoRuntime.DirectoryPath, "ffmpeg.exe");
    internal string Ffprobe => Path.Combine(VideoRuntime.DirectoryPath, "ffprobe.exe");

    internal async Task RunAsync(string scriptName, string requestPath, Action<string> log, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        if (scriptName != "media.py") throw new ArgumentException(nameof(scriptName));
        var script = VideoRepairCatalog.Script(scriptName);
        await VideoRepairCatalog.VerifyToolsAsync(false, token, log);
        var info = StartInfo(LayerRasterRuntime.Python);
        ManagedPythonLaunch.ScriptArguments(info, ["-c", """
            import runpy
            sys.path[:0]=[_lopata_extended_path(p) for p in sys.argv[1:4]]
            sys.argv=sys.argv[4:]
            runpy.run_path(sys.argv[0],run_name='__main__')
            """, VideoRepairCatalog.Tools, Libraries, Cv, script, Path.GetFullPath(requestPath)],
            extendedImportRoot: VideoH3Runtime.RuntimeRoot);
        await RunWorkerAsync(info, log, log, token);
    }

    protected static ProcessStartInfo StartInfo(string python) => new(python)
    {
        UseShellExecute = false, CreateNoWindow = true,
        ArgumentList = { "-u", "-X", "utf8" },
        RedirectStandardOutput = true, RedirectStandardError = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
    };

    protected static async Task RunWorkerAsync(ProcessStartInfo info, Action<string> output, Action<string> log,
        CancellationToken token, ManagedPythonSelection? backend = null, string? modelId = null, Func<Task>? validate = null,
        Func<string?>? workerFailure = null)
    {
        token.ThrowIfCancellationRequested();
        var component = backend is null ? "VideoRepair.Media" : "VideoRepair.H3";
        using var process = await ApplicationInspector.StartWorkerAsync(info, component, token,
            backend?.Entry.Id, backend?.Device, modelId, inspect: backend is not null);
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception)
            { OwnedProcessRegistry.Log("worker_stop_failed", component, detail: error.Message); }
        }
        using var cancellation = token.Register(Stop);
        var errors = new StringBuilder();
        async Task DrainAsync(StreamReader stream, bool stderr)
        {
            try
            {
                while (await stream.ReadLineAsync() is { } line)
                {
                    if (stderr)
                    {
                        errors.AppendLine(line);
                        if (errors.Length > 16384) errors.Remove(0, errors.Length - 8192);
                        log(line);
                    }
                    else output(line);
                }
            }
            catch { Stop(); throw; }
        }
        try
        {
            // Wait even after cancellation. A paused or retried edit may reuse
            // its snapshot only after Python and its ffmpeg children have exited.
            await Task.WhenAll(DrainAsync(process.StandardOutput, false), DrainAsync(process.StandardError, true),
                process.WaitForExitAsync(CancellationToken.None));
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw VideoGenerationWorkerCrashException.FromExit(process.ExitCode, FailureText(workerFailure?.Invoke(), errors.ToString()));
            if (validate is not null) await validate();
            token.ThrowIfCancellationRequested();
            ApplicationInspector.WorkerFinished(process);
        }
        catch (Exception error)
        {
            await ApplicationInspector.WorkerFailedAsync(process, error, token, errors.ToString());
            token.ThrowIfCancellationRequested();
            if (error.Message is not ("VideoRepair.NeedMask" or "VideoRepair.SurfaceMotion"
                or "VideoRepair.Length" or "VideoRepair.Timestamps"))
                ComponentAuditFailures.Report(error);
            throw;
        }
    }

    // Keep the entire traceback in diagnostics. Surface the worker's explicit
    // reason or the last exception, including any localizable application key.
    internal static string FailureText(string? reason, string diagnostic)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? diagnostic.Trim() : reason.Trim();
        if (text.Length == 0) return "VideoEditor.RuntimeFailed";
        if (text.StartsWith("Traceback ", StringComparison.Ordinal)) text = text[(text.LastIndexOf('\n') + 1)..].Trim();
        foreach (var prefix in new[] { "RuntimeError: ", "ValueError: ", "OSError: " })
            if (text.StartsWith(prefix, StringComparison.Ordinal)) text = text[prefix.Length..];
        return text;
    }
}
