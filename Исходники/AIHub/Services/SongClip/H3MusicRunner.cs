using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

/// <summary>Durable song attempt around the pinned upstream music-context sampler.</summary>
internal static class H3MusicRunner
{
    internal const string Kind = "song.clip.h3_music_context";
    internal const string ModelId = "h3_music_context";

    internal static async Task<SongClipResult> RunAsync(SongClipAttempt attempt, SongClipStore store,
        Action<double, string> progress, CancellationToken token, Action<SongClipPreviewFrame>? preview = null)
    {
        ValidateSettings(attempt);
        if (SongClipModes.IsMontage(attempt)) return await H3MontageRunner.RunAsync(attempt, store, progress, token, preview: preview, everyStep: true);
        using var audit = ComponentAudit.CaptureOperation();
        await VideoRuntime.PrepareAsync(token);
        var job = store.Resolve(attempt.ProjectId, "attempts/" + Guid.ParseExact(attempt.Id, "N").ToString("N"));
        Directory.CreateDirectory(job);
        var final = Path.Combine(job, "clip.mp4");
        var cards = H3MusicComponents.Cards(attempt.ModelsRoot, attempt.MaintenanceComfy);
        await H3MusicAttemptBinding.EnsureAsync(attempt, store, job, cards, token);
        var expected = Facts(cards);
        if (File.Exists(final)) {
            var plan = await SongClipPlanning.ReadCompletedAsync(attempt, store, job, token);
            if (attempt.PlanningVersion == 1 && plan?.Assistants is not { Length: > 0 }) throw new InvalidDataException(SongClipVisualProtocol.InvalidReply);
            if (attempt.References is not null) {
                using var receipt = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job, "worker-result.json"), token));
                await ValidateReferenceReceiptAsync(receipt.RootElement, attempt, store, plan, token);
            }
            return await CheckResult(final, attempt, store, [..expected, ..(plan?.Assistants ?? [])], token);
        }
        var clockFile = Path.Combine(job, "elapsed.json");
        var prior = File.Exists(clockFile) ? JsonSerializer.Deserialize<double>(await File.ReadAllTextAsync(clockFile, token)) : 0;
        if (!double.IsFinite(prior) || prior < 0) throw new InvalidDataException("Invalid generation clock.");
        var watch = Stopwatch.StartNew(); double saved = 0;
        double Elapsed() => prior + watch.Elapsed.TotalSeconds;
        void Report(double fraction, string message)
        {
            if (watch.Elapsed.TotalSeconds - saved >= 2)
            { SongClipResources.SaveElapsed(clockFile, Elapsed()); saved = watch.Elapsed.TotalSeconds; }
            progress(fraction, message);
        }
        try { return await RunAttemptAsync(attempt, store, job, Report, token, Elapsed, preview); }
        finally { SongClipResources.SaveElapsed(clockFile, Elapsed()); }
    }

    internal static void ValidateSettings(SongClipAttempt attempt)
    {
        if (SongClipModes.IsMontage(attempt)) { H3MontageRunner.ValidateSettings(attempt); return; }
        SongClipReferences.ValidateNewAttempt(attempt);
        var settings = attempt.Settings; var motion = settings.Motion;
        if (attempt.Model != ModelId || settings.Width is < 256 or > 3840 || settings.Height is < 256 or > 2160
            || settings.Width % 2 != 0 || settings.Height % 2 != 0 || settings.Fps != 24
            || settings.Quality is < 1 or > 100 || attempt.PlanningVersion is < 0 or > 1
            || attempt.PlanningVersion == 0 && string.IsNullOrWhiteSpace(settings.Prompt)
            || motion.Width is < 256 or > 1536 || motion.Height is < 256 or > 1536
            || motion.Width % 32 != 0 || motion.Height % 32 != 0 || motion.Steps is < 8 or > 50
            || motion.RawFrames is < 124 or > 362 || (motion.RawFrames - 5) % 17 != 0
            || motion.ContextFrames < 39 || (motion.ContextFrames - 39) % 51 != 0
            || motion.ContextFrames >= motion.RawFrames)
            throw new InvalidDataException("SongClip.InvalidSettings");
    }

    private static async Task<SongClipResult> RunAttemptAsync(SongClipAttempt attempt, SongClipStore store, string job,
        Action<double, string> progress, CancellationToken token, Func<double> elapsed, Action<SongClipPreviewFrame>? preview)
    {
        using var audit = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(message => progress(0, message));
        progress(0, "SongClip.Preparing");
        await ApplicationBackgroundOperations.RetireModelsAsync();
        if (!File.Exists(Path.Combine(job, "worker-result.json")))
            await SongClipResources.CheckH3AudioAsync(store.Resolve(attempt.ProjectId, attempt.Song), token);
        var plan = await SongClipPlanning.EnsureAsync(attempt, store, job, progress, token);
        if (attempt.PlanningVersion == 1 && plan?.Assistants is not { Length: > 0 }) throw new InvalidDataException(SongClipVisualProtocol.InvalidReply);
        var environment = await H3MusicComponents.PrepareAsync(attempt.ModelsRoot, attempt.Connections, token,
            message => progress(0, message), maintenanceComfy: attempt.MaintenanceComfy);
        var scripts = new[] { ("song_clip_motion.py", "AIHub.SongClip.MotionWorker"),
            ("song_clip_motion_state.py", "AIHub.SongClip.MotionState"),
            ("song_clip_montage_media.py", "AIHub.SongClip.MontageMedia"), ("h3_memory.py", "AIHub.H3Memory") };
        var files = new List<PinnedTreeFile>();
        foreach (var (file, resource) in scripts)
        {
            using var source = typeof(H3MusicRunner).Assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidDataException("Missing H3 music adapter.");
            files.Add(new(file, source.Length, Convert.ToHexString(SHA256.HashData(source))));
        }
        await RuntimeFileAudit.VerifyAsync("SongClip.H3Motion.Adapter", Path.Combine(AppContext.BaseDirectory, "Tools"),
            ApplicationBuildVersion.Value, files, token);
        var receipt = Path.Combine(job, "worker-result.json");
        if (!File.Exists(receipt))
        {
            var h3 = environment.H3; var settings = attempt.Settings; var motion = settings.Motion;
            var names = VideoH3Profile.Models(false);
            var payload = new
            {
                libraries = h3.Libraries, comfy = h3.Comfy, motionSource = environment.MotionSource, job,
                song = store.Resolve(attempt.ProjectId, attempt.Song),
                reference = attempt.Reference.Length == 0 ? "" : store.Resolve(attempt.ProjectId, attempt.Reference),
                references = ReferencePayload(attempt, store),
                referenceStorage = ReferenceStorage(attempt, store, job),
                referencePrompts = attempt.References is { Length: > 0 } && plan is not null
                    ? plan.Scenes.Select(scene => SongClipReferencePrompt.Compose(attempt, plan, scene.Index)).ToArray() : null,
                prompt = settings.Prompt, visualPlan = plan, lyrics = attempt.Lyrics, timings = attempt.Timings,
                width = motion.Width, height = motion.Height, rawFrames = motion.RawFrames,
                contextFrames = motion.ContextFrames, steps = motion.Steps, seed = settings.Seed,
                outputWidth = settings.Width, outputHeight = settings.Height, quality = settings.Quality,
                ffmpeg = Path.Combine(VideoRuntime.DirectoryPath, "ffmpeg.exe"),
                ffprobe = Path.Combine(VideoRuntime.DirectoryPath, "ffprobe.exe"), device = h3.Python.Device,
                model = names["Diffusion"], encoder = names["Encoder"], videoVae = names["VideoVae"], audioVae = names["AudioVae"],
                modelFolders = VideoH3Profile.Folders(h3, false), modelId = ModelId,
                sourceRevision = H3MusicComponents.SourceRevision,
                pins = environment.Cards.ToDictionary(c => c.ModelArtifactId, c => c.Revision),
                memoryMode = "auto", vramReserveGb = 2
            };
            var request = Path.Combine(job, "request.json"); SongClipWorkerRequest.Write(request, payload, plan);
            await RunWorkerAsync(h3.Python.Python, request, job, progress, token, preview: preview,
                previewSlots: plan?.Scenes.Select(x => new SongClipMontageSlot(x.Index, x.StartSeconds, x.EndSeconds)).ToArray() ?? []);
        }
        using var rendered = JsonDocument.Parse(await File.ReadAllTextAsync(receipt, token));
        await ValidateReferenceReceiptAsync(rendered.RootElement, attempt, store, plan, token);
        var raw = rendered.RootElement.GetProperty("output").GetString() ?? throw new InvalidDataException("Missing H3 music output.");
        var relative = Path.GetRelativePath(job, Path.GetFullPath(raw));
        raw = RuntimeFileAudit.Contained(job, relative);
        var facts = new OutputProvenance
        {
            Scenario = "song-to-clip/h3_music_context", CreatedUtc = DateTimeOffset.UtcNow,
            SongClipMode = SongClipRunMode.From(attempt),
            GenerationSeconds = GenerationHistory.MeasurePublication(Kind) ?? elapsed(), ModelHistory = "recorded-inference", Models = [..Facts(environment.Cards), ..(plan?.Assistants ?? [])]
        };
        var staging = Path.Combine(job, "clip.installing.mp4"); progress(.99, "SongClip.Finalizing");
        SongClipResources.CheckMuxSpace(raw, staging);
        await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-y", "-i", raw,
            "-map", "0:v:0", "-map", "0:a:0", "-c", "copy",
            "-metadata", "encoded_by=LOPATA " + facts.ProgramVersion, "-metadata", "LOPATA_VIDEO=" + facts.Json(),
            "-metadata", "LOPATA_OPERATION=" + attempt.Id, "-metadata", "creation_time=" + facts.ExportedUtc.ToString("O"),
            "-movflags", "+faststart+use_metadata_tags", staging], token);
        _ = await CheckResult(staging, attempt, store, facts.Models, token);
        token.ThrowIfCancellationRequested(); var final = Path.Combine(job, "clip.mp4"); File.Move(staging, final, true);
        return await CheckResult(final, attempt, store, facts.Models, token);
    }

    internal static object[]? ReferencePayload(SongClipAttempt attempt, SongClipStore store) => attempt.References?
        .Select(reference => (object)new { file = store.Resolve(attempt.ProjectId, reference.File),
            kind = reference.Kind, description = reference.Description }).ToArray();

    internal static object? ReferenceStorage(SongClipAttempt attempt, SongClipStore store, string job)
    {
        if (attempt.References is not { } references) return null;
        var project = store.Folder(attempt.ProjectId);
        var legacyJob = Path.Combine(project, "attempts", attempt.Id);
        if (string.Equals(job, legacyJob, StringComparison.OrdinalIgnoreCase)
            && references.All(reference => !reference.File.StartsWith("sources/", StringComparison.Ordinal)))
            return null;
        return new { project, files = references.Select(reference => reference.File).ToArray() };
    }

    internal static async Task ValidateReferenceReceiptAsync(JsonElement receipt, SongClipAttempt attempt,
        SongClipStore store, SongClipVisualPlan? plan, CancellationToken token)
    {
        if (attempt.References is null) return;
        var references = new List<object>();
        foreach (var (reference, index) in attempt.References.Select((value, index) => (value, index + 1))) {
            await using var image = File.OpenRead(store.Resolve(attempt.ProjectId, reference.File));
            references.Add(new { index, kind = reference.Kind, description = reference.Description,
                sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(image, token)) });
        }
        if (attempt.References.Length > 0 && plan is null) throw new InvalidDataException(SongClipVisualProtocol.InvalidReply);
        string[] prompts = attempt.References.Length == 0 ? [] : plan!.Scenes.Select(scene => Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(SongClipReferencePrompt.Compose(attempt, plan!, scene.Index))))).ToArray();
        if (!receipt.TryGetProperty("referenceInputs", out var inputs)
            || !JsonElement.DeepEquals(inputs, JsonSerializer.SerializeToElement(references))
            || !receipt.TryGetProperty("referencePromptSha256", out var renderedPrompts)
            || !JsonElement.DeepEquals(renderedPrompts, JsonSerializer.SerializeToElement(prompts)))
            throw new InvalidDataException("H3 music reference receipt does not match the attempt images, roles and scene prompts.");
    }

    internal static async Task RunWorkerAsync(string python, string request, string job,
        Action<double, string> progress, CancellationToken token, bool montage = false, bool analyze = false,
        bool verify = false, string? worker = null, string? action = null, Action<SongClipPreviewFrame>? preview = null,
        bool largeGrid = false, string? montageLibraries = null, SongClipMontageSlot[]? previewSlots = null)
    {
        var render = !analyze && !verify && (action is null || action is "--cards" or "--run");
        // A fully cached montage skips NativeMotion, which normally adds the H3
        // packages. Supply the audited directory to the joining process independently.
        var libraries = render && montage && action is null ? montageLibraries : null;
        var tools = Path.Combine(AppContext.BaseDirectory, "Tools");
        var script = worker ?? (montage ? "song_clip_montage.py" : "song_clip_motion.py");
        var previewArguments = render && preview is not null ? SongClipLivePreview.WorkerArguments(tools, script, action, request) : null;
        if (previewArguments is not null)
        {
            try { await SongClipLivePreview.VerifyAsync(tools, Path.GetFileName(previewArguments[0]), token); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { previewArguments = null; }
        }
        if (previewArguments is null) preview = null;
        var launchArguments = previewArguments;
        if (render && action is null && H3DenoMemory.IsRenderer(worker))
            launchArguments = await H3DenoMemory.LaunchAsync(tools,
                previewArguments ?? [Path.Combine(tools, script), request], token, largeGrid);
        try
        {
            await RunWorkerOnceAsync(python, request, job, progress, token, montage, analyze, verify, worker, action,
                launchArguments, preview, preferOffload: render && SongClipRecovery.Current?.PreferOffload == true, montageLibraries: libraries, previewSlots: previewSlots);
        }
        catch (WorkerFailure failure) when (failure.BeatStartupFailed)
        {
            // Restart only the beat analyzer, before the enclosing background job records a failure.
            token.ThrowIfCancellationRequested();
            progress(0, "SongClip.BeatAnalysisRetrying");
            try
            {
                await RunWorkerOnceAsync(python, request, job, progress, token, montage, analyze, verify, worker, action,
                    launchArguments, preview, preferOffload: false, localRetry: true);
            }
            catch (WorkerFailure retry) when (retry.BeatStartupFailed)
            {
                throw new IOException("SongClip.BeatAnalysisFailed", retry);
            }
        }
        catch (WorkerFailure failure) when (render && SongClipUltraImprovements.IsUltra(worker) && failure.CudaOutOfMemory)
        {
            throw new IOException("SongClip.CudaOutOfMemoryError", failure);
        }
        catch (WorkerFailure failure) when (render && SongClipRecovery.Current is not null && failure.AssemblyImportFailed)
        {
            throw new IOException("SongClip.MontageLibraryUnavailable", failure);
        }
        catch (WorkerFailure failure) when (render && SongClipRecovery.Current is null && (failure.AssemblyImportFailed
            || !SongClipUltraImprovements.IsUltra(worker) && failure.CanRetry))
        {
            token.ThrowIfCancellationRequested();
            progress(0, failure.AssemblyImportFailed ? "SongClip.MontageLibraryRetrying" : "SongClip.RenderRetrying");
            try
            {
                await RunWorkerOnceAsync(python, request, job, progress, token, montage, analyze, verify, worker, action,
                    launchArguments, preview, preferOffload: failure.PreferOffload, localRetry: true, montageLibraries: libraries, previewSlots: previewSlots);
            }
            catch (WorkerFailure retry) when (retry.AssemblyImportFailed)
            {
                throw new IOException("SongClip.MontageLibraryUnavailable", retry);
            }
            catch (WorkerFailure retry) when (retry.CudaOutOfMemory)
            {
                throw new IOException("SongClip.CudaOutOfMemoryError", retry);
            }
        }
    }

    internal static void RequireWorkerResult(string job, string? worker, bool analyze)
    {
        if (worker is not null && !H3DenoMemory.IsRenderer(worker)) return;
        if (!File.Exists(Path.Combine(job, analyze ? "montage-analysis.json" : "worker-result.json")))
            throw new InvalidDataException("H3 music worker did not commit its result.");
    }

    private sealed class WorkerFailure(int code, string? kind, bool started, string? workerError, string detail,
        bool assemblyImportFailed, bool beatStartupFailed) : IOException(detail)
    {
        internal bool AssemblyImportFailed => assemblyImportFailed;
        internal bool BeatStartupFailed => beatStartupFailed;
        internal bool CudaOutOfMemory => kind == "OutOfMemoryError"
            && workerError?.Contains("CUDA out of memory", StringComparison.OrdinalIgnoreCase) == true;
        internal bool PreferOffload => kind == "OutOfMemoryError"
            || started && kind == "AcceleratorError" && workerError?.StartsWith("CUDA error: unknown error", StringComparison.Ordinal) == true;

        internal bool CanRetry => PreferOffload || (started && kind is null && code == VideoGenerationWorkerCrashException.AccessViolation);
    }

    internal static async Task RunWorkerOnceAsync(string python, string request, string job,
        Action<double, string> progress, CancellationToken token, bool montage, bool analyze, bool verify, string? worker, string? action,
        string[]? launchArguments, Action<SongClipPreviewFrame>? preview, bool preferOffload, bool localRetry = false,
        string? montageLibraries = null, SongClipMontageSlot[]? previewSlots = null)
    {
        token.ThrowIfCancellationRequested();
        var recovery = SongClipRecovery.Current;
        if (recovery is not null)
        {
            recovery.Listen(progress);
            recovery.Work(analyze ? "analysis" : verify ? "verify" : action is null ? "render" : "assembly");
        }
        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        var script = Path.Combine(AppContext.BaseDirectory, "Tools", worker ?? (montage ? "song_clip_montage.py" : "song_clip_motion.py"));
        var usesH3Runtime = worker is null or "song_clip_geek.py" || H3DenoMemory.IsRenderer(worker);
        string[] arguments = action is not null ? [script, action, request] : analyze ? [script, "--analyze", request]
            : verify ? [script, "--verify", request] : [script, request];
        ManagedPythonLaunch.ScriptArguments(info, launchArguments ?? arguments,
            extendedImportRoot: usesH3Runtime ? VideoH3Runtime.RuntimeRoot : null, fallbackLibraries: montageLibraries);
        if (preview is not null && previewSlots is not null)
        {
            info.Environment["LOPATA_SONG_CLIP_ALL_STEPS"] = "1";
            preview = SongClipLivePreview.ForWorker(preview, previewSlots);
        }
        info.Environment["LOPATA_H3_RETRY_OFFLOAD"] = preferOffload ? "1" : "0";
        var retryRows = SongClipUltraImprovements.IsUltra(worker) && recovery?.RetryWithSmallerRows == true;
        info.Environment["LOPATA_H3_RETRY_ROWS"] = retryRows ? "1" : "0";
        if (retryRows && recovery?.FirstSolTarget is { } target) info.Environment["LOPATA_H3_RETRY_SOL"] = target;
        else info.Environment.Remove("LOPATA_H3_RETRY_SOL");
        var geek = worker == "song_clip_geek.py";
        if (geek || montage && analyze)
            await SongClipBeatCache.ConfigureAsync(info, job, token);
        var glitch = worker == "song_clip_glitch.py";
        if (geek)
            info.Environment["LOPATA_GEEK_PROGRAM_VERSION"] = ApplicationBuildVersion.Value;
        var label = geek ? "SongClip.Geekatplay" : glitch ? "SongClip.Glitchframe" : H3DenoMemory.IsRenderer(worker) || worker == SongClipDeno.FinishWorker
            ? "SongClip.Deno" : montage ? "SongClip.H3Montage" : "SongClip.H3Motion";
        var trackDeno = !verify && !analyze && action is null && H3DenoMemory.IsRenderer(worker);
        using var process = await ApplicationInspector.StartWorkerAsync(info, label, token,
            backend: "python", model: trackDeno ? ModelId : null, inspect: !verify && !analyze);
        void StopWorker()
        {
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) when (process.HasExited) { }
        }
        using var cancel = token.Register(StopWorker);
        var diagnostics = new StringBuilder();
        async Task<bool> AppendDiagnosticAsync(string file, string line)
        {
            try
            {
                await File.AppendAllTextAsync(Path.Combine(job, file), line + Environment.NewLine, CancellationToken.None);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
        var stderr = Task.Run(async () =>
        {
            var log = true;
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                if (log) log = await AppendDiagnosticAsync("stderr.log", line);
                diagnostics.AppendLine(line); if (diagnostics.Length > 20000) diagnostics.Remove(0, 12000);
            }
        });
        var trace = new H3WorkerTrace();
        var deno = trackDeno
            ? new H3DenoProgress(SongClipUltraImprovements.IsUltra(worker),
                (stage, position, width, height) => ApplicationInspector.DenoProgress(process, stage, position, width, height))
            : null;
        async Task WarnAsync(string warning)
        {
            if (token.IsCancellationRequested || process.HasExited) return;
            await AppendDiagnosticAsync("progress.jsonl", "@motion " + warning);
            progress(0, warning);
        }
        Task<string?> ReadAsync()
        {
            var read = process.StandardOutput.ReadLineAsync();
            return deno?.ReadAsync(read, WarnAsync, token) ?? read;
        }
        try
        {
            var started = false;
            var log = true;
            if (montage && !analyze && !verify && action is null)
                await AppendDiagnosticAsync("progress.jsonl", "@motion " + JsonSerializer.Serialize(
                    new { kind = "worker-start", pid = process.Id, stage = label }));
            while (await ReadAsync() is { } line)
            {
                if (SongClipLivePreview.TryRead(line, preview)) continue;
                if (log) log = await AppendDiagnosticAsync("progress.jsonl", line);
                if (!glitch && !line.StartsWith("@motion ", StringComparison.Ordinal))
                {
                    if (!geek) progress(0, line);
                    continue;
                }
                JsonDocument parsed;
                try { parsed = JsonDocument.Parse(glitch ? line : line[8..]); }
                catch (JsonException) when (glitch) { progress(0, line); continue; }
                using var message = parsed;
                var value = message.RootElement;
                var kind = value.ValueKind == JsonValueKind.Object && value.TryGetProperty(glitch ? "stage" : "kind", out var eventKind)
                    ? eventKind.GetString() : null;
                if (glitch && kind is null) { progress(0, line); continue; }
                started |= kind is "stage" or "chunk-start" or "card-start" or "background" or "render";
                trace.Observe(kind, value);
                if (kind is "vovr" or "prompt-invalid" or "ultra-sol" or "ultra-oom" or "ultra-sol-blocked"
                    || kind == "error" && recovery is not null) continue;
                if (kind == "error" && trace.AssemblyImportFailed && montageLibraries is not null) continue;
                if (kind == "error" && montage && analyze && trace.BeatIteratorFailed) continue;
                if (kind == "error" && trace.CanRestart(worker, analyze, verify, action, localRetry)
                    && VideoGenerationWorkerCrashException.UsesDurableRetry) continue;
                var fraction = value.TryGetProperty("fraction", out var f) ? f.GetDouble() : 0;
                if (!double.IsFinite(fraction)) throw new InvalidDataException("Invalid H3 music progress.");
                if (kind is not null) fraction = deno?.Observe(kind, value) ?? fraction;
                if (worker is (SongClipDeno.TurboWorker or SongClipDenoCodecOpsd.Worker) && kind is ("chunk-start" or "cached"))
                    progress(0, JsonSerializer.Serialize(new { kind = "deno-scene-acceleration",
                        index = value.GetProperty("index").GetInt32(), turbo = true, reason = "full" }));
                if (worker == SongClipDeno.SceneTurboWorker && kind == "cached"
                    && value.TryGetProperty("checkpoint", out var checkpoint) && checkpoint.TryGetProperty("route", out var route)
                    && route.TryGetProperty("sceneAcceleration", out var choice))
                    progress(0, JsonSerializer.Serialize(new { kind = "deno-scene-acceleration",
                        index = value.GetProperty("index").GetInt32(), turbo = choice.GetProperty("turbo").GetBoolean(),
                        reason = choice.GetProperty("reason").GetString() }));
                // Keep event structure for the presentation layer; checkpoint payloads
                // belong in the private event log, not directly in the status label.
                progress(Math.Clamp(fraction, 0, .98), glitch ? value.GetProperty("message").GetString() ?? "" : value.GetRawText());
            }
            await process.WaitForExitAsync(CancellationToken.None); await stderr; token.ThrowIfCancellationRequested();
            if (trace.ErrorType is not null || trace.InnerFailed || process.ExitCode != 0)
            {
                var failureType = trace.ErrorType;
                var workerError = trace.ErrorMessage;
                var exit = trace.Failure(process.Id, process.ExitCode, preferOffload);
                await AppendDiagnosticAsync("progress.jsonl", "@motion " + exit);
                if (recovery is null) VideoFailureReport.Record(exit);
                else recovery.WorkerFailure(exit);
                recovery?.Fault(trace.PromptIssue ?? failureType, !SongClipUltraImprovements.IsUltra(worker)
                    && (failureType == "OutOfMemoryError" || failureType == "AcceleratorError"
                        && workerError?.StartsWith("CUDA error: unknown error", StringComparison.Ordinal) == true));
                if ((geek || montage && analyze) && failureType == "SongClipBeatCacheError")
                    throw new IOException("SongClip.BeatCacheWrite");
                if (failureType == "DiskSpaceError")
                {
                    var error = new IOException("SongClip.MuxDiskSpace");
                    await ApplicationInspector.WorkerFailedAsync(process, error, token, confirmed: Lopata.Inspector.InspectorOutcome.SaveFailure);
                    throw error;
                }
                if (workerError is "SongClip.DenoGpuRequired" or "SongClip.DenoAccelerateUnavailable" or "SongClip.Ultra.SageRequired")
                    throw new IOException(workerError);
                var detail = $"{label} (0x{process.ExitCode:X8}) {failureType} {workerError ?? diagnostics.ToString()}".TrimEnd();
                if (trace.CanRestart(worker, analyze, verify, action, localRetry) && VideoGenerationWorkerCrashException.UsesDurableRetry)
                    throw new VideoGenerationWorkerCrashException(detail)
                    {
                        OnRetryReserved = () => progress(0, JsonSerializer.Serialize(
                            new { kind = "worker-restart", index = trace.RetryScene })),
                        RetryDetails = $"pid={process.Id}; exit=0x{process.ExitCode:X8}; stage={label}; scene={trace.RetryScene}; type=SystemError; code=BUILD_CONST_KEY_MAP"
                    };
                if (!SongClipUltraImprovements.IsUltra(worker) && failureType is null
                    && process.ExitCode == VideoGenerationWorkerCrashException.AccessViolation && VideoGenerationWorkerCrashException.UsesDurableRetry)
                    throw new VideoGenerationWorkerCrashException(detail);
                throw new WorkerFailure(process.ExitCode, failureType, started, workerError, detail,
                    trace.AssemblyImportFailed && montageLibraries is not null,
                    montage && analyze && !verify && action is null && trace.BeatIteratorFailed
                        && diagnostics.ToString().Replace('\\', '/').Contains("/numba/core/", StringComparison.OrdinalIgnoreCase));
            }
            try { RequireWorkerResult(job, worker, analyze); }
            catch (InvalidDataException)
            {
                var missing = trace.Failure(process.Id, process.ExitCode, preferOffload);
                await AppendDiagnosticAsync("progress.jsonl", "@motion " + missing);
                if (recovery is null) VideoFailureReport.Record(missing);
                else recovery.WorkerFailure(missing);
                throw;
            }
            if (montage && !analyze && !verify && action is null)
                await AppendDiagnosticAsync("progress.jsonl", "@motion " + JsonSerializer.Serialize(
                    new { kind = "worker-complete", pid = process.Id, stage = label, exitCode = process.ExitCode }));
            ApplicationInspector.WorkerFinished(process);
        }
        catch (Exception error)
        {
            await ApplicationInspector.WorkerFailedAsync(process, error, token,
                stderr.IsCompletedSuccessfully ? trace.ErrorMessage + Environment.NewLine + diagnostics : trace.ErrorMessage,
                confirmed: error is WorkerFailure { CudaOutOfMemory: true } ? Lopata.Inspector.InspectorOutcome.OutOfVideoMemory : null);
            throw;
        }
        finally
        {
            StopWorker();
            await process.WaitForExitAsync(CancellationToken.None); await stderr;
        }
    }

    internal static OutputModelUse[] Facts(IReadOnlyList<AIHub.Models.ManagedModelArtifactCard> cards)
    {
        var model = cards.Single(c => c.ModelArtifactId == "video-h3-models");
        var names = VideoH3Profile.Models(false);
        return new[] { new OutputModelUse("video-h3-models/" + names["Diffusion"], names["Diffusion"], model.Revision, "video and audio diffusion"),
            new("video-h3-models/" + names["Encoder"], names["Encoder"], model.Revision, "text and image encoder"),
            new("video-h3-models/" + names["VideoVae"], names["VideoVae"], model.Revision, "video decoder"),
            new("video-h3-models/" + names["AudioVae"], names["AudioVae"], model.Revision, "audio encoder and decoder") }
            .Concat(cards.Where(c => c.ModelArtifactId is VideoH3Catalog.ComfyId or VideoH3Catalog.Comfy047Id
                or VideoH3RuntimeCatalog.Id or VideoH3RuntimeCatalog.MaintenanceId or H3MusicComponents.SourceId)
                .Select(c => new OutputModelUse(c.ModelArtifactId, c.DisplayName, c.Revision, c.ModelArtifactId == H3MusicComponents.SourceId ? "music-context continuation" : "runtime"))).ToArray();
    }

    internal static async Task<SongClipResult> CheckResult(string file, SongClipAttempt attempt, SongClipStore store,
        IReadOnlyList<OutputModelUse> expected, CancellationToken token, string[]? ultraMotion = null)
    {
        if ((attempt.UltraMotionRevision != 0) != (ultraMotion is { Length: > 0 }))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        using var output = await VideoRuntime.ProbeAsync(file, token);
        using var source = await VideoRuntime.ProbeAsync(store.Resolve(attempt.ProjectId, attempt.Song), token);
        var settings = attempt.Settings;
        if (SongClipModes.IsDeno(attempt))
        {
            var size = SongClipDeno.Output(settings);
            settings = settings with { Width = size.Width, Height = size.Height };
        }
        var seconds = H3MusicResultValidation.Validate(output.RootElement, source.RootElement, settings, attempt.Id, expected, ultraMotion: ultraMotion, improvements: attempt.UltraImprovementRevision);
        return new(attempt.Id, "attempts/" + attempt.Id + "/clip.mp4", ModelId, seconds, DateTimeOffset.UtcNow) {
            Mode = SongClipModes.Normalize(attempt.Settings.Motion.Mode),
            LightPro = attempt.LightPro, RunMode = SongClipRunMode.From(attempt),
            UltraProfile = settings.Deno?.UltraProfile,
            OutputResolution = Math.Min(settings.Width, settings.Height),
            GenerationSeconds = H3MusicResultValidation.Provenance(output.RootElement)?.GenerationSeconds };
    }
}
