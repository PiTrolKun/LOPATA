using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameProjectileControl
{
    private async Task GenerateAsync()
    {
        if (_generateAsync is null || _generation is not null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _generation = request;
        SetTextureStatus("TextureGenerating");
        try
        {
            var style = string.IsNullOrWhiteSpace(_style.Text) ? T("DefaultStyle") : _style.Text;
            var result = await _generateAsync(style, request.Token);
            if (request.IsCancellationRequested) return;
            if (RenderTexture(result))
            {
                _preview = result;
                SetTextureStatus("TextureReady");
            }
        }
        catch (OperationCanceledException)
        {
            SetTextureStatus("TextureCanceled");
        }
        catch (BackgroundOperationWaitingException error)
        {
            SetTextureStatus(error.Message);
        }
        catch (BackgroundOperationFailedException error)
        {
            Trace.TraceWarning("Throwing game projectile texture generation: {0}.", error.Message);
            SetTextureStatus("TextureFailed");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace.TraceWarning("Throwing game projectile texture generation: {0}.", error.GetType().Name);
            SetTextureStatus("TextureFailed");
        }
        finally
        {
            _generation = null;
            RefreshTextureButtons();
        }
    }

    private void ApplyTexture()
    {
        if (_preview is not { } preview) return;
        AcceptedImport = _applied = preview;
        _preview = null;
        SetTextureStatus("TextureApplied");
        Changed?.Invoke();
    }

    private void DiscardTexture()
    {
        if (_preview is not { } preview) return;
        _preview = null;
        MarkTextureHandled(preview);
        SetTextureStatus(null);
        RenderTexture(_applied);
    }

    private void ResetTexture()
    {
        if (_preview is { } preview) MarkTextureHandled(preview);
        if (AcceptedImport is { } imported) MarkTextureHandled(imported);
        Settings = Settings with { Textures = null };
        AcceptedImport = _applied = _preview = null;
        SetTextureStatus("TextureReset");
        RenderTexture(null);
        Changed?.Invoke();
    }

    private static void MarkTextureHandled(ThrowingGameProjectileTextures files)
    {
        try { ThrowingGameProjectileTextureWork.MarkHandled(files); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Trace.TraceWarning("Throwing game projectile texture receipt: {0}.", error.GetType().Name); }
    }

    private bool RenderTexture(ThrowingGameProjectileTextures? paths)
    {
        try
        {
            var (metal, wood, atlas) = ReadMaterials(paths);
            _viewport.SetTextures(metal, wood, atlas);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FormatException)
        {
            Trace.TraceWarning("Throwing game projectile texture preview: {0}.", error.GetType().Name);
            SetTextureStatus("TextureFailed");
            return false;
        }
    }

    internal Model3D CreateAcceptedModel()
    {
        try
        {
            var (metal, wood, atlas) = ReadMaterials(_applied);
            return ThrowingGameProjectileModel.Create(metal, wood, atlas);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FormatException)
        {
            Trace.TraceWarning("Throwing game accepted projectile appearance: {0}.", error.GetType().Name);
            return ThrowingGameProjectileModel.Create();
        }
    }

    private static (BitmapSource? Metal, BitmapSource? Wood, bool Atlas) ReadMaterials(ThrowingGameProjectileTextures? paths)
    {
        if (paths is null) return (null, null, false);
        var metal = ThrowingGamePerspectiveRaster.ReadImage(paths.Metal, 1024);
        var wood = ThrowingGamePerspectiveRaster.ReadImage(paths.Wood, 1024);
        var atlas = paths.Atlas == ThrowingGameProjectileAtlas.Version;
        return (atlas ? metal : ThrowingGameProjectileTextureCoverage.Fill(metal, wood: false, atlas: false),
            atlas ? wood : ThrowingGameProjectileTextureCoverage.Fill(wood, wood: true, atlas: false), atlas);
    }

    private void SetTextureStatus(string? key)
    {
        _textureStatusKey = key;
        _textureStatus.Text = key is null ? "" : key.Contains('.') ? _localize(key) : T(key);
        RefreshTextureButtons();
    }

    private void RefreshTextureButtons()
    {
        var running = _generation is not null;
        _generate.IsEnabled = !running && _generateAsync is not null;
        _cancelGeneration.Visibility = running ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        _applyTexture.IsEnabled = _discardTexture.IsEnabled = !running && _preview is not null;
        _resetTexture.IsEnabled = !running && (_applied is not null || Settings.Textures is not null);
    }
}
