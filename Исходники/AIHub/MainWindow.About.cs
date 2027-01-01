using System.Windows;

namespace AIHub;

public partial class MainWindow
{
    private AboutWindow? _aboutWindow;
    private StandWindow? _standChecks;

    private void OpenStandChecks()
    {
        if (_standChecks is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        _standChecks = new StandWindow(this, L, () =>
            (_storageSettings.Models.Locations.Select(l => l.Path).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "",
                _appSettings.ModelDownloads?.MaximumParallelConnections ?? 0),
            () => { ShowSettingsPage(); SettingsNavigator.RestoreSection("components"); Activate(); });
        _standChecks.Closed += (_, _) => _standChecks = null;
        _standChecks.Show();
    }

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        if (_aboutWindow is not null) { _aboutWindow.Activate(); return; }
        _aboutWindow = new AboutWindow(this, L("App.ProductName"), GetAppVersion(), L,
            () => ApplicationUpdates_Click(sender, e), OpenStandChecks);
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        _aboutWindow.Show();
    }
}
