using System.IO;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

public sealed partial class ComponentManager
{
    // This retired entry is intentionally absent from the downloadable catalog.
    private static readonly ComponentCatalogEntry RetiredLyricsModel = new()
    {
        Id = "model.gigaam.v3-ctc", Version = "v3-ctc-a20a9b5b8ed9", FileName = "v3_ctc.ckpt"
    };

    internal bool HasRetiredMusicLyrics()
    {
        var legacy = FindRecord(_stateStore.Load(), RetiredLyricsModel);
        return legacy.Status == ComponentInstallStatuses.Installed ||
            File.Exists(Path.Combine(GetInstallDirectory(RetiredLyricsModel), RetiredLyricsModel.FileName));
    }

    internal async Task RemoveRetiredMusicLyricsAsync(CancellationToken token)
    {
        await InstallGate.WaitAsync(token);
        try
        {
            var state = _stateStore.Load();
            var legacy = FindRecord(state, RetiredLyricsModel);
            var directory = GetInstallDirectory(RetiredLyricsModel);
            var weights = Path.Combine(directory, RetiredLyricsModel.FileName);
            SafeUpdatePath.RejectLinks(weights);
            if (!string.IsNullOrEmpty(legacy.InstallPath) && !ManagedModelPathIdentity.SameDirectory(directory, legacy.InstallPath))
                throw new IOException("The retired GigaAM installation is outside its managed directory.");
            var download = legacy.DownloadPath;
            if (!string.IsNullOrEmpty(download) && File.Exists(download) &&
                IsComponentDownload(Path.GetFullPath(download)) &&
                string.Equals(Path.GetFileName(download), RetiredLyricsModel.FileName, StringComparison.OrdinalIgnoreCase))
                DeleteContainedFile(download);
            DeleteContainedFile(weights);
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
            state.Components.RemoveAll(item => string.Equals(item.ComponentId, RetiredLyricsModel.Id, StringComparison.OrdinalIgnoreCase));
            _stateStore.Save(state);
            _eventLog.Write("component_removed", new { RetiredLyricsModel.Id });
        }
        finally { InstallGate.Release(); }
    }
}
