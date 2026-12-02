using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGameRoundTargetControl? _roundTargetEditor;
    private ContentControl? _roundTargetHost;
    private bool _roundTargetDirty;
    private bool _roundTargetLoading;
    private string? _roundTargetPendingFace;

    internal bool ViewRoundTargetImage(string path)
    {
        if (_roundTargetEditor is { IsLoaded: true } editor) return editor.RestoreGeneratedImage(path);
        _roundTargetPendingFace = path;
        if (_world?.Settings.Perspective == ThrowingGamePerspective.Side)
        {
            if (_stageIndex < 0)
            {
                _ = RestoreEditorStepAsync(nameof(WorldStage.RoundTarget));
                return true;
            }
            return _cannonStageContext is null || OpenStage(WorldStage.RoundTarget);
        }
        return _launcherStageContext is null || OpenStage(WorldStage.RoundTarget);
    }

    private async Task LoadRoundTargetStageAsync(ContentControl host)
    {
        const string prefix = "ThrowingGames.RoundTarget.";
        _roundTargetLoading = true;
        var status = new TextBlock { Text = _localize(prefix + "Loading"), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        host.Content = status;
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var project = _project!;
            var settings = _roundTargetEditor?.Settings ?? ThrowingGameProjects.ReadRoundTarget(project);
            BitmapSource? face = null;
            if (settings.FaceFile is not null)
            {
                try
                {
                    var path = _store!.ResolveRoundTargetFace(project, settings)!;
                    face = await Task.Run(() => ThrowingGamePerspectiveRaster.ReadImage(path, 2048), token);
                }
                catch (Exception error) when (IsTerrainReadError(error))
                {
                    Trace.TraceWarning("Throwing game round target face {0}: {1}.", ProjectId, error.GetType().Name);
                }
            }
            if (!ReferenceEquals(host, _roundTargetHost)) return;
            if (_roundTargetEditor is null)
            {
                var work = _createExpansion?.Invoke().CreateRoundTargetImageWork();
                var editor = new ThrowingGameRoundTargetControl(_localize, settings, work is null ? null
                    : (style, cancel) => work.GenerateAsync(project.Id, style, _localize(prefix + "Generate"), cancel));
                _roundTargetEditor = editor;
                editor.Changed += () =>
                {
                    _roundTargetDirty = true;
                    ShowStatus("ThrowingGames.Project.Unsaved");
                };
                if (ApplicationBackgroundOperations.Current is { } operations)
                {
                    editor.Loaded += (_, _) => { operations.Changed += RestoreFace; RestoreFace(); };
                    editor.Unloaded += (_, _) => operations.Changed -= RestoreFace;

                    void RestoreFace() => _ = editor.Dispatcher.InvokeAsync(() =>
                    {
                        if (!editor.IsLoaded) return;
                        if (ThrowingGameRoundTargetImageWork.TryGetResult(operations.State, project.Id) is { } generated)
                            editor.RestoreGeneratedImage(generated);
                    });
                }
            }
            else if (_roundTargetEditor.Parent is ContentControl previous) previous.Content = null;
            if (_world?.Settings.Perspective == ThrowingGamePerspective.Side)
                _roundTargetEditor.SetSideContext(_cannonStageContext, _cannonEditor?.Settings, face);
            else
            {
                var context = _launcherStageContext;
                _roundTargetEditor.SetContext(context?.Scene, context?.Mesh, context?.Frame,
                    context?.Shovel ?? ThrowingGameProjects.ReadProjectile(project),
                    _launcherEditor?.Settings ?? ThrowingGameProjects.ReadLauncher(project), context?.Appearance ?? new Model3DGroup(),
                    face, _launcherEditor?.Reference);
            }
            host.Content = _roundTargetEditor;
            if (_roundTargetPendingFace is { } pending)
            {
                _roundTargetPendingFace = null;
                _roundTargetEditor.RestoreGeneratedImage(pending);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game round target {0}: {1}.", ProjectId, error.GetType().Name);
            status.Text = _localize(prefix + "OpenFailed");
        }
        finally
        {
            if (ReferenceEquals(host, _roundTargetHost))
            {
                _roundTargetLoading = false;
                UpdateRefinementControls();
            }
        }
    }

    private async Task SaveRoundTargetDraftAsync()
    {
        if (!_roundTargetDirty || _roundTargetEditor is not { } editor) return;
        var project = _project!;
        var settings = editor.Settings;
        var source = editor.FaceImportPath;
        var token = ApplicationBackgroundOperations.ExitToken;
        _project = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            return _store!.SaveRoundTarget(project, settings, source);
        }, token);
        if (editor.Settings != settings || editor.FaceImportPath != source) return;
        editor.MarkSaved(ThrowingGameProjects.ReadRoundTarget(_project));
        _roundTargetDirty = false;
    }
}
