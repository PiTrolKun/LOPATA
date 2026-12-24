using System.IO;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.ProfessionalImages;

internal enum ProfessionalImagePreparationState { Ready, Missing, MissingProjector }

internal sealed record ProfessionalImagePreparationItem(string Id, string Name, string UseKey,
    Func<bool, IProgress<ManagedModelDownloadProgress>?, CancellationToken, Task<ProfessionalImagePreparationState>> Prepare,
    Func<CancellationToken, Task<bool>>? HasRemovableFiles = null,
    Func<CancellationToken, Task<VisualModelRemovalPlan?>>? ReviewRemoval = null);

internal static class ProfessionalImagePreparation
{
    internal static IEnumerable<ProfessionalImagePreparationItem> Items(StorageSettings storage, int connections, IModelUsageGuard guard)
    {
        var components = new VisualComponents(storage, connections, guard);
        foreach (var id in ProfessionalImageExecutor.Profiles)
        {
            var ideogram = IdeogramSession.Supports(id);
            yield return new(id, ImageGenerationCatalog.DisplayName(id), ideogram ? "IdeogramUse" : "QwenUse", async (download, progress, token) =>
            {
                if (!ImageGenerationCatalog.SupportsEngineSet(ImageGenerationCatalog.Get(id), EngineSetSelection.ActiveId))
                    throw new InvalidOperationException("Generation.Qwen.EngineSetRequired");
                if (string.IsNullOrWhiteSpace(components.Root))
                    throw new InvalidOperationException("Generation.StorageRequired");
                var baseReady = components.ArtistPresent(id, images: false)
                    && await components.PrepareArtistAsync(id, images: false, download: false, progress, token) is not null;
                if (!baseReady && download)
                    baseReady = await components.PrepareArtistAsync(id, images: false, download: true, progress, token) is not null;
                // Ideogram's own ComfyUI bundle is checked by PrepareArtistAsync.
                if (!baseReady || !ideogram && !await VerifyImageRuntimeAsync(download, progress, token))
                    return ProfessionalImagePreparationState.Missing;
                if (id == VisualComponents.Base && await components.PrepareArtistProjectorAsync(download, progress, token) is null)
                    return ProfessionalImagePreparationState.MissingProjector;
                return ProfessionalImagePreparationState.Ready;
            }, token => Task.Run(() => components.HasRemovableFiles(id, artist: true), token),
                token => Task.Run(() => components.ReviewRemoval(id, artist: true), token));
        }

        var library = new ManagedModelLibraryStore();
        var removal = new ManagedModelRemovalService(library, guard);
        ManagedModelArtifactCard SamCard() => library.Load(ManagedModelCatalog.ImageLayerSam2Id)
            ?? ManagedModelCatalog.CreatePredefined(storage).Single(item => item.ModelArtifactId == ManagedModelCatalog.ImageLayerSam2Id);
        yield return new("SAM", ManagedModelCatalog.ImageLayerSam2Name, "SamUse", async (download, progress, token) =>
        {
            var card = SamCard();
            if (string.IsNullOrWhiteSpace(card.InstallDirectory))
                throw new InvalidOperationException("Generation.StorageRequired");
            if (!download && (!ManagedPythonRuntime.HasCpu || !card.Files.All(file =>
                File.Exists(Path.Combine(card.InstallDirectory, file.RelativePath)))))
                return ProfessionalImagePreparationState.Missing;
            if (!await new LayerAnalysisPreparation(library, storage, connections).PrepareSamPointsAsync(download, progress, token))
                return ProfessionalImagePreparationState.Missing;
            return await PreparePythonAsync(download, [HardwareRuntimeCatalog.PythonCpuId], progress, token) is null
                ? ProfessionalImagePreparationState.Missing : ProfessionalImagePreparationState.Ready;
        }, token => Task.Run(() => HasRemovableFiles(SamCard()), token),
            token => Task.Run(() => ReviewRemoval(SamCard(), removal), token));
        yield return new("JoyType", "JoyType-v1-1M", "JoyTypeUse",
            async (download, progress, token) => await ProfessionalImageJoyType.PrepareAsync(download, connections, progress, token)
                ? ProfessionalImagePreparationState.Ready : ProfessionalImagePreparationState.Missing,
            async token => Directory.Exists(ProfessionalImageJoyType.ModelDirectory)
                && HasRemovableFiles(await ProfessionalImageJoyType.ReadModelCardAsync(token)),
            async token => ReviewRemoval(await ProfessionalImageJoyType.ReadModelCardAsync(token), removal));
    }

    private static bool HasRemovableFiles(ManagedModelArtifactCard card) =>
        card.IsManaged && card.CanRemoveFiles && !card.IsSystem && !card.IsPinned
        && Directory.Exists(card.InstallDirectory) && ManagedModelRemovalService.InspectScenarioFiles(card).Length > 0;

    private static VisualModelRemovalPlan? ReviewRemoval(ManagedModelArtifactCard card, ManagedModelRemovalService removal)
    {
        removal.EnsureScenarioRemovalAllowed(card);
        var files = ManagedModelRemovalService.InspectScenarioFiles(card);
        return files.Length == 0 ? null : new(card.DisplayName, [card.DisplayName], [], files.Sum(file => file.Bytes),
            () => removal.RemoveReviewedScenarioFiles(card, files));
    }

    private static async Task<bool> VerifyImageRuntimeAsync(bool download, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken token)
    {
        var set = EngineSetSelection.ActiveId;
        try { return await VerifyAsync(); }
        catch (Exception error) when (download && error is (IOException or InvalidDataException))
        {
            await VisualComponents.DownloadEngineSetAsync(progress, token);
            return await VerifyAsync();
        }

        async Task<bool> VerifyAsync()
        {
            if (SdRuntimeSelector.AvailableExecutable(set) is not { } executable) return false;
            var directory = Path.GetDirectoryName(executable)!;
            await NativeEngineBundleVerifier.VerifyFilesAsync("sd", Path.GetFileName(directory), directory, token, set);
            return true;
        }
    }

    internal static async Task<string?> PreparePythonAsync(bool download, IReadOnlyList<string> profiles,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        const string cpu = HardwareRuntimeCatalog.PythonCpuId;
        var manager = new ComponentManager();
        var installed = manager.GetStatus().Where(item => item.IsAvailable && profiles.Contains(item.Entry.Id)).ToArray();
        foreach (var item in installed)
        {
            try
            {
                var directory = manager.GetInstallDirectory(item.Entry);
                await PythonRuntimeBundleVerifier.VerifyAsync(HardwareRuntimeCatalog.PythonProfile(item.Entry.Id), directory, token);
                return Path.Combine(directory, "python.exe");
            }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                ComponentAuditFailures.Report(error);
            }
        }
        if (!download) return null;
        var report = new Progress<ComponentDownloadProgress>(item => progress?.Report(new(item.ComponentId,
            "Python · PyTorch CPU", item.DownloadedBytes, item.TotalBytes, item.BytesPerSecond, item.Stage)));
        var runtime = await manager.DownloadAndInstallAsync(cpu, report, token, installed.Any(item => item.Entry.Id == cpu));
        if (!runtime.IsAvailable) return null;
        var root = manager.GetInstallDirectory(runtime.Entry);
        await PythonRuntimeBundleVerifier.VerifyCpuAsync(root, token);
        return Path.Combine(root, "python.exe");
    }
}
