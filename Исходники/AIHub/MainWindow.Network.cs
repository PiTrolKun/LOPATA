using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using AIHub.Services;

namespace AIHub;

public partial class MainWindow
{
    private async void InstallNetworkMonitor(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button) return;
        button.IsEnabled = false;
        try
        {
            await NetworkMonitorSetup.InstallAsync(_appSettings.LanguageCode.StartsWith("ru", StringComparison.OrdinalIgnoreCase),
                _backgroundLifetime.Token);
            StatusText.Text = L("Resources.NetworkSetupComplete");
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException
            or CryptographicException or JsonException or Win32Exception or FormatException)
        {
            StatusText.Text = L("Resources.NetworkSetupIncomplete");
        }
        finally { button.IsEnabled = true; }
    }
}
