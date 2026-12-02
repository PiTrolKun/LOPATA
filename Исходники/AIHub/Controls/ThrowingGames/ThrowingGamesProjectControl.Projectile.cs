using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGameProjectileControl? _projectileEditor;
    private bool _projectileDirty;

    private void AttachProjectileEditor(DockPanel container)
    {
        try
        {
            if (_projectileEditor is null)
            {
                var project = _project!;
                var settings = ThrowingGameProjects.ReadProjectile(project);
                ThrowingGameProjectileTextures? paths = null;
                try { paths = _store!.ResolveProjectileTextures(project, settings); }
                catch (Exception error) when (IsTerrainReadError(error))
                {
                    Trace.TraceWarning("Throwing game projectile texture {0}: {1}.", ProjectId, error.GetType().Name);
                }

                var work = _createExpansion?.Invoke().CreateProjectileTextureWork();
                _projectileEditor = new ThrowingGameProjectileControl(_localize, settings, paths,
                    work is null ? null : (style, token) => work.GenerateAsync(project.Id, style,
                        _localize("ThrowingGames.Projectile.Generate"), token));
                _projectileEditor.Changed += () =>
                {
                    _projectileDirty = true;
                    ShowStatus("ThrowingGames.Project.Unsaved");
                };
                _projectileEditor.ValidityChanged += UpdateRefinementControls;
                if (ApplicationBackgroundOperations.Current is { } operations)
                {
                    var editor = _projectileEditor;
                    editor.Loaded += (_, _) => { operations.Changed += RestorePreview; RestorePreview(); };
                    editor.Unloaded += (_, _) => operations.Changed -= RestorePreview;

                    void RestorePreview()
                    {
                        _ = editor.Dispatcher.InvokeAsync(() =>
                        {
                            if (editor.IsLoaded &&
                                ThrowingGameProjectileTextureWork.TryGetResult(operations.State, project.Id) is { } preview)
                                editor.PreviewRestored(preview);
                        });
                    }
                }
            }
            if (_projectileEditor.Parent is Panel previous) previous.Children.Remove(_projectileEditor);
            container.Children.Add(_projectileEditor);
            if (_projectileDirty) ShowStatus("ThrowingGames.Project.Unsaved");
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game projectile {0}: {1}.", ProjectId, error.GetType().Name);
            var message = new TextBlock { Text = _localize("ThrowingGames.Projectile.OpenFailed"), TextWrapping = TextWrapping.Wrap };
            message.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            container.Children.Add(message);
        }
    }

    internal bool ViewProjectileTextures(ThrowingGameProjectileTextures files) =>
        OpenStage(WorldStage.Projectile) && _projectileEditor?.PreviewRestored(files) == true;

    private async Task SaveProjectileDraftAsync()
    {
        if (!_projectileDirty || _projectileEditor is not { IsInputValid: true } editor) return;
        var project = _project!;
        var settings = editor.Settings;
        var imported = editor.AcceptedImport;
        var token = ApplicationBackgroundOperations.ExitToken;
        var result = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var saved = _store!.SaveProjectile(project, settings, imported);
            var stored = ThrowingGameProjects.ReadProjectile(saved);
            return (Project: saved, Settings: stored, Paths: _store.ResolveProjectileTextures(saved, stored));
        }, token);
        _project = result.Project;
        editor.MarkSaved(result.Settings, result.Paths);
        _projectileDirty = false;
    }
}
