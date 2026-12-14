using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Services.MusicLora;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed record MusicLoraTrainingOptions(string Name, string Style, string Exclusion, string[] References,
    string[] Negatives, int CpuPercent, int VramPercent, string? OutputDirectory = null);

internal sealed record MusicLoraTrainingUpdate(string Stage, string Message, double? Progress,
    double? CpuPercent = null, double? VramGiB = null, double? GpuPercent = null);

internal sealed class MusicLoraTrainingSession
{
    private const long GiB = 1024L * 1024 * 1024;
    private const int MaximumSeconds = 3600;
    internal const int MaximumCudaAttempts = 3;
    private static readonly TimeSpan CudaWarmupTimeout = TimeSpan.FromSeconds(45);
    private const string Component = "music.lora.training";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _modelsRoot;
    private readonly MusicLoraTrainingOptions _options;
    private readonly string _runId;
    private readonly string _working;
    private volatile bool _pauseRequested;
    private int _running;

    internal MusicLoraTrainingSession(string modelsRoot, MusicLoraTrainingOptions options, string? runId = null)
    {
        _modelsRoot = Path.GetFullPath(modelsRoot);
        _options = options with { References = options.References.ToArray(), Negatives = options.Negatives.ToArray() };
        Validate(_options);
        var id = runId is null ? Guid.NewGuid() : Guid.ParseExact(runId, "N");
        _runId = id.ToString("N");
        _working = ManagedWorkStorage.Current.Job("MusicLoraTraining", _runId, temporary: true);
    }

    internal string? AdapterPath => ReadCompletion() is { } completion ? CompletedAdapterPath(completion) : null;

    internal bool CanResume => _pauseRequested && AdapterPath is null;

    internal void RequestPause()
    {
        _pauseRequested = true;
        if (Volatile.Read(ref _running) == 0 || !Directory.Exists(_working)) return;
        try { Signal("stop.request"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal async Task RunAsync(IProgress<MusicLoraTrainingUpdate> progress, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0) throw new InvalidOperationException("Training is already running.");
        try
        {
            using var audit = ComponentAudit.CaptureOperation();
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(_working);
            if (ReadCompletion() is { } saved && CompletedAdapterPath(saved) is { } savedPath)
            {
                if (saved.CanonicalPath is not null) ReportCompletion(saved, savedPath, progress);
                return;
            }
            _pauseRequested = false;
            File.Delete(At("stop.request"));
            File.Delete(At("cancel.request"));
            using var stopping = token.Register(RequestPause);
            if (!ReadyCandidate()) await TrainAsync(progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (_pauseRequested) return;
            var canonical = await MusicLocalLoraCatalog.RegisterGeneratedAsync(
                _modelsRoot, At("output.safetensors"), _options.Name, _options.Style, token)
                .ConfigureAwait(false);
            var output = canonical;
            string? failedDirectory = null;
            if (_options.OutputDirectory is { } directory)
            {
                try
                {
                    output = await ExportAdapterAsync(canonical, directory, _options.Name, _runId, token)
                        .ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                    or ArgumentException or NotSupportedException)
                {
                    failedDirectory = directory;
                }
            }
            var completion = new TrainingCompletion(DateTimeOffset.UtcNow, canonical, output, failedDirectory);
            WriteJson(At("registered.json"), completion);
            ReportCompletion(completion, output, progress);
        }
        finally { Volatile.Write(ref _running, 0); }
    }

    internal static async Task<string> ExportAdapterAsync(string registeredPath, string destinationDirectory, string name,
        string runId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(destinationDirectory)) throw new ArgumentException("Choose an absolute output folder.");
        var directory = Path.GetFullPath(destinationDirectory);
        var invalid = Path.GetInvalidFileNameChars();
        var stem = new string(name.Select(c => c == '.' || invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '_');
        if (stem.Length == 0) stem = "LoRA";
        var output = Path.Combine(directory, $"{stem}-{Guid.ParseExact(runId, "N"):N}.safetensors");
        SafeUpdatePath.RejectLinks(output);
        Directory.CreateDirectory(directory);
        if (File.Exists(output))
        {
            await VerifyExistingExportAsync(registeredPath, output, token).ConfigureAwait(false);
            return output;
        }

        var staging = Path.Combine(directory, $".lopata-export-{Guid.NewGuid():N}.part");
        var ownsStaging = false;
        try
        {
            await using (var source = File.OpenRead(registeredPath))
            await using (var target = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous))
            {
                ownsStaging = true;
                await source.CopyToAsync(target, token).ConfigureAwait(false);
                target.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            SafeUpdatePath.RejectLinks(output);
            try
            {
                File.Move(staging, output);
                ownsStaging = false;
            }
            catch (IOException) when (File.Exists(output))
            {
                await VerifyExistingExportAsync(registeredPath, output, token).ConfigureAwait(false);
            }
            return output;
        }
        finally { if (ownsStaging) File.Delete(staging); }
    }

    private static async Task VerifyExistingExportAsync(string registeredPath, string output, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(output);
        await using var source = File.OpenRead(registeredPath);
        await using var existing = File.OpenRead(output);
        if (source.Length == existing.Length)
        {
            var expected = await SHA256.HashDataAsync(source, token).ConfigureAwait(false);
            var actual = await SHA256.HashDataAsync(existing, token).ConfigureAwait(false);
            if (expected.AsSpan().SequenceEqual(actual)) return;
        }
        throw new IOException("An incompatible adapter file already exists at the export destination.");
    }

    private sealed record TrainingCompletion(DateTimeOffset Registered, string? CanonicalPath = null,
        string? OutputPath = null, string? FailedDirectory = null);

    private TrainingCompletion? ReadCompletion()
    {
        var receipt = At("registered.json");
        return File.Exists(receipt) ? JsonSerializer.Deserialize<TrainingCompletion>(File.ReadAllText(receipt), Json) : null;
    }

    private string? CompletedAdapterPath(TrainingCompletion completion)
    {
        if (File.Exists(completion.OutputPath)) return completion.OutputPath;
        if (File.Exists(completion.CanonicalPath)) return completion.CanonicalPath;
        var legacyCandidate = At("output.safetensors");
        return completion.CanonicalPath is null && File.Exists(legacyCandidate) ? legacyCandidate : null;
    }

    private static void ReportCompletion(TrainingCompletion completion, string path, IProgress<MusicLoraTrainingUpdate> progress)
    {
        if (completion.FailedDirectory is { } directory) progress.Report(new("export_failed", directory, null));
        progress.Report(new("export_path", path, null));
        progress.Report(new("completed", "", 1));
    }

    private async Task TrainAsync(IProgress<MusicLoraTrainingUpdate> progress, CancellationToken token)
    {
        var elapsed = SavedSeconds();
        if (elapsed >= MaximumSeconds) throw new TimeoutException("The one-hour training budget was used.");
        using var components = new MusicLoraTrainingComponents();
        var assets = await components.ResolveAsync(_modelsRoot, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (_pauseRequested) return;
        var budget = assets.TotalBytes * _options.VramPercent / 100;
        if (Math.Min(budget, assets.FreeBytes) < GiB)
            throw new InvalidOperationException("The selected training budget needs at least 1 GiB of available video memory.");
        var request = At("worker-request.json");
        WriteJson(request, new
        {
            _options.Style, _options.Exclusion, _options.References, _options.Negatives, _options.CpuPercent,
            assets.Archive, assets.Weights, assets.MertDirectory, assets.Tokenizer,
            ffmpeg = assets.FFmpeg, ffprobe = assets.FFprobe,
            assets.Device, assets.TorchAudioDirectory
        });

        for (var attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (_pauseRequested) return;
            var result = await RunWorkerAsync(assets, request, budget, elapsed, progress).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Guard is { } guard) throw new InvalidOperationException(guard);
            if (_pauseRequested) return;
            if (result.ExitCode == 0 && !result.WarmupTimedOut && ReadyCandidate()) return;
            if (!result.CanRetryWarmup(attempt))
                throw new InvalidOperationException(result.WarmupFailure ?? result.Error
                    ?? $"The training worker ended with code {result.ExitCode}.");

            elapsed = SavedSeconds();
            if (elapsed >= MaximumSeconds) throw new TimeoutException("The one-hour training budget was used.");
            progress.Report(new("cuda_restart", (attempt + 1).ToString(CultureInfo.InvariantCulture), null));
            await Task.Delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
        }
    }

    private async Task<WorkerOutcome> RunWorkerAsync(MusicLoraTrainingAssets assets, string request,
        long budget, double elapsed, IProgress<MusicLoraTrainingUpdate> progress)
    {
        var run = Path.Combine(_working, "attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        var info = new ProcessStartInfo(assets.Python) { WorkingDirectory = run, UseShellExecute = false };
        info.Environment["HF_HUB_OFFLINE"] = "1";
        info.Environment["TRANSFORMERS_OFFLINE"] = "1";
        ManagedPythonLaunch.ScriptArguments(info, [Path.Combine(assets.WorkerDirectory, "train_lora.py"), request, run,
            (MaximumSeconds - elapsed).ToString("R", CultureInfo.InvariantCulture), budget.ToString(CultureInfo.InvariantCulture)],
            assets.WorkerDirectory);
        var log = Path.Combine(run, "worker.log");
        var clock = Stopwatch.StartNew();
        try
        {
            using var process = OwnedProcessRegistry.Shared.StartConsole(info, Component, log, _options.CpuPercent);
            try
            {
                var result = await ObserveAsync(process, log, budget, elapsed, progress).ConfigureAwait(false);
                if (result.ExitCode != 0 && result.TransientWarmupFailure && !result.WarmupTimedOut)
                    await OwnedProcessRegistry.Shared.StopAndWaitAsync(process.Id).ConfigureAwait(false);
                return result;
            }
            finally
            {
                if (!process.HasExited) await OwnedProcessRegistry.Shared.StopAndWaitAsync(process.Id).ConfigureAwait(false);
            }
        }
        finally
        {
            WriteJson(At("elapsed.json"), elapsed + clock.Elapsed.TotalSeconds);
        }
    }

    private async Task<WorkerOutcome> ObserveAsync(Process process, string log, long vramBudget,
        double savedSeconds, IProgress<MusicLoraTrainingUpdate> progress)
    {
        using var gpu = new ProcessGpuDiagnostics();
        using var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8);
        var exited = process.WaitForExitAsync();
        var clock = Stopwatch.StartNew();
        var nextSave = TimeSpan.FromSeconds(10);
        var lastSample = clock.Elapsed;
        TimeSpan? lastCpu = null, stopRequestedAt = null;
        string? failure = null, guard = null;
        var overCompute = 0;
        var warmup = new CudaWarmupDeadline();
        var warmupTimedOut = false;

        void ReadLog()
        {
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 4096) line = line[..4096];
                MusicLoraTrainingUpdate? update = null;
                if (line.StartsWith('{'))
                    try { update = JsonSerializer.Deserialize<MusicLoraTrainingUpdate>(line, Json); }
                    catch (JsonException) { }
                if (update is not null)
                {
                    warmup.ObserveStage(update.Stage, clock.Elapsed);
                    if (update.Stage is "logging" or "paused") failure = update.Message;
                    progress.Report(update);
                }
                else if (line.Length != 0) progress.Report(new("logging", line, null));
            }
        }

        while (!exited.IsCompleted)
        {
            ReadLog();
            var now = clock.Elapsed;
            if (now >= nextSave)
            {
                WriteJson(At("elapsed.json"), savedSeconds + now.TotalSeconds);
                nextSave = now + TimeSpan.FromSeconds(10);
            }
            var accounted = OwnedProcessRegistry.Shared.AccountedCpuTime(process.Id);
            var seconds = (now - lastSample).TotalSeconds;
            double? cpu = accounted is { } recent && lastCpu is { } previous && recent >= previous && seconds > 0
                ? 100 * (recent - previous).TotalSeconds / seconds / Environment.ProcessorCount : null;
            var (allocated, compute) = gpu.Metrics(process.Id);
            progress.Report(new("resources", "", null, cpu, allocated / GiB, compute));
            lastCpu = accounted;
            lastSample = now;
            overCompute = compute > 50 ? overCompute + 1 : 0;
            guard ??= savedSeconds + now.TotalSeconds >= MaximumSeconds ? "The one-hour training budget was used."
                : allocated > vramBudget ? "The training worker exceeded the video memory budget."
                : overCompute >= 2 ? "The training worker exceeded the GPU compute limit." : null;
            if (guard is not null) Signal("cancel.request");
            if (_pauseRequested || guard is not null)
            {
                stopRequestedAt ??= now;
                if (now - stopRequestedAt.Value > TimeSpan.FromSeconds(45))
                {
                    await OwnedProcessRegistry.Shared.StopAndWaitAsync(process.Id).ConfigureAwait(false);
                    await exited.ConfigureAwait(false);
                    break;
                }
            }
            else if (warmup.HasTimedOut(now))
            {
                ReadLog();
                if (!exited.IsCompleted && !_pauseRequested && warmup.HasTimedOut(clock.Elapsed))
                {
                    warmupTimedOut = true;
                    await OwnedProcessRegistry.Shared.StopAndWaitAsync(process.Id).ConfigureAwait(false);
                    break;
                }
            }
            await Task.WhenAny(exited, Task.Delay(1000)).ConfigureAwait(false);
        }
        await exited.ConfigureAwait(false);
        ReadLog();
        return new(process.ExitCode, guard, failure, warmupTimedOut, warmup.TransientFailure);
    }

    internal sealed class CudaWarmupDeadline
    {
        private TimeSpan? _startedAt;
        private bool _ready;
        internal bool TransientFailure { get; private set; }

        internal void ObserveStage(string stage, TimeSpan elapsed)
        {
            if (_ready) return;
            switch (stage)
            {
                case "cuda_warmup":
                    _startedAt ??= elapsed;
                    break;
                case "cuda_warmup_ready":
                    _ready = true;
                    TransientFailure = false;
                    break;
                case "cuda_warmup_retryable" when _startedAt.HasValue:
                    TransientFailure = true;
                    break;
            }
        }

        internal bool HasTimedOut(TimeSpan elapsed) =>
            !_ready && _startedAt is { } started && elapsed - started >= CudaWarmupTimeout;
    }

    internal readonly record struct WorkerOutcome(int ExitCode, string? Guard, string? Error, bool WarmupTimedOut,
        bool TransientWarmupFailure)
    {
        internal string? WarmupFailure => WarmupTimedOut ? "Music.Training.CudaWarmupTimeout"
            : ExitCode != 0 && TransientWarmupFailure ? "Music.Training.CudaWarmupFailed" : null;

        internal bool CanRetryWarmup(int attempt) =>
            Guard is null && attempt < MaximumCudaAttempts && WarmupFailure is not null;
    }

    private string At(string name) => Path.Combine(_working, name);
    private bool ReadyCandidate() => File.Exists(At("candidate-ready.json")) && File.Exists(At("output.safetensors"));
    private void Signal(string marker)
    {
        using var stream = new FileStream(At(marker), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
    }

    private double SavedSeconds() => File.Exists(At("elapsed.json"))
        ? JsonSerializer.Deserialize<double>(File.ReadAllText(At("elapsed.json")), Json) : 0;

    private static void WriteJson(string path, object payload)
    {
        var staging = path + ".part";
        File.WriteAllText(staging, JsonSerializer.Serialize(payload, Json), new UTF8Encoding(false));
        File.Move(staging, path, overwrite: true);
    }

    private static void Validate(MusicLoraTrainingOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Name) || options.Name.Length > 120 || string.IsNullOrWhiteSpace(options.Style)
            || options.Style.Length > 1000 || options.Exclusion.Length > 1000
            || options.References.Length == 0
            || options.CpuPercent is < 1 or > 100 || options.VramPercent is < 1 or > 100
            || options.OutputDirectory is { } directory && !Path.IsPathFullyQualified(directory)
            || options.References.Concat(options.Negatives).Any(path => !Path.IsPathFullyQualified(path)))
            throw new ArgumentException("Check the reference songs, adapter description, and training limits.", nameof(options));
        if (options.References.Intersect(options.Negatives, StringComparer.OrdinalIgnoreCase).Any())
            throw new ArgumentException("Choose each audio file as either a reference or a negative example.", nameof(options));
    }
}
