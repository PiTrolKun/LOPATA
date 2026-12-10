using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;
using Lopata.Updates;

namespace AIHub;

public partial class MainWindow
{
    private void ScheduleRetiredSongClipCleanup()
    {
        if (!CanMaintainInstalledStorage || _updateService?.Installation is not { } installation) return;
        var token = _updateLifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var update = new UpdateTransaction(installation.Roots(), UpdateReleaseKeys.Trusted, installation.StateDirectory);
                if (update.ReadJournal() is { Phase: not (UpdatePhase.Healthy or UpdatePhase.RolledBack) }) return;
                await RetiredGlitchframeCleanup.RunAsync(new ManagedModelLibraryStore(), AppDataPaths.BaseDirectory,
                    new DelegateModelUsageGuard(_ => _managedModelOperationActive || _backgroundOperations?.IsRunning == true), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or InvalidOperationException or JsonException or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                OwnedProcessRegistry.Log("song_clip_cleanup_deferred", "SongClip", detail: error.GetType().Name);
            }
        }, token);
    }
}
