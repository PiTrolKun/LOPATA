using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideCollisionControl
{
    private readonly Button _suggest = SuggestionButton("Suggest");
    private readonly Button _applySuggestion = SuggestionButton("ApplySuggestion");
    private readonly Button _cancelSuggestion = SuggestionButton("CancelSuggestion");
    private readonly TextBlock _suggestionStatus = CreateText(secondary: true);
    private ThrowingGameTerrainResult? _suggestionTerrain;
    private ThrowingGameSideCollisionData? _suggestionDraft;
    private CancellationTokenSource? _suggestionRequest;
    private string? _suggestionMessage;

    internal void SetSuggestionTerrain(ThrowingGameTerrainResult? terrain)
    {
        if (_suggestionTerrain == terrain) return;
        _suggestionTerrain = terrain;
        CancelSuggestion();
    }

    private FrameworkElement CreateSuggestionControls()
    {
        _suggest.Click += async (_, _) => await LoadSuggestionAsync();
        _applySuggestion.Click += (_, _) => ApplySuggestion();
        _cancelSuggestion.Click += (_, _) => CancelSuggestion();
        Unloaded += (_, _) => CancelSuggestion();
        ToolTipService.SetShowOnDisabled(_suggest, true);
        AutomationProperties.SetAutomationId(_suggestionStatus, Prefix + "SuggestionStatus");
        AutomationProperties.SetLiveSetting(_suggestionStatus, AutomationLiveSetting.Polite);
        _suggestionStatus.VerticalAlignment = VerticalAlignment.Center;
        _suggestionStatus.Margin = new Thickness(0, 3, 0, 3);
        var commands = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
        commands.Children.Add(_suggest);
        commands.Children.Add(_applySuggestion);
        commands.Children.Add(_cancelSuggestion);
        commands.Children.Add(_suggestionStatus);
        return commands;
    }

    private async Task LoadSuggestionAsync()
    {
        if (_suggestionRequest is not null || _suggestionTerrain is not { } terrain) return;
        var data = _canvas.GetMasks(_lastValidSettings);
        var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _suggestionRequest = request;
        _suggestionMessage = "Suggesting";
        ConfigureSuggestion();
        try
        {
            var suggestion = await Task.Run(() => ThrowingGameSidePlaneSuggestion.Build(data, terrain, request.Token), request.Token);
            if (!ReferenceEquals(_suggestionRequest, request) || request.IsCancellationRequested) return;
            if (suggestion is null) _suggestionMessage = "SuggestionUnavailable";
            else PreviewSuggestion(suggestion);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Throwing game depth suggestion {0}: {1}.", terrain.ProjectId, error.GetType().Name);
            if (ReferenceEquals(_suggestionRequest, request)) _suggestionMessage = "SuggestionUnavailable";
        }
        finally
        {
            if (ReferenceEquals(_suggestionRequest, request))
            {
                _suggestionRequest = null;
                ConfigureSuggestion();
            }
            request.Dispose();
        }
    }

    internal void PreviewSuggestion(ThrowingGameSidePlaneSuggestion suggestion)
    {
        var data = _canvas.GetMasks(_lastValidSettings);
        if (suggestion.Width != data.Width || suggestion.Height != data.Height
            || suggestion.Owners.Length != data.Middle.Length) return;

        byte[][] layers = [data.Foreground, data.Middle, data.Background];
        var assignedAny = false;
        for (var index = 0; index < suggestion.Owners.Length; index++)
        {
            var owner = suggestion.Owners[index];
            if (owner is < 1 or > 3 || (data.Foreground[index] | data.Middle[index] | data.Background[index]) != 0)
                continue;
            layers[owner - 1][index] = 1;
            assignedAny = true;
        }

        _suggestionDraft = assignedAny ? data : null;
        _canvas.ShowSuggestion(_suggestionDraft);
        _suggestionMessage = assignedAny ? "SuggestionReady" : "SuggestionNothing";
        ConfigureSuggestion();
    }

    private void ApplySuggestion()
    {
        if (_suggestionDraft is not { } data) return;
        _canvas.SetMasks(data);
        CancelSuggestion();
        Changed?.Invoke();
    }

    private void CancelSuggestion()
    {
        var request = _suggestionRequest;
        _suggestionRequest = null;
        request?.Cancel();
        if (_suggestionDraft is not null) _canvas.ShowSuggestion(null);
        _suggestionDraft = null;
        _suggestionMessage = null;
        ConfigureSuggestion();
    }

    private void ConfigureSuggestion()
    {
        var preview = _suggestionDraft is not null;
        _suggest.IsEnabled = _suggestionRequest is null && _suggestionTerrain is not null;
        _suggest.ToolTip = _suggestionTerrain is null ? T("SuggestionNeedsDepth") : null;
        AutomationProperties.SetHelpText(_suggest, _suggest.ToolTip as string ?? string.Empty);
        _suggest.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        _applySuggestion.Visibility = _cancelSuggestion.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        _suggest.Content = T("Suggest");
        _applySuggestion.Content = T("ApplySuggestion");
        _cancelSuggestion.Content = T("CancelSuggestion");
        _suggestionStatus.Text = _suggestionMessage is { } message ? T(message) : string.Empty;
        _suggestionStatus.Visibility = _suggestionMessage is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in _planeButtons) button.IsEnabled = !preview;
        _brush.IsEnabled = _eraser.IsEnabled = _diameter.IsEnabled = !preview;
    }

    private static Button SuggestionButton(string key)
    {
        var button = new Button { Padding = new(10, 4, 10, 4), Margin = new(0, 3, 8, 3) };
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        return button;
    }
}
