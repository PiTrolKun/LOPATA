using System.Diagnostics;
using System.IO;
using System.Text;

namespace AIHub.Services;

/// <summary>Flash ships an audio-to-ABC CLI. The two optional Q8 weights are shared with Studio.</summary>
internal sealed class MusicFlashCoverScoreWorker : IMusicCoverScoreWorker
{
    internal static void CheckScore(string abc)
    {
        if (string.IsNullOrWhiteSpace(abc) || abc.Length > 1_000_000 ||
            !abc.Split('\n').SkipWhile(line => !line.StartsWith("K:", StringComparison.Ordinal))
                .Skip(1).Any(line => !line.StartsWith('%') && line.Contains('|')))
            throw new InvalidDataException("Music.Transform.InvalidScore");
    }

    public async Task<string> TranscribeAsync(string modelsRoot, string audio, bool harmony, Action<string> log, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        await ComponentLicenseGate.EnsureAsync(MusicFlashCatalog.RuntimeId, token);
        await MusicFlashRuntime.VerifyTranscriberAsync(token);
        await MusicCoverScoreCatalog.PrepareAsync(false, null, token);
        var output = Path.Combine(Path.GetDirectoryName(audio)!, Guid.NewGuid().ToString("N") + ".abc");
        List<string> args = ["--model", MusicFlashWorker.NativePath(Path.Combine(MusicCoverScoreCatalog.CacheDirectory, "SheetSage2-Q8_0.gguf")),
            "--audio", MusicFlashWorker.NativePath(audio), "--out", MusicFlashWorker.NativePath(output)];
        if (!harmony) args.Add("--melody-only");
        try
        {
            await RunToolAsync(MusicFlashRuntime.Transcriber, args, log, token);
            if (!File.Exists(output) || new FileInfo(output).Length > 1_048_576)
                throw new InvalidDataException("Music.Transform.InvalidScore");
            var abc = await File.ReadAllTextAsync(output, token);
            CheckScore(abc);
            return abc;
        }
        finally { File.Delete(output); }
    }

    internal static async Task RunToolAsync(string executable, IEnumerable<string> args, Action<string> log, CancellationToken token)
    {
        var runtime = MusicFlashRuntime.DirectoryPath;
        var info = new ProcessStartInfo(Path.Combine(runtime, executable))
        {
            WorkingDirectory = runtime, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        MusicHardwareProbe.CleanEnvironment(info);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var score = executable == MusicFlashRuntime.Transcriber;
        using var process = await ApplicationInspector.StartWorkerAsync(info, "Music.Flash.Input", token, "acemusic.cpp",
            model: score ? MusicCoverScoreCatalog.LicenseId : MusicFlashInputCatalog.Id);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(45));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
            log($"[Flash] {executable} · exit {process.ExitCode}");
            if (process.ExitCode != 0)
            {
                var message = await stderr;
                log(message[^Math.Min(1200, message.Length)..]);
                throw new InvalidDataException(score ? "Music.Transform.ScoreFailed" : "Music.Transform.FlashInputFailed");
            }
            ApplicationInspector.WorkerFinished(process);
        }
        catch (Exception error)
        {
            await ApplicationInspector.WorkerFailedAsync(process, error, token, stderr.IsCompletedSuccessfully ? stderr.Result : null);
            if (error is OperationCanceledException && !token.IsCancellationRequested)
                throw new InvalidDataException(score ? "Music.Transform.ScoreTimeout" : "Music.Transform.FlashInputFailed", error);
            throw;
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr);
        }
    }
}
