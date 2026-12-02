using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Lopata.Updates;

namespace AIHub.Controls;

public sealed partial class ScenarioNavigationControl
{
    private bool _openingThrowingGameExample;
    private bool _playingThrowingGameExample;

    private async void PlayThrowingGameExample()
    {
        if (_playingThrowingGameExample) return;
        _playingThrowingGameExample = true;
        try
        {
            var executable = ThrowingGameExample.ExecutablePath;
            SafeUpdatePath.RejectLinks(executable);
            if (!File.Exists(executable)) throw new FileNotFoundException();
            using var game = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            }) ?? throw new InvalidOperationException();
            await game.WaitForExitAsync(ApplicationBackgroundOperations.ExitToken);
            if (game.ExitCode != 0) throw new InvalidOperationException($"Example game exited with code {game.ExitCode}.");
        }
        catch (OperationCanceledException) when (ApplicationBackgroundOperations.ExitToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or Win32Exception)
        {
            ShowThrowingGameProjectError("ThrowingGames.Start.DemoFailed", error);
        }
        finally { _playingThrowingGameExample = false; }
    }

    private async void OpenThrowingGameExample()
    {
        if (_openingThrowingGameExample || _throwingGamesProjects is not { } store
            || Content is not ThrowingGamesStartControl start) return;
        _openingThrowingGameExample = true;
        start.IsEnabled = false;
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var project = await Task.Run(() => store.CreateExample(ThrowingGameExample.ArchivePath, token), token);
            if (!ReferenceEquals(Content, start)) return;
            ShowThrowingGameProject(project);
            if (Content is ThrowingGamesProjectControl editor) await editor.RestoreEditorStepAsync();
        }
        catch (OperationCanceledException) when (ApplicationBackgroundOperations.ExitToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (ReferenceEquals(Content, start)) ShowThrowingGameProjectError("ThrowingGames.Start.ExampleFailed", error);
        }
        finally
        {
            _openingThrowingGameExample = false;
            start.IsEnabled = true;
        }
    }
}
