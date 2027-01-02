using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VisualScenario;

namespace AIHub.Controls.CharacterCards;

internal sealed partial class CharacterCardsControl
{
    internal const string WarmupKind = "character-cards.warmup";
    private sealed record WarmupRequest(bool Draw, string? ProjectId);

    private bool? _warmMode;
    private bool _warmReady;
    private CancellationTokenSource? _warmAttempt;
    private Task _retiring = Task.CompletedTask;
    private BackgroundOperationState? ActiveWarmup => ApplicationBackgroundOperations.Current?.PendingOperations
        .FirstOrDefault(state => state.Kind == WarmupKind && state.Phase == BackgroundOperationPhase.Running);

    // Reconcile on mode, visibility and background-controller changes. Typing never starts another load.
    private void SyncWardrobeWarmup()
    {
        if (_refreshing || _busy || ApplicationBackgroundOperations.ExitToken.IsCancellationRequested) return;
        if (!IsVisible || !IsLoaded || !InWardrobe || _project?.ShapeOrigin is not null)
        {
            if (IsLoaded && !InWardrobe && _warmMode is null && _warmAttempt is null) return;
            if (IsVisible || !ApplicationBackgroundOperations.PreserveHiddenWork) StopWardrobeWarmup();
            return;
        }
        var draw = _draw.IsChecked == true;
        if (_warmMode == draw) return;
        if (_warmAttempt is not null)
        {
            _warmMode = null;
            _warmAttempt.Cancel();
            return;
        }
        if (Pending is not null || ApplicationBackgroundOperations.Current is not { BlocksNewWork: false }) return;
        Guard(() => WarmWardrobeAsync(draw));
    }

    private void StopWardrobeWarmup()
    {
        if (_busy || ApplicationBackgroundOperations.PreserveHiddenWork) return;
        if (_warmAttempt is not null)
        {
            _warmMode = null;
            _warmAttempt.Cancel();
            return;
        }
        _warmMode = null;
        if (_engine is not null) Guard(async () => await (_retiring = ReleaseAsync()));
    }

    internal async Task RestoreWarmupAsync(BackgroundOperationState state, CancellationToken token)
    {
        var request = state.Input.Deserialize<WarmupRequest>() ?? throw new InvalidOperationException("Generation.WarmFailed");
        if (state.Kind != WarmupKind || _busy || _warmAttempt is not null || request.ProjectId != state.Project)
            throw new InvalidOperationException("Cards.CannotOpen");
        if (request.ProjectId is { } id && !ShowResult(id)) throw new InvalidOperationException("Cards.CannotOpen");
        _wardrobeTab.IsChecked = true;
        _draw.IsChecked = request.Draw;
        _discuss.IsChecked = !request.Draw;
        try { await WarmWardrobeAsync(request.Draw, state, token); }
        finally { UpdateCommands(); }
    }

    private async Task WarmWardrobeAsync(bool draw, BackgroundOperationState? saved = null, CancellationToken token = default)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token, ApplicationBackgroundOperations.ExitToken);
        _warmAttempt = cancel;
        _warmMode = draw;
        _warmReady = false;
        var title = T(draw ? "WarmDraw" : "WarmDiscuss");
        try
        {
            if (saved is null) await Task.Delay(200, cancel.Token);
            await _retiring;
            cancel.Token.ThrowIfCancellationRequested();
            if (saved is null && ApplicationBackgroundOperations.Current?.BlocksNewWork == true)
            {
                _warmMode = null;
                return;
            }
            _status.Text = title;
            var engine = await GetEngineAsync();
            engine.ForceCpu = VisualAdvisor.RequiresCpuRecovery(saved?.Detail);
            engine.Standalone = ImageGenerationResident.RequiresStandalone(saved?.Detail);
            var input = new WarmupRequest(draw, CurrentProject);
            saved ??= new() { Kind = WarmupKind, Title = title, Project = CurrentProject,
                Input = JsonSerializer.SerializeToElement(input) };
            _warmReady = await ApplicationBackgroundOperations.RunAsync(WarmupKind, title, saved.Project, input,
                attempt => engine.WarmAsync(draw, attempt), cancel.Token, saved,
                releaseModels: engine.RetireAsync, notifyOnCompletion: false);
            if (_status.Text == title) Status(_warmReady ? draw ? "DrawReady" : "DiscussReady" : "WarmUnavailable");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            if (_status.Text == title) Status("Cancelled");
            if ((!InWardrobe || !IsVisible || !IsLoaded) && !ApplicationBackgroundOperations.PreserveHiddenWork)
            {
                _warmMode = null;
                await (_retiring = ReleaseAsync());
            }
        }
        finally
        {
            _warmAttempt = null;
        }
    }
}
