using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private Button? _resetExample;
    private bool _resettingExample;
    internal event Action<ThrowingGameProject>? ExampleReset;

    private Button CreateResetExampleButton()
    {
        var button = CreateButton("ThrowingGames.Project.ResetExample");
        button.Margin = new Thickness(0, 10, 0, 0);
        button.Click += async (_, _) => await ResetExampleAsync();
        _resetExample = button;
        return button;
    }

    private async Task ResetExampleAsync()
    {
        if (_restoringStep || IsStageBusy || _project is not { ExampleId: ThrowingGameExample.Id } project
            || Window.GetWindow(this) is not { } owner) return;
        var title = _localize("ThrowingGames.Project.ResetExample");
        if (MessageBox.Show(owner, _localize("ThrowingGames.Project.ResetExampleConfirm"), title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        _audioWorkspace?.StopPreview();
        FindGameWindow(owner)?.Close();
        _resettingExample = true;
        _resetExample!.IsEnabled = false;
        SetBusy(true);
        var token = ApplicationBackgroundOperations.ExitToken;
        try
        {
            var store = _store!;
            var restored = await Task.Run(() => store.ResetExample(project.Id, ThrowingGameExample.ArchivePath, token), token);
            ExampleReset?.Invoke(restored);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException)
        {
            Trace.TraceWarning("Throwing game example reset: {0}.", error.GetType().Name);
            ShowStatus("ThrowingGames.Project.ResetExampleFailed");
        }
        finally
        {
            _resettingExample = false;
            _resetExample.IsEnabled = true;
            SetBusy(false);
        }
    }
}
