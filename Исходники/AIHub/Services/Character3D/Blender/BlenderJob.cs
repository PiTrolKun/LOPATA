using System.Diagnostics;
using System.IO;
using System.Text;
using Lopata.Updates;

namespace AIHub.Services.Character3D;

/// <summary>A one-shot Blender process. No executable, flag, file name or Python source comes from the scene.</summary>
internal static class BlenderJob
{
    internal static async Task RunAsync(string executable, string directory, string jobId, CancellationToken token)
    {
        var scriptPath = Path.Combine(directory, "render.py");
        await using (var source = typeof(BlenderJob).Assembly.GetManifestResourceStream("AIHub.Character3D.RenderBlender")
            ?? throw new InvalidDataException("Character3D.BlenderMissing"))
        await using (var script = new FileStream(scriptPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await source.CopyToAsync(script, token);
        SafeUpdatePath.RejectLinks(scriptPath);
        using var scriptLock = File.OpenRead(scriptPath);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            // CreateProcess still caps its working directory at MAX_PATH on Windows.
            WorkingDirectory = Path.GetDirectoryName(executable)!, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var key in start.Environment.Keys.Where(k =>
            k.StartsWith("BLENDER_", StringComparison.OrdinalIgnoreCase) ||
            k.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase) ||
            k.StartsWith("CYCLES_", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("OCIO", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["BLENDER_USER_RESOURCES"] = Directory.CreateDirectory(Path.Combine(directory, "profile")).FullName;
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        foreach (var arg in new[] { "--background", "--factory-startup", "--disable-autoexec", "--offline-mode",
            "--python-exit-code", "17", "--python", scriptPath, "--", jobId })
            start.ArgumentList.Add(arg);

        token.ThrowIfCancellationRequested();
        using var process = OwnedProcessRegistry.Shared.Start(start, BlenderRuntime.Id);
        var output = DrainAsync(process.StandardOutput);
        var errors = DrainAsync(process.StandardError);
        try
        {
            await process.WaitForExitAsync(token);
        }
        finally
        {
            if (!process.HasExited) await OwnedProcessRegistry.Shared.StopAndWaitAsync(process.Id);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(output, errors);
        }
        token.ThrowIfCancellationRequested();
        var stdout = await output;
        var stderr = await errors;
        if (process.ExitCode == 0 && stdout.Contains("LOPATA_DONE " + jobId, StringComparison.Ordinal)) return;
        OwnedProcessRegistry.Log("blender_render_failed", BlenderRuntime.Id, process.Id,
            $"job={jobId} exit={process.ExitCode} stderr={stderr} stdout={stdout}");
        var details = stderr + stdout;
        if (details.Contains("out of memory", StringComparison.OrdinalIgnoreCase) ||
            details.Contains("MemoryError", StringComparison.Ordinal))
            throw new OutOfMemoryException("Character3D.BlenderMemory");
        throw new InvalidDataException("Character3D.BlenderFailed");
    }

    private static async Task<string> DrainAsync(StreamReader reader)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0)
        {
            text.Append(buffer, 0, n);
            if (text.Length > 8192) text.Remove(0, text.Length - 8192);
        }
        return text.ToString();
    }
}
