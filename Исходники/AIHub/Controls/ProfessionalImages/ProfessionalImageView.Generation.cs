using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using AIHub.Controls.VideoEditor;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Lopata.Updates;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private BackgroundOperationController? _background;
    private string? _observedOperation;
    private Button? _preparingLaunchButton;

    private BackgroundOperationState? Pending => ApplicationBackgroundOperations.Current?.PendingOperations
        .FirstOrDefault(state => state.Kind is ProfessionalImageExecutor.BackgroundKind or ProfessionalObjectWork.Kind or ProfessionalImageTextWork.Kind && _project is not null &&
            string.Equals(state.Project, _project.RootFolder, StringComparison.OrdinalIgnoreCase));

    private void SubscribeBackground(bool subscribe)
    {
        if (_background is not null) _background.Changed -= BackgroundChanged;
        _background = subscribe ? ApplicationBackgroundOperations.Current : null;
        if (_background is not null) _background.Changed += BackgroundChanged;
        if (subscribe) RefreshBackground();
    }

    private void BackgroundChanged() => _ = Dispatcher.InvokeAsync(() => Safe(RefreshBackground));

    internal static string? ActiveLaunchAction(BackgroundOperationState? pending)
    {
        if (pending is { Kind: ProfessionalImageTextWork.Kind, Phase: BackgroundOperationPhase.Running }) return "Text";
        if (pending is not { Kind: ProfessionalImageExecutor.BackgroundKind, Phase: BackgroundOperationPhase.Running } ||
            pending.Input.ValueKind != JsonValueKind.Object ||
            !pending.Input.TryGetProperty(nameof(ProfessionalImageJob.Operation), out var operation) ||
            operation.ValueKind != JsonValueKind.Number || !operation.TryGetInt32(out int value))
            return null;

        return (ProfessionalImageOperation)value switch
        {
            ProfessionalImageOperation.Generate => "Generate",
            ProfessionalImageOperation.Edit when pending.Input.TryGetProperty(nameof(ProfessionalImageJob.ObjectMove), out var move) &&
                move.ValueKind == JsonValueKind.Object => "ApplyObjectPlacement",
            ProfessionalImageOperation.Edit => "Edit",
            _ => null
        };
    }

    private Button? ActiveLaunchButton(BackgroundOperationState? pending)
    {
        if (!IsLoaded || _attempt?.IsCancellationRequested == true) return null;
        if (pending is null) return _preparingLaunchButton;
        return ActiveLaunchAction(pending) switch
        {
            "Generate" or "Edit" => _toolAction,
            "Text" => _textTool,
            "ApplyObjectPlacement" => _applyObjectPlacement,
            _ => null
        };
    }

    private void RefreshBackground()
    {
        if (Pending is { } pending)
        {
            _observedOperation = pending.Id;
            if (pending.Phase == BackgroundOperationPhase.Paused)
                _status.Text = pending.Detail is { } detail ? _localize(detail) : T("Paused");
            else if (pending.Phase == BackgroundOperationPhase.Running)
                _status.Text = T(pending.Kind == ProfessionalObjectWork.Kind ? "SelectingObject" :
                    pending.Kind == ProfessionalImageTextWork.Kind ? "TextRunning" :
                    ActiveLaunchAction(pending) == "ApplyObjectPlacement" ? "MoveObjectRestoring" : "Running");
            else if (pending.Detail is not null)
                _status.Text = _localize(pending.Detail);
        }
        else if (_attempt is null && _observedOperation is { } id && _project is { } project)
        {
            _observedOperation = null;
            var result = _background?.State is { } state && state.Id == id
                ? state : _background?.LoadResult(id);
            if (result?.Phase == BackgroundOperationPhase.Failed && result.Detail is { } error)
                _status.Text = _localize(error);
            else if (result?.Phase == BackgroundOperationPhase.Completed)
            {
                if (result.Kind == ProfessionalObjectWork.Kind)
                {
                    if (new ProfessionalObjectWork(_store).OpenResult(project.RootFolder, id) is { } selection)
                        ShowObjectResult(selection);
                }
                else ShowCompletedEdit(_store.Open(project.RootFolder, makeCurrent: false), id);
            }
        }
        UpdateCommands();
    }

    private void Start(ProfessionalImageOperation operation) => RunUiAsync(() => RunAsync(operation));

    private async Task RunAsync(ProfessionalImageOperation operation)
    {
        if (_project is not { } project || _attempt is not null || Pending is not null) return;
        var source = operation == ProfessionalImageOperation.Edit ? project.CurrentVersion : null;
        if (operation == ProfessionalImageOperation.Edit && (source is null || !AllowsCanvasExpansion) ||
            operation != ToolOperation || !ToolUsesModel) return;
        var task = SelectedTask.Kind;
        var fitSceneObjectToArea = _sceneRefinement && task == EditTask.PlaceOverlay;
        var withoutBackground = task == EditTask.PlaceOverlay ||
            (task is EditTask.Create or EditTask.Manual && _withoutBackground.IsChecked == true);
        if (TaskSelectionIssue(task) is { } issue)
        {
            _status.Text = T(issue);
            return;
        }
        var prompt = _prompt.Text.Trim();
        if (prompt.Length == 0)
        {
            _status.Text = T("NoPrompt");
            return;
        }
        if (task == EditTask.Replace && prompt.Contains(T("TaskReplacePlaceholder"), StringComparison.Ordinal))
        {
            _status.Text = T("TaskNeedReplacement");
            return;
        }
        var extendSelection = source is not null && IsExpansionSelection && task is EditTask.Manual or EditTask.Expand;
        var useSelectedArea = source is not null && (extendSelection ||
            task == EditTask.Manual && CanMarkPixels ||
            task is EditTask.PlaceOverlay or EditTask.Fill or EditTask.Remove or EditTask.Replace or EditTask.Retouch);
        if (useSelectedArea && _region is null)
        {
            _status.Text = T("NeedProtectedRegion");
            return;
        }
        var controller = ApplicationBackgroundOperations.Current;
        if (controller?.BlocksNewWork == true)
        {
            _status.Text = T("JobBusy");
            return;
        }
        var modelId = EffectiveModel(project, operation);
        var model = ImageGenerationCatalog.Get(modelId);
        if (withoutBackground && !ProfessionalImageExecutor.SupportsTransparency(modelId))
        {
            _status.Text = T("IdeogramOpaque");
            return;
        }
        if (!ImageGenerationCatalog.SupportsEngineSet(model, EngineSetSelection.ActiveId))
        {
            _status.Text = T("ProfileUnavailable");
            return;
        }
        int targetWidth = source?.Width ?? 0, targetHeight = source?.Height ?? 0;
        var ideogram = IdeogramSession.Supports(modelId);
        if (source is null && (!TryParseSize(_width.Text, model.MaximumSide, out targetWidth) ||
            !TryParseSize(_height.Text, model.MaximumSide, out targetHeight) ||
            ideogram && !IdeogramSizes.Valid(targetWidth, targetHeight)))
        {
            _status.Text = ideogram ? _localize("Generation.Ideogram.Limits") : string.Format(T("SizeError"), model.MaximumSide);
            return;
        }
        var restriction = useSelectedArea ? _region : null;
        var expansionArea = task == EditTask.FullBody && source is not null
            ? FullBodyFrame(source, model.MaximumSide)
            : extendSelection ? restriction : null;
        ProfessionalImageExpansion? expansion = null;
        if (source is not null && expansionArea is { } outsideArea)
        {
            try { expansion = ProfessionalImageExpansion.FromSelection(source.Width, source.Height, outsideArea); }
            catch (InvalidDataException)
            {
                _status.Text = T("ExpansionInvalid");
                return;
            }
            if (expansion is null) return;
            targetWidth = expansion.Width;
            targetHeight = expansion.Height;
            if (targetWidth > model.MaximumSide || targetHeight > model.MaximumSide)
            {
                _status.Text = string.Format(T("ExpansionTooLarge"), targetWidth, targetHeight, model.MaximumSide);
                return;
            }
            restriction = expansion.Place(outsideArea);
        }
        var appearance = source is null || fitSceneObjectToArea ? null : ActiveAppearance(project, source);
        var limit = VisualComponents.ImageLimit(modelId);
        int referenceCount = project.References.Count + (source is null || fitSceneObjectToArea ? 0 : 1) + (appearance is null ? 0 : 1);
        if (referenceCount > limit)
        {
            _status.Text = ideogram ? T("IdeogramReferences") : string.Format(_localize("Visual.ImageLimit"), limit);
            return;
        }
        var (width, height) = fitSceneObjectToArea && restriction is { } objectArea
            ? ProfessionalImageExecutor.Fit(modelId, objectArea.Width, objectArea.Height,
                Math.Clamp(Math.Max(objectArea.Width, objectArea.Height), 512, 1024))
            : ProfessionalImageExecutor.Fit(modelId, targetWidth, targetHeight);
        var subject = task == EditTask.Background ? _region : null;
        LayerMask? background = null;
        if (source is not null && subject is not null)
        {
            background = _store.ReadMask(project, subject, source.Width, source.Height).Invert();
            if (!background.Any)
            {
                _status.Text = T("TaskNoBackground");
                return;
            }
        }
        var allowPinnedSelection = expansion is null && _permitPinnedEdit.Visibility == Visibility.Visible &&
            _permitPinnedEdit.IsChecked == true;
        var basisAtSubmission = project.CurrentVersionId;
        if (source is not null && background is not null)
            restriction = _store.SaveMask(project, source.Width, source.Height, background);

        using var audit = ComponentAudit.CaptureOperation();
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        _preparingLaunchButton = _toolAction;
        _jobId = Guid.NewGuid().ToString("N");
        _status.Text = T("Preparing");
        UpdateCommands();
        try
        {
            var executor = new ProfessionalImageExecutor(_components(), _store);
            List<string> references = [];
            List<string> roles = [];
            List<ProfessionalImageObjectOrigin?> origins = [];
            var instructions = prompt;
            if (fitSceneObjectToArea)
                instructions += "\nCreate only the requested object, centered and fully visible. Keep its entire silhouette inside the image with a little transparent space around it. Use a transparent background with no scene, floor or other objects.";
            else if (source is not null)
            {
                if (task == EditTask.FullBody)
                    instructions += "\nUse image 1 as the identity and appearance reference. Recompose the whole image with the camera farther back. Keep recognizable facial features while changing the scale and framing so the complete person and both feet fit with natural proportions.";
                else if (task == EditTask.Background)
                    instructions += "\nReplace only the background. Keep the selected foreground subject in the same position with its original scale, silhouette and pose.";
                else if (restriction is { } area)
                {
                    instructions += $"\nEdit only this area in image 1 (normalized coordinates): {DescribeBounds(area, targetWidth, targetHeight)}.";
                    if (expansion is { } canvas)
                    {
                        var original = canvas.Place(new(0, 0, source.Width, source.Height));
                        instructions += $" Source content in image 1 occupies {DescribeBounds(original, targetWidth, targetHeight)}. Continue the scene into the selected new canvas area and replace the neutral placeholder there. Keep the subject scale, position and perspective of the original. Return the entire extended frame.";
                    }
                    else if (!withoutBackground)
                        instructions += " Preserve the viewpoint, image framing and surrounding content.";
                }
                if (withoutBackground)
                    instructions += "\nUse image 1 as the placement reference. Return only the requested foreground content as a separate overlay. Leave the rest of the canvas transparent.";
                if (appearance is not null)
                {
                    references.Add(AppearanceInput(project, appearance));
                    roles.Add("appearance");
                    origins.Add(null);
                    instructions += "\nUse image 2 only as the appearance reference. Preserve these details: " + appearance.Description;
                }
            }
            foreach (var reference in project.References)
            {
                references.Add(_store.GetAssetPath(project, reference));
                roles.Add(reference.Role);
                origins.Add(reference.ObjectOrigin);
                var imageNumber = references.Count + (source is null || fitSceneObjectToArea ? 0 : 1);
                instructions += reference.Role == "staging"
                    ? FormattableString.Invariant($"\nImage {imageNumber} guides pose, proportions and camera angle. Treat it as a rough staging guide. Preserve the subject's identity and clothing from the assigned appearance or source. Do not copy mannequin surfaces or redraw the guide itself.")
                    : FormattableString.Invariant($"\nImage {imageNumber} is an object reference for the requested content.");
            }
            var hasReferences = references.Count > 0;
            var renderOperation = fitSceneObjectToArea ? ProfessionalImageOperation.Generate : operation;
            var cards = await PrepareImageModelAsync(executor, modelId, renderOperation, attempt.Token, hasReferences);
            if (cards is null) return;
            if (SaveSceneSetupBeforeWork is { } saveScene) await saveScene();
            var job = new ProfessionalImageJob(_jobId, project.Id, project.RootFolder, operation, modelId, instructions,
                width, height, RandomNumberGenerator.GetInt32(int.MaxValue), references.ToArray(), _metadataAuthor(),
                SourceVersionId: source?.Id, Restriction: restriction, OriginalPrompt: prompt, ReferenceRoles: roles.ToArray(),
                ReferenceOrigins: origins.ToArray(), Expansion: expansion,
                EditorPreset: task is EditTask.Manual or EditTask.Create ? null : task.ToString(),
                WithoutBackground: withoutBackground, AllowPinnedSelection: allowPinnedSelection,
                ApplyOnCompletion: !_sceneRefinement, BasisAtSubmissionId: basisAtSubmission,
                FitSceneObjectToArea: fitSceneObjectToArea);
            _status.Text = T("Running") + " " + ModelName(modelId);
            _preparingLaunchButton = null;
            await executor.RunAsync(job, cards, null, attempt.Token, T("Title"));
            if (ShowCompletedEdit(_store.Open(project.RootFolder, makeCurrent: false), job.Id) && IsVisible && OwnerWindow.IsVisible)
                controller?.Acknowledge(job.Id);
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

    private async Task<IReadOnlyList<ManagedModelArtifactCard>?> PrepareImageModelAsync(ProfessionalImageExecutor executor,
        string modelId, ProfessionalImageOperation operation, CancellationToken token, bool hasReferences = false)
    {
        var cards = await executor.PrepareAsync(modelId, operation, false, null, token, hasReferences);
        if (cards is not null) return cards;
        var window = new VideoPreparationWindow(OwnerWindow, _localize, ModelName(modelId),
            async (download, progress, attemptToken) =>
                (cards = await executor.PrepareAsync(modelId, operation, download, progress, attemptToken, hasReferences)) is not null,
            token);
        if (BackgroundUserDecision.ShowDialog(window, OwnerWindow, token) == true && cards is not null) return cards;
        _status.Text = T("NeedModel");
        return null;
    }

    private static bool TryParseSize(string value, int maximum, out int size) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out size) && size >= MinimumCanvasSide && size <= maximum;

    private static string DescribeBounds(ProfessionalImageRegion region, int width, int height) =>
        FormattableString.Invariant($"{region.X / (double)width:F4}, {region.Y / (double)height:F4} to {(region.X + region.Width) / (double)width:F4}, {(region.Y + region.Height) / (double)height:F4}");

    private bool ShowCompletedEdit(ProfessionalImageProject project, string id)
    {
        if (ProfessionalImageStore.TextJobResult(project, id) is { } text)
        {
            _project = project;
            _store.ClearTextDraft(project, id);
            _failedText = _store.LoadTextDraft(project);
            _candidate = null;
            _viewVersion = text.Id == project.CurrentVersionId ? null : text;
            _observedOperation = null;
            ClearSelection();
            if (CreatingTool && project.CurrentVersion is not null) SelectCanvasTool(EditTask.Manual);
            Refresh();
            _status.Text = T("TextAdded");
            return true;
        }
        var candidate = project.Candidates.FirstOrDefault(item => item.Id == id);
        var applied = project.Versions.LastOrDefault(version => version.CandidateId == id ||
            version.Id == id && version.Provenance?.Operation == "move-object");
        if (candidate is null && applied is null) return false;
        RememberBasisSelection();
        _project = project;
        _candidate = applied is null ? candidate : null;
        _viewVersion = applied?.Id == project.CurrentVersionId ? null : applied;
        ClearSelection();
        _observedOperation = null;
        _status.Text = T(applied is null ? "CandidateReady" : candidate is null ? "MoveObjectApplied" : "ResultApplied");
        if (applied is not null && CreatingTool && project.CurrentVersion is not null)
            SelectCanvasTool(EditTask.Manual);
        Refresh();
        return true;
    }

    private string AppearanceInput(ProfessionalImageProject project, ProfessionalImageAppearance appearance)
    {
        var version = project.Versions.Single(item => item.Id == appearance.VersionId);
        var region = appearance.Region;
        var folder = Path.Combine(project.RootFolder, "anchors");
        SafeUpdatePath.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FormattableString.Invariant($"{version.Id}-{region.X}-{region.Y}-{region.Width}-{region.Height}.png"));
        SafeUpdatePath.RejectLinks(path);
        if (File.Exists(path)) return path;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var crop = new CroppedBitmap(_store.GetBitmap(project, version), new Int32Rect(region.X, region.Y, region.Width, region.Height));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(crop));
            using (var stream = File.Create(temporary)) encoder.Save(stream);
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
        return path;
    }

    private ProfessionalImageAppearance? ActiveAppearance(ProfessionalImageProject project, ProfessionalImageVersion version) =>
        project.Appearance is { } anchor && _store.GetLineage(project, version).Any(step => step.Id == anchor.VersionId)
            ? anchor : null;

    private async void RunUiAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            ComponentAuditFailures.Report(error);
            _status.Text = _localize(error.Message);
        }
        finally { UpdateCommands(); }
    }

    private void PauseJob() => RunUiAsync(async () =>
    {
        if (Pending is { } pending && _background is not null)
            await _background.PauseAsync(pending.Id);
    });

    private void ResumeJob() => RunUiAsync(async () =>
    {
        if (Pending is { } pending && _background is not null)
        {
            await _background.ResumeAsync(pending.Id, ApplicationBackgroundOperations.ExitToken);
            RefreshBackground();
        }
    });

    private void StopJob()
    {
        if (_attempt is not null) _attempt.Cancel();
        else if (Pending is { } pending) _background?.DiscardPending(pending.Id);
        _status.Text = T("Canceled");
        UpdateCommands();
    }
}
