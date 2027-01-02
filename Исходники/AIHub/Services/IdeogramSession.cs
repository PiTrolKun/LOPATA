using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services;

// Lifetime and serialization are owned by ImageGenerationResident, just like sd.cpp.
internal sealed class IdeogramSession(string modelId, IReadOnlyList<ManagedModelArtifactCard> cards)
{
    internal const string ModelId = "ideogram46-realism";
    internal const string RuntimeId = "generation-ideogram46-comfy";
    private const string Component = "Generation.Ideogram";
    private Process? _process;
    private DirectoryInfo? _scratch;
    private Task<string>? _stderr;
    private string? _device;
    internal static bool Supports(string id) => id == ModelId;
    internal static bool UsesArtifact(string id) => ImageGenerationCatalog.Get(ModelId).Components.Contains(id)
        || id is VideoH3RuntimeCatalog.Id or VideoH3RuntimeCatalog.MaintenanceId
            or HardwareRuntimeCatalog.PythonCuda128Id or HardwareRuntimeCatalog.PythonCudaId;
    internal static bool Complete(ManagedModelArtifactCard card) => card.Files.All(file =>
        new FileInfo(Path.Combine(card.InstallDirectory, file.RelativePath)) is { Exists: true } info && info.Length == file.SizeBytes);

    private static ManagedModelArtifactCard Card(IReadOnlyList<ManagedModelArtifactCard> list, string id)
        => list.Single(c => c.ModelArtifactId == id);

    internal static async Task<(ManagedPythonSelection Python, string Libraries)> PrepareAsync(
        IReadOnlyList<ManagedModelArtifactCard> list, CancellationToken token)
    {
        if (!list.All(Complete)) throw new InvalidDataException("Generation.VerificationFailed");
        var libraries = await VideoH3Runtime.PrepareSharedLibrariesAsync(Card(list, VideoH3RuntimeCatalog.Id), token,
            _ => { }, Card(list, VideoH3RuntimeCatalog.MaintenanceId));
        try
        {
            var python = await ManagedPythonRuntime.ResolveAsync("cuda", token, requireReliableGpuProbe: true, requireGpu: true);
            return (python, libraries);
        }
        catch (Exception error) when (error is PythonHardwareProbeException or ManagedPythonGpuProbeFailedException)
        {
            throw new InvalidOperationException("Generation.Ideogram.Gpu", error);
        }
    }

    internal bool Matches(string id, IReadOnlyList<ManagedModelArtifactCard> next) =>
        _process is { HasExited: false } && id == modelId && cards.Count == next.Count &&
        cards.All(c => next.Any(n => n.ModelArtifactId == c.ModelArtifactId && n.Revision == c.Revision &&
            ManagedModelPathIdentity.SameDirectory(c.InstallDirectory, n.InstallDirectory)));

    private string Weight(string purpose) => ImageGenerationInstallation.Weight(
        cards.Where(c => ImageGenerationCatalog.Get(modelId).Components.Contains(c.ModelArtifactId)).ToArray(), purpose);

    internal async Task StartAsync(CancellationToken token)
    {
        var (python, libraries) = await PrepareAsync(cards, token);
        var runtime = Card(cards, RuntimeId);
        var scratch = _scratch = Directory.CreateTempSubdirectory("lopata-ideogram46-");
        // Always authenticate executable archives, even with quick presence checks enabled.
        var pinned = ImageGenerationCatalog.Manifest.Artifacts.Single(a => a.Id == RuntimeId);
        foreach (var file in pinned.Files)
        {
            await using var stream = File.OpenRead(Path.Combine(runtime.InstallDirectory, file.RelativePath));
            if (!Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Generation.VerificationFailed");
            stream.Position = 0;
            await Task.Run(() => ZipFile.ExtractToDirectory(stream, scratch.FullName), token);
        }
        var model = ImageGenerationCatalog.Get(modelId);
        var config = new
        {
            libraries, comfy = Path.Combine(scratch.FullName, "ComfyUI-" + pinned.Revision),
            model = Weight("model"), text = Weight("llm"), vae = Weight("vae"),
            accelerator = Weight("accelerator"), strength = model.AdapterStrength,
            modelId, steps = model.Steps, device = python.Device
        };
        var info = new ProcessStartInfo(python.Python)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = scratch.FullName,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["HF_HUB_OFFLINE"] = "1";
        info.Environment["TRANSFORMERS_OFFLINE"] = "1";
        foreach (var value in new[] { "-I", "-B", "-X", "utf8", Path.Combine(AppContext.BaseDirectory, "Tools", "ideogram46.py") })
            info.ArgumentList.Add(value);
        token.ThrowIfCancellationRequested();
        var process = _process = await ApplicationInspector.StartWorkerAsync(info, Component, token, python.Entry.Id, python.Device, modelId);
        _stderr = DrainAsync(process.StandardError);
        _device = python.Device;
        try
        {
            await SendAsync(config, token);
            ApplicationInspector.WorkerFinished(process);
            OwnedProcessRegistry.Log("model_ready", Component, process.Id, modelId);
        }
        catch (Exception error)
        {
            await ApplicationInspector.WorkerFailedAsync(process, error, token, _stderr.IsCompletedSuccessfully ? await _stderr : null);
            throw;
        }
    }

    internal Task<ImageGenerationGpuPlacement?> DrawAsync(ImageGenerationRequest request, int index, string output, CancellationToken token,
        Action<string, int>? report)
    {
        var steps = ImageGenerationCatalog.Get(modelId).Steps;
        return SendAsync(DrawPayload(request, index, output), token, steps, step => report?.Invoke(request.Id, step));
    }

    internal static object DrawPayload(ImageGenerationRequest request, int index, string output)
    {
        if (request.PoseReferences && request.ModelId != ModelId) throw new ArgumentException("Generation.InvalidInput");
        IdeogramReferences.ValidateCount(request.ReferenceImages.Length, request.PoseReferences);
        // This is a per-draw flag, never part of the resident worker configuration.
        return new
        {
            prompt = request.Prompt, width = request.Width, height = request.Height,
            references = request.ReferenceImages, poseReferences = request.PoseReferences,
            seed = request.Seeds[index], output, progress = true, reportPlacement = true
        };
    }

    private async Task<ImageGenerationGpuPlacement?> SendAsync(object payload, CancellationToken token, int steps = 0, Action<int>? report = null)
    {
        var process = _process!;
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(payload).AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
        return await ReadReplyAsync(process.StandardOutput, steps, report, token);
    }

    internal static async Task<ImageGenerationGpuPlacement?> ReadReplyAsync(TextReader replies, int steps, Action<int>? report, CancellationToken token)
    {
        // Only accept the expected sequence. Neither stdout text nor the prompt belongs in UI messages.
        for (var expected = 0; ; expected++)
        {
            token.ThrowIfCancellationRequested();
            var line = await replies.ReadLineAsync(token);
            if (steps > 0 && expected == 0 && line == "reference_error")
                throw new BackgroundOperationFailedException("Generation.Ideogram.ReferenceUnreadable");
            if (line == "oom") throw new BackgroundOperationFailedException("Generation.Ideogram.OutOfMemory");
            if (steps == 0 || expected > steps)
            {
                if (line == "ok") return null;
                if (steps > 0 && line == "ok hybrid") return ImageGenerationGpuPlacement.Hybrid;
                if (steps > 0 && line == "ok vram") return ImageGenerationGpuPlacement.Vram;
            }
            else if (line == FormattableString.Invariant($"step {expected}"))
            {
                report?.Invoke(expected);
                continue;
            }
            throw new BackgroundOperationFailedException("Generation.Ideogram.Failed");
        }
    }

    internal ImageGenerationRuntimeReceipt Receipt(ImageGenerationRequest request, ImageGenerationGpuPlacement? placement) =>
        new(request.EngineSetId, "ComfyUI 0.50.0", Card(cards, RuntimeId).Revision, _device!, RuntimeId)
        {
            Placement = placement?.ToString(), Schedule = modelId, ArtistRevision = Card(cards, "generation-ideogram46-base").Revision
        };

    private static async Task<string> DrainAsync(StreamReader reader)
    {
        var tail = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer)) > 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > 16384) tail.Remove(0, tail.Length - 16384);
        }
        return tail.ToString();
    }

    internal async Task StopAsync()
    {
        if (_process is { } process)
        {
            await ModelProcessRetirement.StopAsync(process, () => ImageGenerationNativeWorker.Stop(process));
            if (_stderr is not null && await _stderr is { Length: > 0 } log && log.Contains("Traceback", StringComparison.Ordinal))
                OwnedProcessRegistry.Log("request_failed", Component, process.Id, log);
            process.Dispose();
            _process = null;
        }
        if (_scratch is { } scratch)
        {
            _scratch = null;
            await CleanupScratchAsync(scratch);
        }
    }

    internal static async Task CleanupScratchAsync(DirectoryInfo scratch)
    {
        // Windows may briefly keep the CUDA extension mapped after the worker exits.
        for (int attempt = 0; ; attempt++)
        {
            Lopata.Updates.SafeUpdatePath.RejectLinks(scratch.FullName);
            try { scratch.Delete(recursive: true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4)
                {
                    OwnedProcessRegistry.Log("cleanup_failed", Component, detail: e.GetType().Name);
                    return;
                }
                await Task.Delay(100 << attempt).ConfigureAwait(false);
            }
        }
    }
}
