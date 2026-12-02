using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamePartEditor
{
    private readonly TextBox _texturePrompt = new() { MaxLength = ThrowingGameRoundTargetImageWork.MaximumPrompt, TextWrapping = TextWrapping.Wrap };
    private readonly Image _generatedTexturePreview = new()
    {
        Height = 74, Stretch = Stretch.Uniform, HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
        Visibility = Visibility.Collapsed
    };
    private Button _generateTexture = null!;
    private Button _cancelTexture = null!;
    private Button _applyGeneratedTexture = null!;
    private TextBlock _textureGenerationStatus = null!;
    private string? _textureGenerationStatusKey;
    private string? _pendingGeneratedTexture;
    private readonly HashSet<string> _generatedImports = new(StringComparer.OrdinalIgnoreCase);
    private Func<string, CancellationToken, Task<string>>? _generateTextureAsync;
    private CancellationTokenSource? _textureGeneration;

    internal void ConfigureTextureGenerator(Func<string, CancellationToken, Task<string>> generate)
    {
        _generateTextureAsync = generate;
        UpdateGenerationPanel();
    }

    private StackPanel MakeTextureGenerationPanel()
    {
        var panel = new StackPanel { Margin = new(0, 5, 0, 0) };
        panel.Children.Add(Note("TexturePrompt"));
        Identify(_texturePrompt, "TexturePrompt", "TexturePrompt");
        panel.Children.Add(_texturePrompt);
        _generateTexture = Command("GenerateTexture", () => _ = GenerateTextureAsync());
        _cancelTexture = Command("CancelTextureGeneration", () => _textureGeneration?.Cancel());
        panel.Children.Add(Buttons(_generateTexture, _cancelTexture));
        _textureGenerationStatus = Note("TextureGenerated");
        AutomationProperties.SetAutomationId(_textureGenerationStatus, Prefix + "TextureGenerationStatus");
        AutomationProperties.SetLiveSetting(_textureGenerationStatus, AutomationLiveSetting.Polite);
        panel.Children.Add(_textureGenerationStatus);
        panel.Children.Add(_generatedTexturePreview);
        _applyGeneratedTexture = Command("ApplyGeneratedTexture", ApplyGeneratedTexture);
        panel.Children.Add(Buttons(_applyGeneratedTexture));
        return panel;
    }

    internal bool OfferGeneratedTexture(string path)
    {
        if (string.Equals(_pendingGeneratedTexture, path, StringComparison.OrdinalIgnoreCase)
            || _textureImports.Values.Contains(path, StringComparer.OrdinalIgnoreCase)) return true;
        try
        {
            _generatedTexturePreview.Source = ThrowingGamePerspectiveRaster.ReadImage(path, 256);
            _pendingGeneratedTexture = path;
            SetTextureGenerationStatus("TextureGenerated");
            return true;
        }
        catch (Exception error) when (IsTextureError(error))
        {
            Trace.TraceWarning("Throwing game part generation preview: {0}.", error.GetType().Name);
            SetTextureGenerationStatus("TextureGenerationFailed");
            return false;
        }
    }

    private async Task GenerateTextureAsync()
    {
        if (_generateTextureAsync is null || _textureGeneration is not null || SelectedPrimitive is not { } target) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _textureGeneration = request;
        SetTextureGenerationStatus("TextureGenerating");
        try
        {
            var prompt = _texturePrompt.Text.Trim();
            var path = await _generateTextureAsync(prompt.Length == 0 ? T("TexturePromptDefault") : prompt, request.Token);
            if (request.IsCancellationRequested) return;
            if (IsLoaded && IsEnabled && ReferenceEquals(SelectedPrimitive, target) && LoadGeneratedTexture(path))
            {
                ClearGeneratedTexture();
                SetTextureGenerationStatus("TextureGeneratedApplied");
            }
            else OfferGeneratedTexture(path);
        }
        catch (OperationCanceledException) { SetTextureGenerationStatus("TextureGenerationCanceled"); }
        catch (BackgroundOperationWaitingException error) { SetTextureGenerationStatus(error.Message); }
        catch (Exception error) when (error is BackgroundOperationFailedException || IsTextureError(error))
        {
            Trace.TraceWarning("Throwing game part generation: {0}.", error.GetType().Name);
            SetTextureGenerationStatus("TextureGenerationFailed");
        }
        finally
        {
            _textureGeneration = null;
            UpdateGenerationPanel();
        }
    }

    private void ApplyGeneratedTexture()
    {
        if (_pendingGeneratedTexture is not { } path || !LoadGeneratedTexture(path)) return;
        ClearGeneratedTexture();
        SetTextureGenerationStatus("TextureGeneratedApplied");
    }

    private bool LoadGeneratedTexture(string path)
    {
        if (!TryLoadTexture(path)) return false;
        _generatedImports.Add(path);
        return true;
    }

    private void ClearGeneratedTexture()
    {
        _pendingGeneratedTexture = null;
        _generatedTexturePreview.Source = null;
    }

    private void SetTextureGenerationStatus(string? key)
    {
        _textureGenerationStatusKey = key;
        UpdateGenerationPanel();
    }

    private void UpdateGenerationPanel()
    {
        var hasResult = _pendingGeneratedTexture is not null;
        var hasShape = SelectedPrimitive is not null;
        _generateTexture.IsEnabled = hasShape && _generateTextureAsync is not null && _textureGeneration is null;
        _cancelTexture.Visibility = _textureGeneration is not null ? Visibility.Visible : Visibility.Collapsed;
        _applyGeneratedTexture.Visibility = _generatedTexturePreview.Visibility = hasResult ? Visibility.Visible : Visibility.Collapsed;
        _applyGeneratedTexture.IsEnabled = hasShape;
        _textureGenerationStatus.Visibility = _textureGenerationStatusKey is null ? Visibility.Collapsed : Visibility.Visible;
        _textureGenerationStatus.Text = _textureGenerationStatusKey is not { } key ? ""
            : key.Contains('.') ? _localize(key) : T(key);
    }

    private void AcknowledgeSavedTextureResults()
    {
        var names = Parts.SelectMany(part => part.Primitives).Select(primitive => primitive.TextureFile).OfType<string>()
            .Distinct(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!_textureImports.TryGetValue(name, out var path) || !_generatedImports.Remove(path)) continue;
            try { ThrowingGameRoundTargetImageWork.MarkPartTextureHandled(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Throwing game part texture receipt: {0}.", error.GetType().Name);
            }
        }
    }
}
