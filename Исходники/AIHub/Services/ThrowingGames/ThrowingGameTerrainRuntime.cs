using System.Diagnostics;
using System.IO;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameTerrainRuntime(ManagedModelLibraryStore library, StorageSettings storage, int parallel)
{
    private const string ProcessOwner = "ThrowingGames.Terrain";
    private static readonly SemaphoreSlim ModelPreparation = new(1);
    private static readonly string[] ModelIds = [MogeId, SkyId, ManagedModelCatalog.ImageLayerSam2Id, ManagedModelCatalog.ImageLayerFlorenceId];
    internal static OutputModelUse SamModelUse => LayerSamBatch.Model;
    internal static OutputModelUse FlorenceModelUse => LayerToolWorker.Florence;

    internal async Task<bool> PrepareAsync(bool download, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await ComponentLicenseGate.EnsureAsync(ModelIds, token);
        using var work = await ModelStorageWorkGate.Current.EnterWorkAsync(token);
        if ((await PrepareModelsAsync(download, progress, token)).Any(card => card.Status != ManagedModelStatuses.Installed))
            return false;
        if (!await PrepareTorchAsync(download, token)) return false;
        return await LayerRasterRuntime.PrepareAsync(download, progress, token, portrait: true);
    }

    internal async Task RunAsync(string requestPath, string outputDirectory, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await ComponentLicenseGate.EnsureAsync(ModelIds, token);
        using var work = await ModelStorageWorkGate.Current.EnterWorkAsync(token);
        var models = await PrepareModelsAsync(false, null, token);
        if (models.Any(card => card.Status != ManagedModelStatuses.Installed) ||
            !await LayerRasterRuntime.PrepareAsync(false, null, token, portrait: true))
            throw new BackgroundOperationWaitingException("Generation.DownloadRequired");

        if (!await PrepareTorchAsync(false, token)) throw new BackgroundOperationWaitingException("Generation.DownloadRequired");
        var runtime = await ManagedPythonRuntime.ResolveAsync("auto", token);
        var script = Path.Combine(AppContext.BaseDirectory, "Tools", "throwing_games_terrain.py");
        var moge = models.Single(card => card.ModelArtifactId == MogeId).InstallDirectory;
        var sky = models.Single(card => card.ModelArtifactId == SkyId).InstallDirectory;
        var sam = models.Single(card => card.ModelArtifactId == ManagedModelCatalog.ImageLayerSam2Id).InstallDirectory;
        var florence = models.Single(card => card.ModelArtifactId == ManagedModelCatalog.ImageLayerFlorenceId).InstallDirectory;
        var samScript = Path.Combine(outputDirectory, "terrain_sam2_worker.py");
        var florenceScript = Path.Combine(outputDirectory, "terrain_florence_worker.py");
        var dependencies = Path.Combine(Path.GetDirectoryName(LayerRasterRuntime.PortraitPython)!, "Lib", "site-packages");
        var start = new ProcessStartInfo(runtime.Python)
        {
            // CreateProcess limits the working directory length even when Python accepts long file arguments.
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(runtime.Python)!,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[]
        {
            "-I", "-B", script, "--request", requestPath, "--output", outputDirectory,
            "--weights", Path.Combine(moge, "model.pt"), "--moge", Path.Combine(moge, "moge-src"),
            "--utils3d", Path.Combine(moge, "utils3d-src"), "--sky", sky, "--deps", dependencies,
            "--sam", sam, "--sam-script", samScript,
            "--florence", florence, "--florence-script", florenceScript,
            "--device", runtime.Device
        }) start.ArgumentList.Add(arg);
        start.Environment["HF_HUB_OFFLINE"] = "1";
        start.Environment["TRANSFORMERS_OFFLINE"] = "1";

        SafeUpdatePath.RejectLinks(outputDirectory);
        SafeUpdatePath.RejectLinks(samScript);
        SafeUpdatePath.RejectLinks(florenceScript);
        Directory.CreateDirectory(outputDirectory);
        try
        {
            await WriteWorkerAsync(samScript, "AIHub.ImageLayers.Sam2", token);
            await WriteWorkerAsync(florenceScript, "AIHub.ImageLayers.Florence", token);
            OwnedProcessRegistry.Log("throwing_games_terrain_backend", ProcessOwner,
                detail: $"{runtime.Entry.Id}: {runtime.Device} ({runtime.Reason})");
            await ExecuteAsync(start, token);
        }
        finally
        {
            File.Delete(samScript);
            File.Delete(florenceScript);
        }
    }

    private static async Task WriteWorkerAsync(string path, string resourceName, CancellationToken token)
    {
        using var resource = typeof(LayerSamBatch).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new BackgroundOperationFailedException("ThrowingGames.Terrain.Error");
        await using var file = File.Create(path);
        await resource.CopyToAsync(file, token);
    }

    private async Task<ManagedModelArtifactCard[]> PrepareModelsAsync(bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        var root = storage.Models.Locations.Select(location => location.Path?.Trim())
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidDataException("Generation.StorageRequired");
        await ModelPreparation.WaitAsync(token);
        try
        {
            using var acquisition = new ManagedModelAcquisitionService(library) { MaximumParallelConnections = parallel };
            var ready = new List<ManagedModelArtifactCard>();
            var expected = ManagedModelCatalog.CreatePredefined(storage)
                .Where(card => ModelIds.Contains(card.ModelArtifactId)).ToArray();
            if (expected.Length != ModelIds.Length) throw new InvalidOperationException("Generation.DownloadRequired");
            foreach (var pinned in expected)
            {
                var previous = library.Load(pinned.ModelArtifactId);
                var selected = previous is not null && Matches(previous, pinned) ? previous : pinned;
                foreach (var file in pinned.Files)
                    SafeUpdatePath.RejectLinks(Path.Combine(selected.InstallDirectory, file.RelativePath));
                if (selected == pinned) library.Upsert(pinned);
                var card = await acquisition.VerifyAsync(pinned.ModelArtifactId, progress, token);
                if (card.Status != ManagedModelStatuses.Installed && download)
                    card = await acquisition.DownloadAsync(pinned.ModelArtifactId, progress, token);
                ready.Add(card);
            }
            return ready.ToArray();
        }
        finally { ModelPreparation.Release(); }
    }

    private static bool Matches(ManagedModelArtifactCard existing, ManagedModelArtifactCard pinned) =>
        existing.Revision == pinned.Revision && Directory.Exists(existing.InstallDirectory) &&
        existing.Files.Count == pinned.Files.Count && pinned.Files.All(file => existing.Files.Any(installed =>
            installed.RelativePath == file.RelativePath && installed.SizeBytes == file.SizeBytes && installed.IsRequired &&
            installed.SourceUrl == file.SourceUrl && installed.Sha256.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)));

    private static async Task<bool> PrepareTorchAsync(bool download, CancellationToken token)
    {
        var manager = new ComponentManager();
        var components = manager.GetStatus();
        if (components.Any(component => component.IsAvailable && component.Entry.Id is HardwareRuntimeCatalog.PythonCpuId
            or HardwareRuntimeCatalog.PythonCudaId or HardwareRuntimeCatalog.PythonCuda128Id
            or HardwareRuntimeCatalog.PythonXpuId or HardwareRuntimeCatalog.PythonRocmId)) return true;
        return download && (await manager.DownloadAndInstallAsync(HardwareRuntimeCatalog.PythonCpuId, null, token)).IsAvailable;
    }

    private static async Task ExecuteAsync(ProcessStartInfo start, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        using var process = OwnedProcessRegistry.Shared.Start(start, ProcessOwner);
        var errors = PythonRuntimeHealthProbe.ReadBoundedAsync(process.StandardError, deadline.Token);
        var output = PythonRuntimeHealthProbe.ReadBoundedAsync(process.StandardOutput, deadline.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(deadline.Token), errors, output);
            if (process.ExitCode == 0) return;
            OwnedProcessRegistry.Log("throwing_games_terrain_worker_failed", ProcessOwner,
                detail: $"Exit {process.ExitCode}: {await errors}\n{await output}");
            throw new BackgroundOperationFailedException("ThrowingGames.Terrain.Error");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new BackgroundOperationFailedException("ThrowingGames.Terrain.Timeout");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync(CancellationToken.None);
        }
    }
}
