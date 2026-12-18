using System.IO;
using System.Text.Json;
using AIHub.Services;
using Lopata.Updates;

namespace AIHub;

public partial class MainWindow
{
    private void ScheduleRetiredMusicAceCleanup()
    {
        if (!CanMaintainInstalledStorage || _updateService?.Installation is not { } installation) return;
        var roots = MusicRemovalRoots();
        var token = _updateLifetime.Token;
        var versionChanged = _appSettings.Updates.StorageMaintenanceStartsRemaining > 0;
        _ = Task.Run(async () =>
        {
            try
            {
                var update = new UpdateTransaction(installation.Roots(), UpdateReleaseKeys.Trusted, installation.StateDirectory);
                var phase = update.ReadJournal()?.Phase;
                if (phase is not (null or UpdatePhase.Healthy)) return;
                var result = await RetiredMusicAceCleanup.RunAsync(new ManagedModelLibraryStore(), AppDataPaths.BaseDirectory,
                    roots, phase == UpdatePhase.Healthy || versionChanged, MusicProjects.Default.MigrateAceToFlash,
                    new DelegateModelUsageGuard(id => _managedModelOperationActive || _backgroundOperations?.IsRunning == true
                        || MusicPage.UsesArtifact(id)), token);
                if (result is not null)
                    OwnedProcessRegistry.Log(result.Complete ? "music_ace_cleanup_complete" : "music_ace_cleanup_deferred",
                        "Music", detail: $"migrated={result.Migrated}; failed={result.Failed}; bytes={result.Bytes}; preserved={result.Preserved}");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or InvalidOperationException or JsonException or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                OwnedProcessRegistry.Log("music_ace_cleanup_deferred", "Music", detail: error.GetType().Name);
            }
        }, token);
    }
}
