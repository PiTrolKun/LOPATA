using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using AIHub.Controls.ProfessionalImages;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls;

public sealed partial class ScenarioNavigationControl
{
    private ProfessionalImagePreparationControl? _throwingGamesPreparation;
    private ThrowingGameProjects? _throwingGamesProjects;
    private Func<string?>? _throwingGamesAuthor;
    private Action? _throwingGamesHome;
    private Func<ThrowingGameExpansion>? _createThrowingGameExpansion;
    private Func<VisualComponents>? _createThrowingGameRefinementComponents;

    internal bool HasThrowingGamesNavigation => Content is ThrowingGamesStartControl or ThrowingGamesProjectControl;

    private bool IsThrowingGamesPreparation =>
        _throwingGamesPreparation is not null && ReferenceEquals(Content, _throwingGamesPreparation);

    internal bool IsThrowingGames => IsThrowingGamesPreparation || HasThrowingGamesNavigation;

    internal void ShowThrowingGamesPreparation(Action navigateHome, Func<string?> getAuthor,
        ThrowingGameProjects? projects = null, Func<ThrowingGameExpansion>? createExpansion = null,
        Func<VisualComponents>? createRefinementComponents = null,
        IEnumerable<ProfessionalImagePreparationItem>? requirements = null)
    {
        if (IsThrowingGames) return;
        _throwingGamesHome = navigateHome;
        _throwingGamesAuthor = getAuthor;
        _throwingGamesProjects = projects ?? new ThrowingGameProjects();
        _createThrowingGameExpansion = createExpansion;
        _createThrowingGameRefinementComponents = createRefinementComponents;

        var page = new ProfessionalImagePreparationControl(_localize, requirements ?? [],
            presentation: new("ThrowingGames.Preparation", "ThrowingGames.Preparation.Title",
                "ThrowingGames.Preparation.Hint", "ThrowingGames.Preparation.Continue", Optional: true));
        page.ContinueRequested += () =>
        {
            if (!ReferenceEquals(Content, page)) return;
            page.Cancel();
            _throwingGamesPreparation = null;
            ShowThrowingGamesStart();
        };
        _throwingGamesPreparation = page;
        SelectedDirectionId = ScenarioNavigationCatalog.Creation;
        Content = page;
        StateChanged?.Invoke();
    }

    private void ShowThrowingGamesStart(bool? canContinue = null)
    {
        var page = new ThrowingGamesStartControl(_localize, CreateThrowingGameProject, ListThrowingGameProjects,
            () => GoBack(), NavigateThrowingGamesHome, canContinue: false, PlayThrowingGameExample, OpenThrowingGameExample);
        Content = page;
        StateChanged?.Invoke();
        page.CanContinue = canContinue ?? ReadThrowingGameProjects().Count > 0;
    }

    private void ListThrowingGameProjects()
    {
        var projects = ReadThrowingGameProjects();
        if (projects.Count == 0)
        {
            if (Content is ThrowingGamesStartControl page) page.CanContinue = false;
            else ShowThrowingGamesStart(canContinue: false);
            return;
        }
        Content = new ThrowingGamesProjectControl(_localize, () => GoBack(), NavigateThrowingGamesHome,
            projects: projects, openProject: OpenThrowingGameProject);
        StateChanged?.Invoke();
    }

    private IReadOnlyList<ThrowingGameProject> ReadThrowingGameProjects()
    {
        try
        {
            return _throwingGamesProjects!.List();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            ShowThrowingGameProjectError("ThrowingGames.Project.ReadFailed", error);
            return [];
        }
    }

    private void CreateThrowingGameProject(string? title)
    {
        try
        {
            var project = _throwingGamesProjects!.Create(title, _throwingGamesAuthor?.Invoke());
            ShowThrowingGameProject(project);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            ShowThrowingGameProjectError("ThrowingGames.Project.CreateFailed", error);
        }
    }

    private void OpenThrowingGameProject(string id)
    {
        try
        {
            ShowThrowingGameProject(_throwingGamesProjects!.Load(id));
            if (Content is ThrowingGamesProjectControl editor) _ = editor.RestoreEditorStepAsync();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            ShowThrowingGameProjectError("ThrowingGames.Project.ReadFailed", error);
            ListThrowingGameProjects();
        }
    }

    private void ShowThrowingGameProject(ThrowingGameProject project)
    {
        var editor = new ThrowingGamesProjectControl(_localize, () => GoBack(), NavigateThrowingGamesHome,
            project, _throwingGamesProjects!, createExpansion: _createThrowingGameExpansion, metadataAuthor: _throwingGamesAuthor,
            createRefinementComponents: _createThrowingGameRefinementComponents);
        editor.ExampleReset += async restored =>
        {
            if (!ReferenceEquals(Content, editor)) return;
            ShowThrowingGameProject(restored);
            if (Content is ThrowingGamesProjectControl reset) await reset.RestoreEditorStepAsync();
        };
        Content = editor;
        StateChanged?.Invoke();
    }

    internal async Task<bool> TryShowThrowingGameExpansionAsync(ThrowingGameExpansionResult result) =>
        OpenThrowingGameResultProject(result.ProjectId) is { } page && await page.ViewExpansionAsync(result);

    internal async Task<bool> TryShowThrowingGamePerspectiveAsync(ThrowingGamePerspectiveResult result) =>
        OpenThrowingGameResultProject(result.ProjectId) is { } page && await page.ViewPerspectiveAsync(result);

    internal async Task<bool> TryShowThrowingGameTerrainAsync(ThrowingGameTerrainResult result) =>
        OpenThrowingGameResultProject(result.ProjectId) is { } page && await page.ViewTerrainAsync(result);

    internal async Task<bool> TryShowThrowingGameSideRepairAsync(string projectId, ThrowingGameSideRepairResult result) =>
        OpenThrowingGameResultProject(projectId) is { } page && await page.ViewSideRepairAsync(result);

    internal bool TryShowProjectileTextures(string projectId, ThrowingGameProjectileTextures files) =>
        OpenThrowingGameResultProject(projectId)?.ViewProjectileTextures(files) == true;

    internal bool TryShowRoundTargetImage(string projectId, string path) =>
        OpenThrowingGameResultProject(projectId)?.ViewRoundTargetImage(path) == true;

    internal bool TryShowPartTexture(string projectId, string path) =>
        OpenThrowingGameResultProject(projectId)?.ViewPartTexture(path) == true;

    internal async Task<bool> TryShowThrowingGameRefinementAsync(string projectId, string editorFolder, string operationId, bool selection) =>
        OpenThrowingGameResultProject(projectId) is { } page && await page.ViewSceneRefinementResultAsync(editorFolder, operationId, selection);

    private ThrowingGamesProjectControl? OpenThrowingGameResultProject(string projectId)
    {
        if (_throwingGamesProjects is null) return null;
        if (Content is ThrowingGamesProjectControl { ProjectId: { } active } && active != projectId)
            return null;
        if (Content is not ThrowingGamesProjectControl { ProjectId: not null })
        {
            var project = _throwingGamesProjects.Load(projectId);
            _throwingGamesPreparation?.Cancel();
            _throwingGamesPreparation = null;
            ShowThrowingGameProject(project);
        }
        return (ThrowingGamesProjectControl)Content;
    }

    private void ShowThrowingGameProjectError(string key, Exception error)
    {
        Trace.TraceWarning("Throwing game projects: {0} ({1}).", key, error.GetType().Name);
        var message = _localize(key);
        var title = _localize("ThrowingGames.Start.Title");
        if (Window.GetWindow(this) is { } owner)
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void NavigateThrowingGamesHome()
    {
        var navigateHome = _throwingGamesHome;
        ShowHome();
        navigateHome?.Invoke();
    }

    private bool GoBackFromThrowingGames()
    {
        if (Content is ThrowingGamesProjectControl project)
        {
            if (!project.TryHandleBack()) ShowThrowingGamesStart();
            return true;
        }
        if (!IsThrowingGames) return false;
        LeaveThrowingGames();
        if (!ReturnFromScenario()) Render();
        return true;
    }

    private void LeaveThrowingGames()
    {
        var isActive = IsThrowingGames;
        _throwingGamesPreparation?.Cancel();
        _throwingGamesPreparation = null;
        _throwingGamesProjects = null;
        _createThrowingGameExpansion = null;
        _createThrowingGameRefinementComponents = null;
        _throwingGamesAuthor = null;
        _throwingGamesHome = null;
        if (isActive) Content = null;
    }

    private bool RenderThrowingGames()
    {
        if (IsThrowingGamesPreparation)
            _throwingGamesPreparation!.Configure(_localize);
        else if (Content is ThrowingGamesStartControl start)
            start.Configure(_localize);
        else if (Content is ThrowingGamesProjectControl project)
            project.Configure(_localize);
        else
            return false;

        StateChanged?.Invoke();
        return true;
    }
}
