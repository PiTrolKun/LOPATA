using System.IO;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

internal static class LivingArcadeGameDojoDownload
{
    internal const string ArtifactId = "model-gamedojo-4b-q4km";
    internal const long TotalBytes = LivingArcadeGameDojoRuntime.TotalBytes;

    internal static long RemainingBytes(StorageSettings storage)
    {
        if (LivingArcadeGameDojoRuntime.FindLocalDirectory(storage) is not null) return 0;
        if (LivingArcadeModels.ModelsRoot(storage) is not { } root || !Path.IsPathFullyQualified(root)) return TotalBytes;

        var card = ModelStorageAddresses.Current.Resolve(ManagedModelCatalog.CreateLivingArcadeGameDojo(root));
        var directory = card.InstallDirectory;
        return LivingArcadeGameDojoRuntime.Files.Sum(file => RemainingBytes(directory, file));
    }

    internal static async Task<bool> VerifyAsync(StorageSettings storage, CancellationToken token)
    {
        using var work = await ModelStorageWorkGate.Current.EnterWorkAsync(token).ConfigureAwait(false);
        return await LivingArcadeGameDojoRuntime.FindVerifiedLocalDirectoryAsync(storage, token).ConfigureAwait(false) is not null;
    }

    internal static async Task DownloadAsync(StorageSettings storage, int connections,
        IProgress<LivingArcadePreparationProgress> progress, CancellationToken token)
    {
        var root = LivingArcadeModels.ModelsRoot(storage);
        if (root is null || !Path.IsPathFullyQualified(root) || !Directory.Exists(root))
            throw new DirectoryNotFoundException("Arcade.Preparation.StorageRequired");

        await ComponentLicenseGate.EnsureAsync(ArtifactId, token);
        using var work = await ModelStorageWorkGate.Current.EnterWorkAsync(token);
        var store = new ManagedModelLibraryStore();
        var card = store.Upsert(ManagedModelCatalog.CreateLivingArcadeGameDojo(root));
        foreach (var file in card.Files)
        {
            RuntimeFileAudit.Contained(card.InstallDirectory, file.RelativePath);
            RuntimeFileAudit.Contained(card.InstallDirectory, file.RelativePath + ".part");
        }
        using var acquisition = new ManagedModelAcquisitionService(store) { MaximumParallelConnections = connections };
        var installed = await acquisition.DownloadAsync(card.ModelArtifactId, new DownloadProgress(progress), token);
        if (installed.Status != ManagedModelStatuses.Installed)
            throw new InvalidDataException("Arcade.Preparation.Failed");
    }

    private static long RemainingBytes(string directory, PinnedTreeFile file)
    {
        if (LivingArcadeGameDojoRuntime.IsPresent(directory, file)) return 0;
        try
        {
            var path = RuntimeFileAudit.Contained(directory, file.Path);
            return Math.Max(0, file.Size - SegmentedModelFileDownloader.GetPartialStoredBytes(path, file.Size));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { return file.Size; }
    }

    private sealed class DownloadProgress(IProgress<LivingArcadePreparationProgress> progress)
        : IProgress<ManagedModelDownloadProgress>
    {
        public void Report(ManagedModelDownloadProgress value) =>
            progress.Report(new(value.Stage is "verifying" or "verified"
                ? "Arcade.Preparation.Checking" : "Arcade.Preparation.GameDojoDownloading",
                value.DownloadedBytes, value.TotalBytes, (long)value.BytesPerSecond));
    }
}
