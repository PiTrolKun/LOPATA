using System.Reflection;
using System.Windows;
using AIHub.Services;
using AIHub.Services.Books;

namespace AIHub;

public partial class MainWindow
{
    private System.Windows.Controls.CheckBox? _imageShellIntegrationSwitch;
    private System.Windows.Controls.CheckBox? _bookShellIntegrationSwitch;
    private bool _imageShellIntegrationInitialized;
    private string? _imageShellIntegrationLanguage;

    private ImageShellIntegration? ImageShellRegistration()
    {
        // UI render tests and tool hosts must never register their own testhost/dotnet executable.
        if (Assembly.GetEntryAssembly()?.GetName().Name != typeof(MainWindow).Assembly.GetName().Name) return null;
        return Environment.ProcessPath is { Length: > 0 } executable ? new ImageShellIntegration(executable) : null;
    }
    private AudioShellIntegration? AudioShellRegistration()
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != typeof(MainWindow).Assembly.GetName().Name) return null;
        return Environment.ProcessPath is { Length: > 0 } executable ? new AudioShellIntegration(executable) : null;
    }
    private MediaShellIntegration? VideoConverterShellRegistration()
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != typeof(MainWindow).Assembly.GetName().Name) return null;
        return Environment.ProcessPath is { Length: > 0 } executable ? MediaShellIntegration.Video(executable) : null;
    }
    private BookShellIntegration? BookShellRegistration()
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != typeof(MainWindow).Assembly.GetName().Name) return null;
        return Environment.ProcessPath is { Length: > 0 } executable ? new BookShellIntegration(executable) : null;
    }
    private void ApplyImageShellIntegration()
    {
#if UPDATE_STAND
        // A recovery smoke run uses the real app entry point but an isolated user profile.
        if (Environment.GetEnvironmentVariable("LOPATA_RECOVERY_TEST") == "1") return;
#endif
        _imageShellIntegrationInitialized = true;
        _imageShellIntegrationLanguage = _appSettings.LanguageCode;
        var enabled = _appSettings.Behavior.ImageShellIntegrationEnabled;
        var failures = ApplySharedShellGroups("refresh", enabled, ApplyBookShellIntegration);
        try { ApplyVectorIntegration(); }
        catch (Exception error) { OwnedProcessRegistry.Log("vector_shell_registration_failed","WindowsIntegration",detail:error.GetType().Name); }
        try { ApplyVideoIntegration(); }
        catch (Exception error) { OwnedProcessRegistry.Log("video_shell_registration_failed", "WindowsIntegration", detail: error.GetType().Name); }
        ApplyReaderIntegration();
        ApplyCollectionIntegration();
        if (failures.Length > 0) StatusText.Text = ShellRegistrationMessage(failures);
    }
    private void SetImageShellIntegration(bool enabled)
    {
        if (_refreshingSettingsWorkspace) return;
        var previous = _appSettings.Behavior.ImageShellIntegrationEnabled;
        bool? booksEnabled = null;
        void SetBooks(bool imagesEnabled)
        {
            var books = BookShellRegistration();
            if (books is null) return;
            booksEnabled ??= BookShellIntegration.ResolveEnabled(_appSettings.Behavior.BookShellIntegrationEnabled, books.IsEnabled);
            books.Apply(booksEnabled.Value, L, ImageShellCommands(imagesEnabled));
        }

        var failures = ApplySharedShellGroups("setting", enabled, () => SetBooks(enabled));
        if (failures.Length == 0)
        {
            try
            {
                _appSettings.Behavior.ImageShellIntegrationEnabled = enabled;
                _appSettingsStore.Save(_appSettings);
                return;
            }
            catch (Exception error)
            {
                OwnedProcessRegistry.Log("shell_preferences_save_failed", "WindowsIntegration", detail: error.GetType().Name);
            }
        }

        _appSettings.Behavior.ImageShellIntegrationEnabled = previous;
        var restoreFailures = ApplySharedShellGroups("restore", previous, () => SetBooks(previous));
        _refreshingSettingsWorkspace = true;
        try { RefreshImageShellIntegrationSetting(); } finally { _refreshingSettingsWorkspace = false; }
        var message = failures.Length > 0 ? ShellRegistrationMessage(failures) : L("WindowsIntegration.PreferencesSaveFailed");
        message += Environment.NewLine + (restoreFailures.Length == 0 ? L("WindowsIntegration.Restored")
            : LF("WindowsIntegration.RestoreFailed", ShellRegistrationGroupNames(restoreFailures)));
        StatusText.Text = message;
        System.Windows.MessageBox.Show(this, message, L("Settings.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private string[] ApplySharedShellGroups(string phase, bool enabled, Action booksAndImages) =>
        WindowsShellRegistration.Apply(phase,
            ("ImagesAndBooks", booksAndImages),
            ("Audio", () => AudioShellRegistration()?.Apply(enabled, L("WindowsIntegration.Menu"), L("AudioShell.Title"))),
            ("VideoConverter", () => VideoConverterShellRegistration()?.Apply(enabled, L("WindowsIntegration.Menu"), L("VideoConverter.Shell"))));

    private string ShellRegistrationGroupNames(string[] names) =>
        string.Join(", ", names.Select(name => L("WindowsIntegration.Group." + name)));

    private string ShellRegistrationMessage(string[] failed) =>
        LF(failed.Length == 3 ? "WindowsIntegration.GroupsFailed" : "WindowsIntegration.GroupsPartial",
            ShellRegistrationGroupNames(failed));
    private void RefreshImageShellIntegrationSetting()
    {
        if (_imageShellIntegrationSwitch is not null) _imageShellIntegrationSwitch.IsChecked = _appSettings.Behavior.ImageShellIntegrationEnabled;
        RefreshBookShellIntegrationSetting();
        RefreshCollectionSetting();
        if (_readerShellSwitch is not null) _readerShellSwitch.IsChecked = _appSettings.FileViewer.ReaderWindowsIntegrationEnabled;
        if (_vectorEditorSwitch is not null) _vectorEditorSwitch.IsChecked = _appSettings.Behavior.VectorEditorEnabled;
        if (_imageShellIntegrationInitialized && _imageShellIntegrationLanguage != _appSettings.LanguageCode) ApplyImageShellIntegration();
    }

    private BookImageShellCommands? ImageShellCommands(bool enabled) => ImageShellRegistration() is { } image
        ? new(image, enabled, L("WindowsIntegration.Menu"), L("WindowsIntegration.WebP"), L("WindowsIntegration.Upscale2"))
        : null;

    private void ApplyBookShellIntegration()
    {
        var registration = BookShellRegistration();
        if (registration is null) return;
        var enabled = BookShellIntegration.ResolveEnabled(_appSettings.Behavior.BookShellIntegrationEnabled, registration.IsEnabled);
        registration.Apply(enabled, L, ImageShellCommands(_appSettings.Behavior.ImageShellIntegrationEnabled));
        if (_appSettings.Behavior.BookShellIntegrationEnabled is null)
        {
            _appSettings.Behavior.BookShellIntegrationEnabled = enabled;
            try { _appSettingsStore.Save(_appSettings); }
            catch { _appSettings.Behavior.BookShellIntegrationEnabled = null; throw; }
        }
    }

    private void SetBookShellIntegration(bool enabled)
    {
        if (_refreshingSettingsWorkspace) return;
        var previous = _appSettings.Behavior.BookShellIntegrationEnabled;
        var registration = BookShellRegistration();
        var previousRegistration = registration?.IsEnabled ?? false;
        try
        {
            registration?.Apply(enabled, L, ImageShellCommands(_appSettings.Behavior.ImageShellIntegrationEnabled));
            _appSettings.Behavior.BookShellIntegrationEnabled = enabled;
            _appSettingsStore.Save(_appSettings);
        }
        catch (Exception error)
        {
            _appSettings.Behavior.BookShellIntegrationEnabled = previous;
            try { registration?.Apply(previousRegistration, L, ImageShellCommands(_appSettings.Behavior.ImageShellIntegrationEnabled)); }
            catch (Exception restoreError) { OwnedProcessRegistry.Log("book_shell_restore_failed", "WindowsIntegration", detail: restoreError.GetType().Name); }
            OwnedProcessRegistry.Log("book_shell_setting_failed", "WindowsIntegration", detail: error.GetType().Name);
            _refreshingSettingsWorkspace = true;
            try { RefreshBookShellIntegrationSetting(); } finally { _refreshingSettingsWorkspace = false; }
            System.Windows.MessageBox.Show(this, L("WindowsIntegration.Failed"), L("Settings.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RefreshBookShellIntegrationSetting()
    {
        if (_bookShellIntegrationSwitch is not null)
            _bookShellIntegrationSwitch.IsChecked = BookShellIntegration.ResolveEnabled(
                _appSettings.Behavior.BookShellIntegrationEnabled, BookShellRegistration()?.IsEnabled ?? false);
    }
}
