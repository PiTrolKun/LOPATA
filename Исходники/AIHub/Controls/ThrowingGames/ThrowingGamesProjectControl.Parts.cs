using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGamePartEditor? _partsEditor;
    private bool _partsDirty;
    private string? _pendingPartTexture;

    private double MaximumPartSize => (_world?.Settings.Perspective == ThrowingGamePerspective.Side
        ? new ThrowingGameTopObjectSizes(_cannonStageContext?.Scene is { Surface.Metric: true } side
            ? side.ShovelLength : ThrowingGameLauncherAnimation.ShovelLength)
        : _launcherStageContext?.Sizes ?? new ThrowingGameTopObjectSizes(ThrowingGameLauncherAnimation.ShovelLength)).OpponentHeight;

    internal bool ViewPartTexture(string path)
    {
        if (_partsEditor is { IsLoaded: true } editor) return editor.OfferGeneratedTexture(path);
        _pendingPartTexture = path;
        if (_stageIndex < 0 && _world?.Settings.Perspective == ThrowingGamePerspective.Side)
        {
            _ = RestoreEditorStepAsync(nameof(WorldStage.Parts));
            return true;
        }
        if ((_launcherStageContext is not null || _cannonStageContext is not null) && OpenStage(WorldStage.Parts)) return true;
        ShowStatus("ThrowingGames.Parts.OpenToApplyTexture");
        return false;
    }

    private void AttachPartEditor(Panel host)
    {
        try
        {
            if (_partsEditor is null)
            {
                var editor = new ThrowingGamePartEditor(_localize, ThrowingGameProjects.ReadParts(_project!),
                    name => _store!.ResolvePartTexture(_project!, name));
                editor.Changed += () =>
                {
                    _partsDirty = true;
                    ShowStatus("ThrowingGames.Project.Unsaved");
                };
                editor.InputValidityChanged += UpdateRefinementControls;
                var work = _createExpansion?.Invoke().CreatePartTextureWork();
                if (work is not null)
                    editor.ConfigureTextureGenerator((prompt, token) => work.GenerateAsync(_project!.Id, prompt,
                        _localize("ThrowingGames.Parts.TextureGenerateTitle"), token));
                if (ApplicationBackgroundOperations.Current is { } operations)
                {
                    editor.Loaded += (_, _) => { operations.Changed += RestoreTexture; RestoreTexture(); };
                    editor.Unloaded += (_, _) => operations.Changed -= RestoreTexture;

                    void RestoreTexture() => _ = editor.Dispatcher.InvokeAsync(() =>
                    {
                        if (editor.IsLoaded &&
                            ThrowingGameRoundTargetImageWork.TryGetPartTextureResult(operations.State, _project!.Id) is { } generated)
                            editor.OfferGeneratedTexture(generated);
                    });
                }
                _partsEditor = editor;
            }
            _partsEditor.SetMaximumPartSize(MaximumPartSize);
            if (_partsEditor.Parent is Panel previous) previous.Children.Remove(_partsEditor);
            host.Children.Add(_partsEditor);
            if (_pendingPartTexture is { } pending && _partsEditor.OfferGeneratedTexture(pending)) _pendingPartTexture = null;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException)
        {
            Trace.TraceWarning("Throwing game part editor {0}: {1}.", ProjectId, error.GetType().Name);
            var status = new TextBlock { Text = _localize("ThrowingGames.Parts.LoadFailed"), TextWrapping = TextWrapping.Wrap };
            status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            host.Children.Add(status);
        }
    }

    private async Task SavePartsDraftAsync()
    {
        if (!_partsDirty || _partsEditor is not { } editor) return;
        var project = _project!;
        var parts = editor.Parts;
        var imports = new Dictionary<string, string>(editor.TextureImports, StringComparer.Ordinal);
        var maximum = MaximumPartSize;
        var token = ApplicationBackgroundOperations.ExitToken;
        _project = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            return _store!.SaveParts(project, parts, imports, maximum);
        }, token);
        editor.MarkTexturesSaved();
        _partsDirty = false;
    }
}
