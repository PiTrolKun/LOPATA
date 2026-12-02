using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private void ConfigureSideRepair(ThrowingGameSideSceneAssemblyControl editor, ThrowingGameCollisionScene scene,
        BitmapSource frame, string fingerprint)
    {
        var work = _createExpansion?.Invoke().CreateSideRepairWork();
        if (work is null) return;
        editor.EnableRepairs(fingerprint, (layer, token) => _sideAssembly is { } current && current.Scene == scene
            ? work.GenerateAsync(scene, frame, current.Assembly, layer, _localize(SideAssemblyPrefix + "Repair"), token)
            : Task.FromResult<ThrowingGameSideRepairResult?>(null), Apply);
        if (ApplicationBackgroundOperations.Current is { } operations)
        {
            editor.Loaded += (_, _) => { operations.Changed += RestorePreview; RestorePreview(); };
            editor.Unloaded += (_, _) => operations.Changed -= RestorePreview;

            void RestorePreview()
            {
                _ = editor.Dispatcher.InvokeAsync(() =>
                {
                    if (editor.IsLoaded && ThrowingGameSideRepairWork.TryGetResult(operations.State, scene.ProjectId) is { } result)
                        editor.PreviewSideRepair(result);
                });
            }
        }

        async Task<string?> Apply(ThrowingGameSideRepairResult result)
        {
            if (!ReferenceEquals(editor, _sideAssemblyEditor) || _sideAssembly is not { } current
                || current.Scene != scene || ThrowingGameSideRepair.Fingerprint(scene, current.Assembly) != result.Fingerprint)
                return null;
            var project = _project!;
            var saved = await Task.Run(() => _store!.SaveSideRepair(project, result));
            if (ReferenceEquals(editor, _sideAssemblyEditor) && _sideAssembly is { } active && active.Scene == scene)
            {
                var repairs = active.Assembly.Repairs.With(result.Layer, saved);
                _sideAssembly = (scene, active.Assembly with { Repairs = repairs }, active.Terrain);
            }
            return saved;
        }
    }

    internal async Task<bool> ViewSideRepairAsync(ThrowingGameSideRepairResult result)
    {
        if (_stageIndex < 0) await RestoreEditorStepAsync(nameof(WorldStage.SideAssembly));
        else if (_stages[_stageIndex] != WorldStage.SideAssembly && CanAdvanceStage
            && _calibrationCollision is { Draft.Editor: ThrowingGameSideCollisionControl }
            && Array.IndexOf(_stages, WorldStage.SideAssembly) is >= 0 and var index)
        {
            ShowStage(index);
            await _stageLoad;
        }
        return !_restoringStep && _sideAssemblyEditor?.PreviewSideRepair(result) == true;
    }
}
