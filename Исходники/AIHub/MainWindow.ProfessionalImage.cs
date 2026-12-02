using AIHub.Controls.ProfessionalImages;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VisualScenario;

namespace AIHub;

public partial class MainWindow
{
    private VisualComponents ProfessionalImageComponents() =>
        new(_storageSettings, _appSettings.ModelDownloads.MaximumParallelConnections);

    private void OpenProfessionalImagePreparation() =>
        ScenarioNavigationPage.ShowProfessionalImagePreparation(() => _userProfile.DisplayName, ProfessionalImageComponents,
            ProfessionalImagePreparation.Items(_storageSettings, _appSettings.ModelDownloads.MaximumParallelConnections,
                new DelegateModelUsageGuard(id => _managedModelOperationActive || _backgroundOperations?.IsRunning == true
                    || IsManagedModelActive(id))));

    private void RegisterProfessionalImageBackgroundOperation()
    {
        _backgroundOperations!.Register(ProfessionalImageExecutor.BackgroundKind, (state, token) =>
        {
            var executor = new ProfessionalImageExecutor(ProfessionalImageComponents(), ProfessionalImageView.CreateStore());
            return executor.RestoreAsync(state, token);
        });
        _backgroundOperations.Register(ProfessionalObjectWork.Kind, (state, token) =>
            new ProfessionalObjectWork(ProfessionalImageView.CreateStore()).RestoreAsync(state, token));
        _backgroundOperations.Register(ProfessionalImageTextWork.Kind, (state, token) =>
            new ProfessionalImageTextWork(ProfessionalImageView.CreateStore()).RunAsync(state, token));
    }

    private async Task OpenProfessionalImageBackgroundResultAsync(BackgroundOperationNotice notice)
    {
        if (notice.Project is not { } projectPath) return;
        var throwingGames = new ThrowingGameProjects();
        if (throwingGames.IsSceneRefinementFolder(projectPath))
        {
            if (throwingGames.FindSceneRefinementOwner(projectPath) is not { } game) return;
            RestoreFromTray();
            ShowBackgroundScenarioPage(WorkStartPage);
            ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
            if (await ScenarioNavigationPage.TryShowThrowingGameRefinementAsync(game.Id, projectPath, notice.Id,
                selection: notice.Kind == ProfessionalObjectWork.Kind))
                _backgroundOperations!.Acknowledge(notice.Id);
            return;
        }

        RestoreFromTray();
        ShowBackgroundScenarioPage(WorkStartPage);
        ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ProfessionalImage, prepareShorts: false,
            openProfessionalImageResult: () =>
                ScenarioNavigationPage.ShowProfessionalImage(() => _userProfile.DisplayName, ProfessionalImageComponents));
        if (!ScenarioNavigationPage.IsProfessionalImage) return;
        var workspace = ScenarioNavigationPage.ProfessionalImageWorkspace!;
        if (notice.Kind == ProfessionalObjectWork.Kind ? workspace.OpenBackgroundSelection(projectPath, notice.Id)
            : workspace.OpenBackgroundResult(projectPath, notice.Id))
            _backgroundOperations!.Acknowledge(notice.Id);
    }
}
