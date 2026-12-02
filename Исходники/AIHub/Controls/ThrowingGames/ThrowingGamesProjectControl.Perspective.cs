using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private const int PerspectivePreviewSide = 800;
    private ThrowingGamePerspectiveControl? _perspectiveEditor;
    private string? _perspectiveSource;
    private bool _perspectiveHasHorizon;
    private bool _perspectiveBusy;

    private void EnsurePerspectiveEditor()
    {
        var source = CurrentSource ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
        var hasHorizon = _world!.Settings.Perspective == ThrowingGamePerspective.Side;
        if (_perspectiveEditor is not null && SameFile(source, _perspectiveSource) && _perspectiveHasHorizon == hasHorizon) return;

        var original = ThrowingGamePerspectiveRaster.ReadImage(source, PerspectivePreviewSide);
        var editor = new ThrowingGamePerspectiveControl(_localize, original, hasHorizon, _createExpansion is not null);
        var saved = SameFile(source, _savedSource);
        var choices = saved ? ThrowingGameProjects.PerspectiveVariants(_project!)
            : [new ThrowingGamePerspectiveVariant(ThrowingGameProjects.OriginalPerspective, default, false)];
        var active = saved ? ThrowingGameProjects.ActivePerspective(_project!) : ThrowingGameProjects.OriginalPerspective;
        var image = active == ThrowingGameProjects.OriginalPerspective ? original
            : ThrowingGamePerspectiveRaster.ReadImage(CurrentBasis!, PerspectivePreviewSide);
        editor.ShowAccepted(choices, active, image);
        editor.ManualRequested += (tilt, horizon) => _ = ApplyManualPerspectiveAsync(tilt, horizon);
        editor.ModelRequested += tilt => _ = RunPerspectiveModelAsync(tilt);
        editor.CandidateAccepted += result => _ = AcceptModelPerspectiveAsync(result);
        editor.VariantSelected += id => _ = SavePerspectiveChoiceAsync(new(id));
        editor.TiltAcceptanceChanged += UpdateStageNext;
        _perspectiveEditor = editor;
        _perspectiveSource = source;
        _perspectiveHasHorizon = hasHorizon;
    }

    private Task ApplyManualPerspectiveAsync(ThrowingGameTilt tilt, ThrowingGameHorizon? horizon) =>
        RunPerspectiveActionAsync(async token =>
        {
            if (tilt.RequiresAi) throw new InvalidOperationException("ThrowingGames.Perspective.AiRequired");
            await PersistWorldAsync();
            var source = _savedSource ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
            var output = Path.Combine(Path.GetTempPath(), $"lopata-perspective-{Guid.NewGuid():N}.png");
            ShowStatus("ThrowingGames.Perspective.Applying");
            try
            {
                await Task.Run(() => ThrowingGamePerspectiveWork.WriteManual(source, output, tilt, horizon, token), token);
                await SavePerspectiveAsync(new(null, output, tilt, Horizon: horizon));
            }
            finally
            {
                try { File.Delete(output); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Trace.TraceWarning("Temporary perspective image cleanup: {0}.", error.GetType().Name); }
            }
        });

    private Task AcceptModelPerspectiveAsync(ThrowingGamePerspectiveResult result) =>
        result.ProjectId == ProjectId && SameFile(result.SourcePath, CurrentSource)
            ? RunPerspectiveActionAsync(async _ =>
            {
                await SavePerspectiveAsync(new(null, result.Path, result.Tilt, FromAi: true));
                if (result.OperationId is { } id) ApplicationBackgroundOperations.Current?.Acknowledge(id);
            })
            : Task.CompletedTask;

    private Task SavePerspectiveChoiceAsync(ThrowingGamePerspectiveChange change) =>
        RunPerspectiveActionAsync(_ => SavePerspectiveAsync(change));

    private async Task SavePerspectiveAsync(ThrowingGamePerspectiveChange change)
    {
        // Decode before changing the manifest so a bad candidate cannot replace the currently usable background.
        var file = change.ImagePath ?? (change.VariantId == ThrowingGameProjects.OriginalPerspective
            ? CurrentSource : _store!.GetPerspectiveVariantPath(_project!, change.VariantId!))
            ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
        var preview = await Task.Run(() => ThrowingGamePerspectiveRaster.ReadImage(file, PerspectivePreviewSide));
        await PersistWorldAsync(change);
        _perspectiveEditor!.ShowAccepted(ThrowingGameProjects.PerspectiveVariants(_project!),
            ThrowingGameProjects.ActivePerspective(_project!), preview);
        ShowStatus("ThrowingGames.Project.WorldSaved");
    }

    private Task RunPerspectiveModelAsync(ThrowingGameTilt tilt) => RunPerspectiveActionAsync(async token =>
    {
        if (_createExpansion is null) return;
        ShowStatus("ThrowingGames.Layout.Preparing");
        var work = _createExpansion().CreatePerspectiveWork();
        if (!await work.PrepareAsync(false, token))
        {
            ShowStatus("ThrowingGames.Layout.DownloadRequired");
            if (Window.GetWindow(this) is not { } owner || MessageBox.Show(owner, _localize("ThrowingGames.Layout.DownloadQuestion"),
                _localize("ThrowingGames.Perspective.Title"), MessageBoxButton.YesNo, MessageBoxImage.Question)
                != MessageBoxResult.Yes) return;
            ShowStatus("ThrowingGames.Layout.Downloading");
            if (!await work.PrepareAsync(true, token))
            {
                ShowStatus("ThrowingGames.Layout.DownloadRequired");
                return;
            }
        }

        await PersistWorldAsync();
        var original = _savedSource ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
        var editor = _perspectiveEditor!;
        var acceptFrames = true;
        var progress = new Progress<BitmapSource>(bitmap => { if (acceptFrames) editor.ShowModelPreview(bitmap); });
        ShowStatus("ThrowingGames.Perspective.Generating");
        try
        {
            var result = await work.GenerateAsync(_project!.Id, original, tilt, progress, token, _world!.Settings.Perspective);
            acceptFrames = false;
            await ShowPerspectiveCandidateAsync(result);
        }
        finally
        {
            acceptFrames = false;
            editor.ShowModelPreview(null);
        }
    });

    private async Task RunPerspectiveActionAsync(Func<CancellationToken, Task> action)
    {
        if (_perspectiveBusy || _saving || _expanding || _perspectiveEditor is null) return;
        _perspectiveBusy = true;
        SetBusy(true);
        try
        {
            await action(ApplicationBackgroundOperations.ExitToken);
        }
        catch (OperationCanceledException)
        {
            ShowStatus("ThrowingGames.Layout.Canceled");
        }
        catch (Exception error)
        {
            ComponentAuditFailures.Report(error);
            _perspectiveEditor.RestoreVariantSelection();
            Trace.TraceWarning("Throwing game perspective {0}: {1}.", ProjectId, error.GetType().Name);
            ShowStatus(error.Message.StartsWith("Generation.", StringComparison.Ordinal)
                || error.Message.StartsWith("ThrowingGames.Perspective.", StringComparison.Ordinal)
                ? error.Message : "ThrowingGames.Perspective.Failed");
        }
        finally
        {
            _perspectiveBusy = false;
            SetBusy(false);
        }
    }

    internal async Task<bool> ViewPerspectiveAsync(ThrowingGamePerspectiveResult result)
    {
        if (_perspectiveBusy || _saving || _expanding || result.ProjectId != ProjectId
            || !SameFile(result.SourcePath, CurrentSource) || !OpenStage(WorldStage.Perspective) || _perspectiveEditor is null) return false;
        var shown = false;
        await RunPerspectiveActionAsync(async _ =>
        {
            await ShowPerspectiveCandidateAsync(result);
            shown = true;
        });
        return shown;
    }

    private async Task ShowPerspectiveCandidateAsync(ThrowingGamePerspectiveResult result)
    {
        var image = await Task.Run(() => ThrowingGamePerspectiveRaster.ReadImage(result.Path, PerspectivePreviewSide));
        _perspectiveEditor!.ShowCandidate(result, image);
        ShowStatus("ThrowingGames.Perspective.Ready");
    }
}
