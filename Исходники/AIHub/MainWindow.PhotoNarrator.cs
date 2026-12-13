using AIHub.Controls.PhotoNarrator;
using AIHub.Services.PhotoNarrator;

namespace AIHub;

public partial class MainWindow
{
    private PhotoNarratorWindow? _photoNarratorWindow;

    private void OpenPhotoNarrator()
    {
        if (_photoNarratorWindow is { } existing)
        {
            if (existing.WindowState == System.Windows.WindowState.Minimized)
                existing.WindowState = System.Windows.WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new PhotoNarratorWindow(this, L, () => _localizationService.CurrentLanguageCode,
            () => _isDarkTheme, path => _fileViewerService.Open(this, path, _appSettings.FileViewer, _isDarkTheme, _localizationService));
        _photoNarratorWindow = window;
        window.Closed += (_, _) => _photoNarratorWindow = null;
        window.Show();
    }

    private void RegisterPhotoNarratorOperation() =>
        _backgroundOperations!.Register(PhotoNarratorWork.Kind, async (state, token) => await PhotoNarratorWork.RestoreAsync(state, token));
}
