using System.IO;
using System.Net.Http;
using Lopata.Network;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using Lopata.Updates;

namespace AIHub.Services.ProfessionalImages;

internal static partial class ProfessionalImageJoyType
{
    private const string OverlayComponent = "runtime.joytype-python";
    private static readonly SemaphoreSlim PreparationGate = new(1);
    private static readonly string[] PythonProfiles =
    [
        HardwareRuntimeCatalog.PythonCpuId, HardwareRuntimeCatalog.PythonCudaId, HardwareRuntimeCatalog.PythonCuda128Id,
        HardwareRuntimeCatalog.PythonXpuId, HardwareRuntimeCatalog.PythonRocmId
    ];

    internal static async Task<bool> PrepareAsync(bool download, int connections,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await PreparationGate.WaitAsync(token);
        try
        {
            var model = await ReadManifestAsync(Path.Combine(Tools, "model-files.json"), token);
            var ready = await VerifyFilesAsync(Component, ModelDirectory, ModelRevision, model, token);
            var overlayReady = await VerifyOverlayAsync(token);
            if (!download && (!ready || !overlayReady)) return false;
            if (download)
            {
                await ComponentLicenseGate.EnsureAsync([Component, OverlayComponent], token);
                if (!ready && !await DownloadModelAsync(model, connections, progress, token)) return false;
            }
            var python = await ProfessionalImagePreparation.PreparePythonAsync(download, PythonProfiles, progress, token);
            if (python is null) return false;
            if (!overlayReady) await InstallOverlayAsync(python, progress, token);
            return true;
        }
        finally { PreparationGate.Release(); }
    }

    private static async Task<bool> VerifyFilesAsync(string component, string directory, string revision,
        PinnedTreeFile[] files, CancellationToken token)
    {
        try
        {
            await RuntimeFileAudit.VerifyAsync(component, directory, revision, files, token);
            return true;
        }
        catch (IOException) { return false; }
        catch (InvalidDataException) { return false; }
    }

    private static async Task<bool> VerifyOverlayAsync(CancellationToken token)
    {
        var manifest = Path.Combine(OverlayDirectory, "files.json");
        if (!File.Exists(manifest)) return false;
        try
        {
            var files = await ReadManifestAsync(manifest, token);
            return await VerifyFilesAsync(OverlayComponent, OverlayDirectory, OverlayRevision, files, token);
        }
        catch (IOException) { return false; }
        catch (InvalidDataException) { return false; }
        catch (JsonException) { return false; }
    }

    private static async Task<bool> DownloadModelAsync(PinnedTreeFile[] files, int connections,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var transfer = await ModelStorageWorkGate.Current.EnterWorkAsync(token);
        var library = new ManagedModelLibraryStore();
        library.Upsert(ModelCard(files));
        using var acquisition = new ManagedModelAcquisitionService(library) { MaximumParallelConnections = connections };
        return (await acquisition.DownloadAsync(Component, progress, token)).Status == ManagedModelStatuses.Installed;
    }

    internal static async Task<ManagedModelArtifactCard> ReadModelCardAsync(CancellationToken token) =>
        ModelCard(await ReadManifestAsync(Path.Combine(Tools, "model-files.json"), token));

    private static ManagedModelArtifactCard ModelCard(PinnedTreeFile[] files)
    {
        const string source = "https://huggingface.co/" + ModelId;
        return new()
        {
            ModelArtifactId = Component, DisplayName = "JoyType-v1-1M", Family = "JoyType",
            RepositoryId = ModelId, Revision = ModelRevision, Provider = "Hugging Face",
            License = "Apache-2.0", Role = ManagedModelRoles.Tool, Format = "Safetensors",
            IsManaged = true, CanRemoveFiles = true, Origin = ManagedModelOrigins.PredefinedScenario,
            ModelsRoot = AppDataPaths.ComponentModelsDirectory, InstallDirectory = ModelDirectory, SourcePage = source,
            Files = files.Select(file => new ManagedModelArtifactFile
            {
                RelativePath = file.Path, SizeBytes = file.Size, Sha256 = file.Sha256,
                SourceUrl = $"{source}/resolve/{ModelRevision}/{file.Path}"
            }).ToList()
        };
    }

    private static async Task InstallOverlayAsync(string python, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken token)
    {
        using var installation = ComponentAudit.Installation();
        var cache = Path.Combine(AppDataPaths.ComponentDownloadsDirectory, "JoyType");
        await using var manifest = File.OpenRead(Path.Combine(Tools, "wheels.json"));
        var wheels = await JsonSerializer.DeserializeAsync<PinnedPythonArtifact[]>(manifest, cancellationToken: token)
            ?? throw new InvalidDataException("ProfessionalImage.TextComponents");
        using var http = new HttpClient(NetworkHttp.CreateHandler());
        var sources = await PinnedPythonDownloader.AcquireAsync(wheels, cache, http,
            (done, total) => progress?.Report(new(OverlayComponent, "JoyType · Python", done, total, 0, "downloading")), token);

        SafeUpdatePath.RejectLinks(OverlayDirectory);
        var stage = OverlayDirectory + ".installing-" + Guid.NewGuid().ToString("N");
        var previous = OverlayDirectory + ".previous-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var wheel in wheels)
                await PythonWheelExtractor.ExtractAsync(wheel, sources[wheel.FileName], stage, token, wheelLayout: false);

            await LayerRasterRuntime.RunAsync(python, stage,
                "import sys; sys.path.insert(0, sys.argv[1]); import cv2, torch; from diffusers import StableDiffusionControlNetPipeline",
                [stage], token, OverlayComponent);
            var files = new List<PinnedTreeFile>();
            foreach (var path in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                await using var file = File.OpenRead(path);
                files.Add(new(Path.GetRelativePath(stage, path).Replace('\\', '/'), file.Length,
                    Convert.ToHexString(await SHA256.HashDataAsync(file, token))));
            }
            await File.WriteAllTextAsync(Path.Combine(stage, "files.json"), JsonSerializer.Serialize(files), token);
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(OverlayDirectory)) Directory.Move(OverlayDirectory, previous);
            try { Directory.Move(stage, OverlayDirectory); }
            catch
            {
                if (Directory.Exists(previous)) Directory.Move(previous, OverlayDirectory);
                throw;
            }
            ComponentAudit.Invalidate(OverlayDirectory);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                SafeUpdatePath.RejectLinks(stage);
                Directory.Delete(stage, recursive: true);
            }
        }
    }
}
