using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AIHub.Controls.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ProfessionalImageView? _refinementEditor;
    private Button? _refinementExport;
    private Func<string?>? _refinementAuthor;
    private Func<VisualComponents>? _createRefinementComponents;
    private string? _refinementBasis;
    private Task _loadRefinement = Task.CompletedTask;
    private bool _refinementLoading;

    private bool RefinementStage => _stageIndex >= 0 && _stages[_stageIndex] == WorldStage.Refine;
    private bool IsRefinementBusy => RefinementStage && (_refinementLoading || _refinementEditor?.IsSceneBusy == true);

    private string CurrentRefinementBasis()
    {
        var basis = CurrentBasis ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
        if (!_world!.Settings.ExpandWorld) return basis;
        if (_layoutWithExpansion && SameFile(_layoutSource, basis) && _gameLayout?.ImagePath is { } shown)
            return shown;
        return SameFile(CurrentSource, _savedSource) ? _store!.GetExpandedWorldImagePath(_project!) ?? basis : basis;
    }

    private async Task LoadRefinementAsync(ContentControl host)
    {
        var previousStatus = _statusKey;
        try
        {
            var basis = CurrentRefinementBasis();
            if (_refinementEditor is { } existing && SameFile(_refinementBasis, basis))
            {
                Attach(existing);
                return;
            }

            _refinementBasis = null;
            _refinementLoading = true;
            UpdateRefinementControls();
            ShowStatus("ThrowingGames.Refine.Preparing");
            var game = _project!;
            var scene = await Task.Run(() => _store!.OpenSceneRefinement(game, basis));
            var editor = new ProfessionalImageView(key => _localize(key), _refinementAuthor, _createRefinementComponents,
                sceneRefinement: true);
            editor.OpenSceneProject(scene);
            editor.SaveSceneSetupBeforeWork = SaveSceneSetupBeforeWorkAsync;
            editor.SceneChanged += () => ShowStatus("ThrowingGames.Project.Unsaved");
            editor.SceneBusyChanged += UpdateRefinementControls;
            Attach(editor);
            _refinementEditor = editor;
            _refinementBasis = basis;
            ShowStatus(previousStatus);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException
            or NotSupportedException or FormatException)
        {
            _refinementBasis = null;
            Trace.TraceWarning("Throwing game scene refinement {0}: {1}.", ProjectId, error.GetType().Name);
            ShowStatus("ThrowingGames.Refine.OpenFailed");
        }
        finally
        {
            _refinementLoading = false;
            UpdateRefinementControls();
        }

        void Attach(ProfessionalImageView view)
        {
            if (view.Parent is ContentControl previous) previous.Content = null;
            host.Content = view;
        }
    }

    private async Task SaveSceneSetupBeforeWorkAsync()
    {
        await PersistWorldAsync();
        _refinementBasis = CurrentRefinementBasis();
    }

    private void UpdateRefinementControls()
    {
        if (_save is null || _refinementExport is null) return;
        var available = !_restoringStep && !_saving && !_expanding && !_perspectiveBusy && !IsRefinementBusy && !IsTerrainBusy
            && !IsCollisionBusy && !_sideAssemblyLoading && !_calibrationLoading && !_objectZonesLoading && _audioWorkspace?.MusicBusy != true;
        _save.IsEnabled = _back.IsEnabled = _home.IsEnabled = available;
        if (_imageModel is not null) _imageModel.IsEnabled = available && !IsStageBusy;
        _save.IsEnabled = available && _projectileEditor?.IsInputValid != false && _partsEditor?.IsInputValid != false;
        _refinementExport.Visibility = RefinementStage ? Visibility.Visible : Visibility.Collapsed;
        _refinementExport.IsEnabled = RefinementStage && available && _refinementBasis is not null;
        _terrain?.SetBusy(!available);
        if (_collisionHost is not null) _collisionHost.IsEnabled = available;
        if (_sideAssemblyHost is not null) _sideAssemblyHost.IsEnabled = available;
        if (_calibrationHost is not null) _calibrationHost.IsEnabled = available;
        if (_objectZonesHost is not null) _objectZonesHost.IsEnabled = available;
        if (_projectileEditor is not null) _projectileEditor.IsEnabled = available;
        if (_cannonEditor is not null) _cannonEditor.IsEnabled = available;
        UpdateStageNext();
    }

    private Task ExportRefinedSceneAsync() => _refinementExport!.IsEnabled && _refinementEditor is { } editor
        ? editor.ExportSceneAsync() : Task.CompletedTask;

    internal async Task<bool> ViewSceneRefinementResultAsync(string editorFolder, string operationId, bool selection)
    {
        if (_saving || _expanding || _perspectiveBusy || !OpenStage(WorldStage.Refine)) return false;
        await _loadRefinement;
        if (_refinementBasis is null || _refinementEditor is not { } editor) return false;
        if (!SameFile(editor.SceneProject?.RootFolder, editorFolder))
        {
            ShowStatus("ThrowingGames.Refine.BasisMismatch");
            return false;
        }

        return selection ? editor.OpenBackgroundSelection(editorFolder, operationId) : editor.OpenBackgroundResult(editorFolder, operationId);
    }
}
