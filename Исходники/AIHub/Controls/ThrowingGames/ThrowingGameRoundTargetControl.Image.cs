using System.Diagnostics;
using System.IO;
using System.Windows;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameRoundTargetControl
{
    internal bool RestoreGeneratedImage(string path)
    {
        if (string.Equals(_pendingGeneratedPath, path, StringComparison.OrdinalIgnoreCase)) return true;
        return FaceImportPath is null && _generation is null && UseImage(path, generated: true);
    }

    internal void MarkSaved(ThrowingGameRoundTargetSettings settings)
    {
        AcknowledgeGeneratedImage();
        FaceImportPath = null;
        Settings = Settings with { FaceFile = settings.FaceFile };
        if (_faceStatusKey == "ImageReady") SetFaceStatus(null);
        RefreshActions();
    }

    private void LoadImage()
    {
        var dialog = new OpenFileDialog
        {
            Title = T("LoadImage"), Filter = T("ImageFilter"),
            CheckFileExists = true, RestoreDirectory = true
        };
        var owner = Window.GetWindow(this);
        if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true)
            UseImage(dialog.FileName, generated: false);
    }

    private async Task GenerateImageAsync()
    {
        if (_generateAsync is null || _generation is not null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _generation = request;
        SetFaceStatus("Generating");
        try
        {
            var prompt = _prompt.Text.Trim();
            var image = await _generateAsync(prompt.Length == 0 ? T("PromptDefault") : prompt, request.Token);
            if (!request.IsCancellationRequested && IsLoaded) UseImage(image, generated: true);
        }
        catch (OperationCanceledException) { SetFaceStatus("GenerationCanceled"); }
        catch (BackgroundOperationWaitingException error) { SetFaceStatus(error.Message); }
        catch (Exception error) when (error is BackgroundOperationFailedException or IOException or InvalidOperationException
            or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Trace.TraceWarning("Throwing game target image generation: {0}.", error.GetType().Name);
            SetFaceStatus("GenerationFailed");
        }
        finally
        {
            _generation = null;
            RefreshActions();
        }
    }

    private bool UseImage(string path, bool generated)
    {
        try
        {
            var bitmap = ThrowingGamePerspectiveRaster.ReadImage(path, 1024);
            AcknowledgeGeneratedImage();
            _image = bitmap;
            FaceImportPath = path;
            _pendingGeneratedPath = generated ? path : null;
            Settings = Settings with { FaceFile = null };
            RenderImage();
            SetFaceStatus("ImageReady");
            Changed?.Invoke();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or NotSupportedException or ArgumentException or FormatException)
        {
            Trace.TraceWarning("Throwing game target image preview: {0}.", error.GetType().Name);
            SetFaceStatus("LoadFailed");
            return false;
        }
    }

    private void ResetImage()
    {
        AcknowledgeGeneratedImage();
        FaceImportPath = null;
        Settings = Settings with { FaceFile = null };
        _image = null;
        RenderImage();
        SetFaceStatus(null);
        Changed?.Invoke();
    }

    private void AcknowledgeGeneratedImage()
    {
        if (_pendingGeneratedPath is not { } path) return;
        _pendingGeneratedPath = null;
        try { ThrowingGameRoundTargetImageWork.MarkHandled(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Throwing game target image receipt: {0}.", error.GetType().Name);
        }
    }
}
