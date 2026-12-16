using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Services.VideoUpscale;

internal sealed class KandinskyVsr(ManagedPythonSelection device, string runtime, string torch, string weights,
    IReadOnlyDictionary<string, long> cardMemory)
{
    internal const string Id = "kandinsky-vsr-2";
    internal const string Name = "Kandinsky VSR 2.0";
    internal const string Revision = "5932d05392420b67c1dac144d74212c442f0079e";
    internal const string RuntimeId = Id + "-runtime";
    private const string RuntimeRevision = "45594943c2929538392ca3bf6272621b6dc7740c";
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly HashSet<string> Profiles = [HardwareRuntimeCatalog.PythonCudaId, HardwareRuntimeCatalog.PythonCuda128Id];
    internal static readonly OutputModelUse Model = new(Id, Name, Revision, "video super-resolution");
    private static string ToolsPath => Path.Combine(AppContext.BaseDirectory, "Tools", "KandinskyVsr");

    private static Stream Resource(string file) => typeof(KandinskyVsr).Assembly.GetManifestResourceStream("AIHub.KandinskyVsr." + file)
        ?? throw new InvalidDataException("Missing Kandinsky component manifest: " + file);

    internal static bool IsCard(string id) => id is Id or RuntimeId or SongClipDenoComponents.SolTorchId;
    internal static IReadOnlyList<ManagedModelArtifactCard> Cards(string root) =>
    [
        Card(root, Id, Name + " · Q8_0", Revision, "model.json", "https://huggingface.co/kandinskylab/Kandinsky-6.0-VSR-2.0-distilled2steps-GGUF", "MIT"),
        .. SharedRuntimeCards(root)
    ];

    internal static IReadOnlyList<ManagedModelArtifactCard> SharedRuntimeCards(string root) =>
    [
        Card(root, RuntimeId, Name + " · Python runtime", RuntimeRevision, "runtime.json", "https://github.com/kandinskylab/kandinsky-video-sr", "MIT; Apache-2.0; PSF and third-party notices"),
        SongClipDenoComponents.AcceleratedCards(root).Single(card => card.ModelArtifactId == SongClipDenoComponents.SolTorchId)
    ];

    private static ManagedModelArtifactCard Card(string root, string id, string name, string revision, string manifest, string page, string license)
    {
        using var resource = Resource(manifest);
        return new()
        {
            ModelArtifactId = id, Family = Name, DisplayName = name, Provider = "Kandinsky Lab", Role = ManagedModelRoles.Tool,
            RepositoryId = page, Revision = revision, License = license, SourcePage = page, IsManaged = true, CanRemoveFiles = true,
            ModelsRoot = root, InstallDirectory = Path.Combine(root, "VideoUpscale", id, revision),
            Origin = ManagedModelOrigins.PredefinedScenario, Format = "GGUF / Python",
            Consumers = [
                new() { Id = "video_upscale", DisplayName = "Video upscale", Kind = "utility" },
                new() { Id = "song_clip", DisplayName = "Song → clip", Kind = "scenario" },
                new() { Id = "shorts", DisplayName = "Shorts", Kind = "scenario" },
                new() { Id = "video_h3", DisplayName = "Video workshop", Kind = "scenario" },
                .. (id == RuntimeId ? new ManagedModelConsumer[] { new() { Id = "image-utility", DisplayName = "Image utility", Kind = "utility" } } : [])
            ],
            Files = JsonSerializer.Deserialize<List<ManagedModelArtifactFile>>(resource)!
        };
    }

    internal static async Task<KandinskyVsr?> PrepareAsync(string root, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token, Action? onGpuProbeRetry = null)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await Gate.WaitAsync(token);
        try
        {
            var cards = Cards(root);
            var store = new ManagedModelLibraryStore();
            using var acquisition = new ManagedModelAcquisitionService(store) { MaximumParallelConnections = 4 };
            foreach (var card in cards)
            {
                var existing = store.Load(card.ModelArtifactId);
                if (existing?.Revision != card.Revision || existing.InstallDirectory != card.InstallDirectory
                    || !FileManifest(existing).SequenceEqual(FileManifest(card)))
                    store.Upsert(card);
            }
            await ComponentLicenseGate.EnsureAsync(cards.Select(card => card.ModelArtifactId).ToArray(), token);

            var manager = new ComponentManager();
            if (!manager.GetStatus().Any(status => Profiles.Contains(status.Entry.Id) && status.IsAvailable))
            {
                if (!download) return null;
                await manager.DownloadAndInstallAsync(HardwareRuntimeCatalog.PythonCuda128Id, null, token);
            }
            var selected = await ManagedPythonRuntime.ResolveAsync("cuda", token, Profiles, requireReliableGpuProbe: true,
                onGpuProbeTimeoutRetry: onGpuProbeRetry);
            foreach (var card in cards)
            {
                var current = await acquisition.VerifyAsync(card.ModelArtifactId, progress, token);
                if (current.Status != ManagedModelStatuses.Installed && download)
                    current = await acquisition.DownloadAsync(card.ModelArtifactId, progress, token);
                if (current.Status != ManagedModelStatuses.Installed) return null;
            }
            var package = cards.Single(card => card.ModelArtifactId == RuntimeId);
            string runtimePath;
            try { runtimePath = await UpscaleRuntime.PrepareAsync(package, token); }
            catch (Exception error) when (download && error is IOException or InvalidDataException)
            { runtimePath = await UpscaleRuntime.PrepareAsync(package, token, reinstall: true); }
            var torchPath = await SongClipDenoComponents.PrepareKandinskyTorchAsync(
                cards.Single(card => card.ModelArtifactId == SongClipDenoComponents.SolTorchId), token);
            var model = cards.Single(card => card.ModelArtifactId == Id);
            var files = new[] { "worker.py", "module_offload.py" }.Select(file =>
            {
                using var resource = Resource(file);
                return new PinnedTreeFile(file, resource.Length, Convert.ToHexString(SHA256.HashData(resource)).ToLowerInvariant());
            }).ToArray();
            await RuntimeFileAudit.VerifyAsync("Kandinsky.VSR.Adapter", ToolsPath, ApplicationBuildVersion.Value, files, token);
            await UpscaleFfmpeg.PrepareAsync(token);
            return new(selected, runtimePath, torchPath, model.InstallDirectory, ReadCardMemory());
        }
        finally { Gate.Release(); }
    }

    private static IEnumerable<(string Path, long Bytes, string Sha256, string Url, string Purpose, bool Required)> FileManifest(ManagedModelArtifactCard card) =>
        card.Files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).Select(file =>
            (file.RelativePath, file.SizeBytes, file.Sha256, file.SourceUrl, file.Purpose, file.IsRequired));

    private static IReadOnlyDictionary<string, long> ReadCardMemory()
    {
        try
        {
            return new ComputerPassportService().EnsurePassport().Gpus
                .Where(gpu => double.IsFinite(gpu.VramGb) && gpu.VramGb > 0)
                .GroupBy(gpu => gpu.Name.Trim().ToLowerInvariant())
                .ToDictionary(group => group.Key, group => (long)(group.Min(gpu => gpu.VramGb) * (1L << 30)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new Dictionary<string, long>(); }
    }

    internal async Task RunAsync(string input, string output, int width, int height, string rate, long frames,
        Action<string> log, CancellationToken token, string? memoryMarker = null,
        string? verifiedInputSha256 = null, Func<string, CancellationToken, Task>? verifyOutput = null)
    {
        var sourceHash = verifiedInputSha256 ?? await UpscaleMediaTools.Hash(input, token);
        var work = WorkerDirectory(output, sourceHash, width, height);
        Lopata.Updates.SafeUpdatePath.RejectLinks(work);
        Directory.CreateDirectory(work);
        var result = Path.Combine(work, "result.mkv");
        var request = Path.Combine(work, "request.json");
        var cache = ManagedWorkStorage.Current.Temporary("KandinskyVsrCache");
        Lopata.Updates.SafeUpdatePath.RejectLinks(cache);
        Directory.CreateDirectory(cache);
        if (memoryMarker is not null) Lopata.Updates.SafeUpdatePath.RejectLinks(memoryMarker);
        var hybrid = false;
        var retriedWithShortWindow = false;
        for (var attempt = 1; ; attempt++)
        {
            SongClipStore.Atomic(request, new { runtime, torch, weights, device = device.Device, source = input, work,
                output = result, width, height, rate, frames, hybrid, cardMemory,
                retainPartsUntilValidation = verifyOutput is not null,
                memoryMarker = memoryMarker ?? Path.Combine(work, "hybrid") });
            var python = RuntimeFileAudit.Contained(runtime, "Python/python.exe");
            var info = new ProcessStartInfo(python) { WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            info.Environment["HF_HUB_OFFLINE"] = "1";
            info.Environment["TRITON_CACHE_DIR"] = Path.Combine(cache, RuntimeRevision, "triton");
            info.Environment["TORCHINDUCTOR_CACHE_DIR"] = Path.Combine(cache, RuntimeRevision, "inductor");
            ManagedPythonLaunch.ScriptArguments(info, [Path.Combine(ToolsPath, "worker.py"), request]);
            using var process = await ApplicationInspector.StartWorkerAsync(info, Name, token, "python", device.Device);
            using var stop = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
            var diagnostics = "stage=worker_start";
            var frame = "0";
            var messages = ReadMessages();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync(CancellationToken.None);
            await messages;
            var error = await stderr;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode == 0) { ApplicationInspector.WorkerFinished(process); break; }
            var context = $"Kandinsky · attempt={attempt}; pid={process.Id}; exit=0x{process.ExitCode:X8}; device={device.Device}; confirmedFrames={frame}/{frames}; {diagnostics}";
            log(context);
            var workerLog = context + Environment.NewLine + error + Environment.NewLine;
            VideoFailureReport.Record(workerLog);
            try { await File.AppendAllTextAsync(RuntimeFileAudit.Contained(work, "worker.stderr.log"), workerLog, token); }
            catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
            { OwnedProcessRegistry.Log("worker_diagnostics_write_failed", Name, detail: logError.GetType().Name); }
            if (!hybrid && process.ExitCode == 73)
            {
                hybrid = true;
                ApplicationInspector.WorkerFinished(process);
                log("DenoQuality.MemoryRetry");
                continue;
            }
            if (!retriedWithShortWindow && process.ExitCode == 74)
            {
                hybrid = true;
                retriedWithShortWindow = true;
                ApplicationInspector.WorkerFinished(process);
                log("DenoQuality.ShortWindowRetry");
                continue;
            }
            var summary = error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            var failure = VideoGenerationWorkerCrashException.FromExit(process.ExitCode,
                $"{Name} (0x{process.ExitCode:X8}) · {diagnostics}" + (summary is null ? "" : " · " + summary));
            await ApplicationInspector.WorkerFailedAsync(process, failure, token, workerLog, reportDiagnostic: false);
            throw failure;

            async Task ReadMessages()
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    try
                    {
                        using var json = JsonDocument.Parse(line);
                        var root = json.RootElement;
                        var kind = root.TryGetProperty("kind", out var type) ? type.GetString() : null;
                        if (kind == "kandinsky-progress")
                        {
                            frame = root.GetProperty("index").GetRawText();
                            log(line);
                        }
                        else if (kind == "kandinsky-diagnostic")
                            diagnostics = string.Join("; ", root.EnumerateObject().Where(p => p.Name is not ("kind" or "fraction" or "message"))
                                .Select(p => $"{p.Name}={p.Value}"));
                        else if (json.RootElement.TryGetProperty("message", out var message)) log(message.GetString() ?? line);
                    }
                    catch (JsonException) { }
                }
            }
        }
        VideoFailureReport.Record($"Kandinsky · stage=output_validation; expectedFrames={frames}; size={width}x{height}");
        if (verifyOutput is null) await UpscaleMediaTools.Check(result, frames, width, height, token);
        else await verifyOutput(result, token);
        token.ThrowIfCancellationRequested();
        File.Move(result, output, true);
    }

    internal static string WorkerDirectory(string output, string sourceHash, int width, int height) =>
        output + $".kandinsky-{sourceHash[..16]}-{width}x{height}";

    internal static async Task<KandinskyVsr?> ForDenoAsync(DenoQuality quality, string modelsRoot,
        Action<string> report, CancellationToken token)
    {
        if (!quality.HasFlag(DenoQuality.Kandinsky)) return null;
        try { return await RequireAsync(modelsRoot, report, token); }
        catch (ManagedPythonGpuProbeFailedException error) { throw new IOException("SongClip.GpuProbeFailed", error); }
    }

    internal static async Task<KandinskyVsr> RequireAsync(string modelsRoot, Action<string> report, CancellationToken token)
    {
        report("DenoQuality.Preparing");
        return await PrepareAsync(modelsRoot, true, new Progress<ManagedModelDownloadProgress>(item =>
            report(item.Stage == "connecting"
                ? $"Kandinsky · {item.FileName} · {item.ModelArtifactId}"
                : $"Kandinsky · {item.ModelArtifactId} · {item.Stage} · {item.DownloadedBytes:N0}/{item.TotalBytes:N0}")), token,
            () => report("DenoQuality.GpuProbeRetry"))
            ?? throw new IOException("VideoUpscale.ComponentsRequired");
    }

    internal async Task<string> BeforeRtxAsync(string source, string work, string? crop, int width, int height, int frames,
        Action<string> report, CancellationToken token)
    {
        var sourceHash = await UpscaleMediaTools.Hash(source, token);
        var preparation = RuntimeFileAudit.Contained(work, $"kandinsky-{sourceHash[..16]}-{width}x{height}-{frames}");
        Directory.CreateDirectory(preparation);
        var input = RuntimeFileAudit.Contained(preparation, "source.mkv");
        var inputReceipt = RuntimeFileAudit.Contained(preparation, "source.json");
        var output = RuntimeFileAudit.Contained(preparation, "enhanced.mkv");
        var receiptFile = RuntimeFileAudit.Contained(preparation, "enhanced.json");
        if (File.Exists(receiptFile))
        {
            var receipt = UpscaleStore.Load<UpscalePart>(receiptFile);
            if (receipt.Path == output && receipt.Width == width && receipt.Height == height && receipt.Frames == frames
                && await UpscaleMediaTools.Valid(receipt, token))
                return output;
        }
        if (!File.Exists(inputReceipt) || UpscaleStore.Load<UpscalePart>(inputReceipt) is not { } saved
            || saved.Path != input || saved.Frames != frames || !await UpscaleMediaTools.Valid(saved, token))
        {
            await UpscaleFfmpeg.RunAsync(false, ["-nostdin", "-v", "error", "-y", "-i", source, "-map", "0:v:0",
                "-vf", string.IsNullOrEmpty(crop) ? "setsar=1" : crop + ",setsar=1", "-frames:v",
                frames.ToString(System.Globalization.CultureInfo.InvariantCulture), .. UpscaleMediaTools.Lossless, input], token);
            var media = await UpscaleMediaTools.Describe(input, token);
            UpscaleStore.Save(inputReceipt, await UpscaleMediaTools.Check(input, frames, media.Width, media.Height, token));
        }
        await RunAsync(input, output, width, height, "24/1", frames, report, token);
        UpscaleStore.Save(receiptFile, await UpscaleMediaTools.Check(output, frames, width, height, token));
        File.Delete(input);
        File.Delete(inputReceipt);
        return output;
    }
}
