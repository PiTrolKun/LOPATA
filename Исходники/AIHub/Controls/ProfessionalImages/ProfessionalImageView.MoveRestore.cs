using System.Security.Cryptography;
using System.Windows;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private const string MoveObjectModelKey = "Edit.MoveObject";

    private void RefreshMoveObjectModelMenu()
    {
        if (!_sceneRefinement) RefreshModelMenu(ProfessionalImageOperation.Edit, _applyObjectPlacement, MoveObjectModelKey);
    }

    private async Task ApplyObjectPlacementAsync()
    {
        if (!ObjectPlacementIsDraft || !CanPlaceObject || _objectPlacement is not { } draft) return;
        var controller = ApplicationBackgroundOperations.Current;
        if (controller?.BlocksNewWork == true)
        {
            _status.Text = T("JobBusy");
            return;
        }

        var modelId = EffectiveModel(draft.Project, MoveObjectModelKey);
        var model = ImageGenerationCatalog.Get(modelId);
        if (!ImageGenerationCatalog.SupportsEngineSet(model, EngineSetSelection.ActiveId))
        {
            _status.Text = T("ProfileUnavailable");
            return;
        }

        const ProfessionalImageOperation operation = ProfessionalImageOperation.Edit;
        var version = draft.Version;
        var (width, height) = ProfessionalImageExecutor.Fit(modelId, version.Width, version.Height);
        var area = DescribeBounds(draft.Selection, version.Width, version.Height);
        var prompt = "Restore the missing background in image 1. Replace the bright magenta or cyan marked patch " +
            $"at normalized coordinates {area} with a seamless continuation of the surrounding background. " +
            "Continue nearby surfaces, texture, lighting, and perspective through the entire patch. " +
            "Do not recreate the removed subject. Return the complete frame in the original composition.";

        using var audit = ComponentAudit.CaptureOperation();
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        _preparingLaunchButton = _applyObjectPlacement;
        var jobId = Guid.NewGuid().ToString("N");
        _jobId = jobId;
        _status.Text = T("Preparing");
        UpdateCommands();
        try
        {
            var executor = new ProfessionalImageExecutor(_components(), _store);
            var cards = await PrepareImageModelAsync(executor, modelId, operation, attempt.Token);
            if (cards is null) return;
            if (SaveSceneSetupBeforeWork is { } saveScene) await saveScene();

            var name = T("MoveObjectVersion");
            var move = new ProfessionalImageMove(draft.Selection, draft.Target, name,
                _objectSelection?.ModelId, _objectSelection?.ModelRevision, draft.Angle);
            var job = new ProfessionalImageJob(jobId, draft.Project.Id, draft.Project.RootFolder, operation,
                modelId, prompt, width, height, RandomNumberGenerator.GetInt32(int.MaxValue), [], _metadataAuthor(),
                SourceVersionId: version.Id, OriginalPrompt: name, EditorPreset: "MoveObject", ObjectMove: move);
            _status.Text = T("MoveObjectRestoring");
            _preparingLaunchButton = null;
            await executor.RunAsync(job, cards, null, attempt.Token, T("MoveObjectRestoring"));
            if (ShowCompletedEdit(_store.Open(draft.Project.RootFolder, makeCurrent: false), jobId) &&
                IsVisible && OwnerWindow.IsVisible)
                controller?.Acknowledge(jobId);
        }
        catch (OperationCanceledException)
        {
            if (Pending is null) _status.Text = T("Canceled");
        }
        finally
        {
            _preparingLaunchButton = null;
            _attempt = null;
            _jobId = null;
            UpdateCommands();
        }
    }
}
