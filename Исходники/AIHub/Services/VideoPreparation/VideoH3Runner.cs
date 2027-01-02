using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.VideoPreparation;

internal static class VideoH3Runner
{
    internal static string DirectoryFor(string id) => ManagedWorkStorage.Current.Job("VideoPreparation/H3Jobs", id, temporary: true);
    internal static async Task RunAsync(VideoH3Job job, VideoPreparationProject project, Func<Task> commit,
        Action<string> log, CancellationToken token, bool probeOnly = false, ManagedModelLibraryStore? library = null,
        Action<SongClipPreviewFrame>? preview = null)
    {
        await VideoH3Recovery.RunAsync(job.Run, job.Settings.RetryCount,
            elapsed => RunAttemptAsync(job, project, commit, log, token, elapsed, probeOnly, library, preview), commit, log, token);
    }
    private static async Task RunAttemptAsync(VideoH3Job job, VideoPreparationProject project, Func<Task> commit,
        Action<string> log, CancellationToken token, Func<double> elapsed, bool probeOnly, ManagedModelLibraryStore? library,
        Action<SongClipPreviewFrame>? preview)
    {
        using var audit = ComponentAudit.CaptureOperation(); using var auditLog = ComponentAudit.CaptureLog(log);
        var scripts = new[] { ("h3_worker.py", "AIHub.H3Worker"), ("h3_native.py", "AIHub.H3Native"), ("h3_memory.py", "AIHub.H3Memory"), ("h3_assemble.py", "AIHub.H3Assemble"), ("h3_refinement_cache.py", "AIHub.H3RefinementCache") };
        var files = new List<PinnedTreeFile>();
        foreach (var (name, resource) in scripts)
        {
            using var input = typeof(VideoH3Runner).Assembly.GetManifestResourceStream(resource)!;
            var size = input.Length; files.Add(new(name, size, Convert.ToHexString(SHA256.HashData(input))));
        }
        if (job.Deno is not null)
        {
            files.Add(VideoH3DenoProfile.Pin());
            files.AddRange(H3MontageBinding.QualityAdapters(job.Deno.Quality));
        }
        await RuntimeFileAudit.VerifyAsync("Video.H3.Adapter", Path.Combine(AppContext.BaseDirectory, "Tools"), ApplicationBuildVersion.Value, files, token, log);
        var lite = job.ModelId == VideoH3LiteCatalog.ModelId;
        _ = VideoH3WorkspaceState.Get(project, job.ModelId);
        var environment = await VideoH3Runtime.PrepareAsync(job.ModelsRoot, job.Connections, token, log, library, lite,
            device: job.Deno is null ? "auto" : "cuda", deno: job.Deno is not null, maintenanceComfy: job.MaintenanceComfy);
        var profile = job.Deno;
        var kandinsky = profile is { Output: > 0 } && !probeOnly && job.Settings.RunMode != "review"
            ? await KandinskyVsr.ForDenoAsync(profile.Quality, job.ModelsRoot, log, token) : null;
        var directTurbo = profile?.DirectTurbo(job.Settings) == true;
        if (profile?.Turbo == true) log(directTurbo ? "VideoPrep.H3DenoTurboActive" : "VideoPrep.H3DenoTurboLegacyActive");
        var deno = profile is not null
            ? await SongClipDenoComponents.PrepareRuntimeAsync(job.ModelsRoot, job.Connections, environment.Python, profile.UsesAcceleration, log, token)
            : null;
        await VideoRuntime.PrepareAsync(token);
        var directory = DirectoryFor(job.Run.Id); var output = Path.Combine(directory, "output"); Directory.CreateDirectory(output);
        using var capacity = ManagedWorkStorage.Current.Reserve(directory,
            checked((long)(Math.Min(240, job.Items.Sum(item => item.Seconds)) * 12 * 1024 * 1024)), temporary: true);
        foreach (var folder in new[] { "input", "temp" }) Directory.CreateDirectory(Path.Combine(directory, folder));
        await RestoreFiles(project, job.Run, output, token);
        var models = lite ? VideoH3Profile.Facts(environment) : Models(environment, false);
        if (deno is not null)
            models = [.. models, .. environment.Cards.Concat(deno.Cards)
                .Where(card => card.ModelArtifactId is "video-h3-upscale-model" or "video-h3-source-upscaler" or SongClipDenoComponents.SolTorchId)
                .Select(card => new OutputModelUse(card.ModelArtifactId, card.DisplayName, card.Revision, "progressive H3 generation"))];
        if (job.FinalizeOnly)
            await VerifyFinalizationModels(job.Run, output, models, token);
        var facts = new OutputProvenance { Scenario = "video-generation/minimax-h3", Models = models,
            ModelHistory = profile switch
            {
                { Turbo: true } => directTurbo ? "recorded-inference; deno; turbo (SOL, 8+3 steps)"
                    : "recorded-inference; deno; turbo (SOL, 12 steps)",
                { Accelerate: true } => "recorded-inference; deno; acceleration enabled",
                not null => "recorded-inference; deno",
                _ => "recorded-inference"
            } };

        if (profile is not null)
            facts = facts with { ModelHistory = facts.ModelHistory + SongClipDeno.QualityHistory(profile.Quality) };

        if (!probeOnly && !job.FinalizeOnly) Reports.ReportEvents.Images(job.Items.SelectMany(item => item.Images));
        var payload = new
        {
            job.ModelId, job.Run.Id, job.Run.InputHash, job.Settings, job.Items, job.Run.Takes, job.FinalizeOnly, Probe = probeOnly,
            ElapsedBeforeAttempt = job.Run.GenerationSeconds is null ? (double?)null : elapsed(),
            WorkStartedAtUtc = DateTimeOffset.UtcNow,
            Output = output, Input = Path.Combine(directory, "input"), Temp = Path.Combine(directory, "temp"),
            Ffmpeg = Path.Combine(VideoRuntime.DirectoryPath, "ffmpeg.exe"), Provenance = facts,
            UpscaleProvenance = facts with { Models = lite ? models : Models(environment, true) },
            Environment = new { environment.Libraries, environment.Comfy, environment.Timeline, environment.Upscaler, environment.Spectrum, environment.Turbo, environment.ClipProj, environment.Python.Device },
            Deno = deno is null ? null : job.Deno!.WorkerOptions(job.Settings, deno, environment.KjNodes),
            ModelFolders = VideoH3Profile.Folders(environment, lite, deno is not null),
            Models = VideoH3Profile.Models(lite)
        };
        var requestPath = Path.Combine(directory, "request.json"); await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(payload), token);
        var info = new ProcessStartInfo(environment.Python.Python) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        var tools = Path.Combine(AppContext.BaseDirectory, "Tools");
        var previewArguments = preview is not null && !probeOnly && !job.FinalizeOnly
            ? SongClipLivePreview.WorkerArguments(tools, "h3_worker.py", null, requestPath) : null;
        if (previewArguments is not null)
        {
            try { await SongClipLivePreview.VerifyAsync(tools, Path.GetFileName(previewArguments[0]), token); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { previewArguments = null; }
        }
        if (previewArguments is null) preview = null;
        string[] arguments = previewArguments ?? [Path.Combine(tools, "h3_worker.py"), requestPath];
        if (profile is not null && !probeOnly && !job.FinalizeOnly)
            arguments = await H3DenoMemory.LaunchAsync(tools, arguments, token);
        ManagedPythonLaunch.ScriptArguments(info, arguments, extendedImportRoot: VideoH3Runtime.RuntimeRoot);
        using var process = await ApplicationInspector.StartWorkerAsync(info, "Video.H3.Generate", token,
            environment.Python.Entry.Id, environment.Python.Device, job.ModelId, inspect: !probeOnly);
        using var activity = new VideoH3GpuActivity(process.Id, log);
        using var cancelled = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var errors = new StringBuilder();
        var stderr = Task.Run(async () =>
        {
            try
            {
            await using var file = new StreamWriter(Path.Combine(directory, "worker-stderr.log"), append: true, Encoding.UTF8);
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                await file.WriteLineAsync(line); await file.FlushAsync(); log(line);
                errors.AppendLine(line); if (errors.Length > 20000) errors.Remove(0, errors.Length - 12000);
            }
            }
            catch { if (!process.HasExited) process.Kill(true); throw; }
        });
        string? workerError = null; var done = false;
        var finishDeno = deno is not null && job.Deno!.Output != 0 && job.Settings.RunMode != "review";
        JsonElement? denoSource = null;
        var complete = false;
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (SongClipLivePreview.TryRead(line, preview)) continue;
                if (!line.StartsWith("@h3 ", StringComparison.Ordinal)) { log(line); continue; }
                using var json = JsonDocument.Parse(line[4..]); var message = json.RootElement; var kind = message.GetProperty("kind").GetString();
                if (!finishDeno || kind != "done") log("[H3 event] " + line[4..]);
                log("[H3 event] " + JsonSerializer.Serialize(new { kind = "elapsed", elapsed_seconds = elapsed() }));
                await File.AppendAllTextAsync(Path.Combine(directory, "events.jsonl"),
                    JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, message }) + "\n", CancellationToken.None);
                if (kind == "error") workerError = message.GetProperty("error").GetString();
                else if (kind == "deno-quality" && message.TryGetProperty("key", out var status)
                    && status.ValueKind == JsonValueKind.String && status.GetString() is { } key
                    && key.StartsWith("DenoQuality.", StringComparison.Ordinal))
                    log(key);
                else if (kind == "memory") log("[H3] memory-" + message.GetProperty("loader").GetString());
                else if (kind == "stage") log("[H3] " + message.GetProperty("text").GetString());
                else if (kind == "progress") log($"[H3] {message.GetProperty("value")}/{message.GetProperty("total")}");
                else if (kind == "refinement-saved")
                {
                    await AcceptFiles(message, job.Run, project, output, CancellationToken.None);
                    if (job.Run.GenerationSeconds is not null) job.Run.GenerationSeconds = elapsed();
                    await commit();
                }
                else if (kind == "whole" && finishDeno) denoSource = message.Clone();
                else if (kind is "take" or "whole")
                {
                    await AcceptFiles(message, job.Run, project, output, CancellationToken.None);
                    string video;
                    if (kind == "take")
                    {
                        var take = message.GetProperty("take").Deserialize<VideoH3Take>()!;
                        if (!job.Run.Takes.Any(t => t.Id == take.Id)) job.Run.Takes.Add(take);
                        job.Run.RetryAttempts = 0;
                        video = take.Video;
                    }
                    else video = message.GetProperty("video").GetString()!;
                    using var checkedVideo = await VideoRuntime.ProbeAsync(RuntimeFileAudit.Contained(output, video), CancellationToken.None);
                    var format = checkedVideo.RootElement.GetProperty("format");
                    var tag = format.GetProperty("tags").EnumerateObject().SingleOrDefault(p => p.Name.Equals("LOPATA_VIDEO", StringComparison.OrdinalIgnoreCase));
                    var provenance = tag.Value.ValueKind == JsonValueKind.String ? JsonSerializer.Deserialize<OutputProvenance>(tag.Value.GetString()!) : null;
                    var stream = checkedVideo.RootElement.GetProperty("streams").EnumerateArray().FirstOrDefault(s => s.GetProperty("codec_type").GetString() == "video");
                    if (provenance?.Program != "LOPATA" || provenance.Scenario != "video-generation/minimax-h3" || provenance.Models.Length == 0
                        || stream.ValueKind != JsonValueKind.Object || stream.GetProperty("avg_frame_rate").GetString() != "24/1"
                        || stream.GetProperty("width").GetInt32() <= 0 || stream.GetProperty("height").GetInt32() <= 0)
                        throw new InvalidDataException("VideoPrep.H3InvalidResult");
                    var visible = kind == "whole" || job.Settings.RunMode == "review";
                    if (visible)
                    {
                        var file = job.Run.Files.Single(f => f.RelativePath == video);
                        var seconds = kind == "take" ? job.Run.Takes.Last().Seconds : message.GetProperty("seconds").GetDouble();
                        job.Run.Results.Add(new(Guid.NewGuid().ToString("N"), kind == "take" ? "fragment" : "whole", file.Role, seconds, DateTimeOffset.UtcNow,
                            kind == "whole" && job.Settings.Upscale ? Models(environment, true) : models));
                    }
                    if (job.Run.GenerationSeconds is not null) job.Run.GenerationSeconds = elapsed();
                    await commit();
                }
                else if (kind == "done")
                {
                    done = true;
                    complete = message.GetProperty("complete").GetBoolean();
                    if (!finishDeno) { job.Run.Complete = complete; await commit(); }
                }
                else if (kind == "probe") done = true;
            }
            await process.WaitForExitAsync(CancellationToken.None); await stderr; token.ThrowIfCancellationRequested();
            if (process.ExitCode == VideoGenerationWorkerCrashException.AccessViolation)
                throw new VideoH3WorkerCrashException("VideoPrep.H3RuntimeFailed: native access violation\n" + errors);
            if (workerError == "SongClip.DenoAccelerateUnavailable" && profile?.Turbo == true)
                workerError = "SongClip.DenoTurboUnavailable";
            if (process.ExitCode != 0 || !done)
                throw new IOException(workerError?.StartsWith("VideoPrep.", StringComparison.Ordinal) == true
                    || workerError is "SongClip.DenoGpuRequired" or "SongClip.DenoAccelerateUnavailable" or "SongClip.DenoTurboUnavailable" ? workerError
                    : "VideoPrep.H3RuntimeFailed: " + workerError + "\n" + errors);
            ApplicationInspector.WorkerFinished(process);
            if (finishDeno && !probeOnly && complete)
            {
                var source = denoSource ?? throw new InvalidDataException("VideoPrep.H3InvalidResult");
                var video = source.GetProperty("video").GetString()!;
                var artifact = source.GetProperty("files").Deserialize<WorkerFile[]>()!.Single(file => file.RelativePath == video);
                var raw = RuntimeFileAudit.Contained(output, video);
                await VerifyFile(raw, artifact.Size, artifact.Sha256, token);
                var final = await VideoH3DenoFinish.WorkshopAsync(job, environment.Python, deno!, directory, raw, elapsed, log, token, kandinsky);
                var name = Path.GetFileName(final.File);
                var receipt = new WorkerFile(name, new FileInfo(final.File).Length, await H3MontageBinding.HashAsync(final.File, token));
                await AcceptFile(receipt, job.Run, project, output, token);
                var role = job.Run.Files.Single(file => file.RelativePath == name).Role;
                job.Run.Results.Add(new(Guid.NewGuid().ToString("N"), "whole", role,
                    source.GetProperty("seconds").GetDouble(), DateTimeOffset.UtcNow, final.Facts.Models));
                if (job.Run.GenerationSeconds is not null) job.Run.GenerationSeconds = elapsed();
                job.Run.Complete = true;
                await commit();
                log("[H3 event] " + JsonSerializer.Serialize(new { kind = "done", complete = true }));
            }
        }
        catch (Exception error)
        {
            await ApplicationInspector.WorkerFailedAsync(process, error, token,
                stderr.IsCompletedSuccessfully ? workerError + Environment.NewLine + errors : workerError);
            throw;
        }
        finally { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(CancellationToken.None); await stderr; }
    }
    private sealed record WorkerFile(string RelativePath, long Size, string Sha256);
    private static async Task VerifyFinalizationModels(VideoH3Run run, string output, OutputModelUse[] expected, CancellationToken token)
    {
        foreach (var take in run.Takes)
        {
            using var probe = await VideoRuntime.ProbeAsync(RuntimeFileAudit.Contained(output, take.Video), token);
            var tags = probe.RootElement.GetProperty("format").GetProperty("tags");
            var tag = tags.EnumerateObject().SingleOrDefault(p => p.Name.Equals("LOPATA_VIDEO", StringComparison.OrdinalIgnoreCase));
            var facts = tag.Value.ValueKind == JsonValueKind.String ? JsonSerializer.Deserialize<OutputProvenance>(tag.Value.GetString()!) : null;
            if (facts?.Program != "LOPATA" || facts.Scenario != "video-generation/minimax-h3"
                || facts.Models.Length != expected.Length || expected.Any(e => !facts.Models.Any(m => m.Id == e.Id && m.Revision == e.Revision && m.Role == e.Role)))
                throw new InvalidDataException("VideoPrep.H3ChangedProject");
        }
    }
    private static async Task AcceptFiles(JsonElement message, VideoH3Run run, VideoPreparationProject project, string output, CancellationToken token)
    {
        foreach (var file in message.GetProperty("files").Deserialize<WorkerFile[]>()!)
            await AcceptFile(file, run, project, output, token);
    }
    private static async Task AcceptFile(WorkerFile file, VideoH3Run run, VideoPreparationProject project, string output, CancellationToken token)
    {
        if (!VideoH3Run.SafeRelative(file.RelativePath)) throw new InvalidDataException("VideoPrep.H3InvalidResult");
        var path = RuntimeFileAudit.Contained(output, file.RelativePath);
        await VerifyFile(path, file.Size, file.Sha256, token);
        if (run.Files.Any(f => f.RelativePath == file.RelativePath)) return;
        var role = "h3-run/" + run.Id + "/" + Guid.NewGuid().ToString("N");
        project.Attachments.Add(new(path, role)); run.Files.Add(new(file.RelativePath, role, file.Size, file.Sha256));
    }
    internal static async Task RestoreFiles(VideoPreparationProject project, VideoH3Run run, string output, CancellationToken token)
    {
        foreach (var file in run.Files)
        {
            var source = project.Attachments.Single(a => a.Role == file.Role).Path;
            var target = RuntimeFileAudit.Contained(output, file.RelativePath);
            await VerifyFile(source, file.Size, file.Sha256, token);
            if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
            if (File.Exists(target)) { await VerifyFile(target, file.Size, file.Sha256, token); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var staging = target + "." + Guid.NewGuid().ToString("N") + ".restore";
            try
            {
                await using (var input = File.OpenRead(source))
                await using (var destination = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                    await input.CopyToAsync(destination, token);
                await VerifyFile(staging, file.Size, file.Sha256, token);
                token.ThrowIfCancellationRequested(); File.Move(staging, target);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
    }
    private static async Task VerifyFile(string path, long size, string sha, CancellationToken token)
    {
        Lopata.Updates.SafeUpdatePath.RejectLinks(path); await using var input = File.OpenRead(path);
        if (input.Length != size || !Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("VideoPrep.H3InvalidResult");
    }
    private static OutputModelUse[] Models(VideoH3Environment environment, bool upscale)
    {
        var card = environment.Cards.Single(c => c.ModelArtifactId == "video-h3-models");
        var names = new Dictionary<string, string>
        {
            ["minimax_h3_ref2va_pruned_int8_convrot.safetensors"] = "video and audio diffusion",
            ["qwen3vl_32b_minimax_h3_int8_convrot.safetensors"] = "text and image encoder",
            ["minimax_h3_video_vae_int8_convrot.safetensors"] = "video decoder",
            ["minimax_h3_audio_vae_fp32.safetensors"] = "audio decoder"
        };
        if (upscale) names["minimax_h3_video_vae_fp16.safetensors"] = "upscaled video decoder";
        var facts = names.Select(n => new OutputModelUse(card.ModelArtifactId + "/" + n.Key, n.Key, card.Revision, n.Value)).ToList();
        facts.AddRange(environment.Cards.Where(c => c.ModelArtifactId is VideoH3Catalog.ComfyId or VideoH3Catalog.Comfy047Id or "video-h3-source-timeline"
            || upscale && c.ModelArtifactId is "video-h3-upscale-model" or "video-h3-source-upscaler")
            .Select(c => new OutputModelUse(c.ModelArtifactId, c.DisplayName, c.Revision, c.ModelArtifactId == "video-h3-upscale-model" ? "latent upscaler" : "runtime")));
        return facts.ToArray();
    }
}
