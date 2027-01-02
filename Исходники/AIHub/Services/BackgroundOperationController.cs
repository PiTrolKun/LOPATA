using System.Diagnostics;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>One logical operation; adapters own its checkpoints, replay and model retirement.</summary>
internal sealed partial class BackgroundOperationExecution(BackgroundOperationStore store)
{
    private readonly object _gate = new();
    private readonly BackgroundOperationStore _store = store;
    private readonly AsyncLocal<CancellationTokenSource?> _scope = new();
    // Delayed continuations inherit their own attempt's lifetime, even after a manual
    // resume creates a new attempt with the same durable job ID.
    private static readonly AsyncLocal<CancellationToken> CurrentAttempt = new();
    internal static void CheckAttempt() => CurrentAttempt.Value.ThrowIfCancellationRequested();
    private readonly Dictionary<string, Func<BackgroundOperationState, CancellationToken, Task>> _restorers = [];
    private CancellationTokenSource? _attempt;
    private CancellationTokenSource? _runCancellation;
    private bool _emergencyStopRequested;
    private TaskCompletionSource? _paused, _resume;
    private bool _pauseRequested, _running;
    private bool _auxiliaryRunning;
    private bool _loadFailed;
    private TaskCompletionSource _idle = CompletedSource();
    private BackgroundOperationState? _state;
    private readonly Stopwatch _elapsed = new();
    private double _previousElapsed;
    internal BackgroundOperationState? HistoryState
    {
        get { lock (_gate) return _state is { } state && _running && !IsFinal(state.Phase)
            ? state with { ElapsedSeconds = Elapsed } : _state; }
    }
    public BackgroundOperationState? State { get { lock (_gate) return _state; } }
    public bool IsRunning { get { lock (_gate) return _running || _auxiliaryRunning; } }
    internal bool IsInOperationScope { get { lock (_gate) return _running && _scope.Value is not null && _scope.Value == _runCancellation; } }
    public bool HasPending { get { lock (_gate) return _state is not null && !IsFinal(_state.Phase); } }
    private (DateTimeOffset At, string? Id) _islandFailure;
    internal (DateTimeOffset At, string? Id) IslandFailure { get { lock (_gate) return _islandFailure; } }
    public bool CanRestore { get { lock (_gate) return _state is not null && _restorers.ContainsKey(_state.Kind); } }
    public event Action? Changed;
    public event Action<BackgroundOperationNotice>? Completed;
    public BackgroundOperationState? LoadResult(string id) => _store.LoadResult(id);
    private static TaskCompletionSource CompletedSource()
    { var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); source.SetResult(); return source; }
    public Task WaitForIdleAsync() { lock (_gate) return _idle.Task; }

    /// <summary>Non-durable auxiliary windows still share the application model exclusion gate.</summary>
    public IDisposable BeginAuxiliary()
    {
        lock (_gate)
        {
            if (_running || _auxiliaryRunning || _loadFailed || _state is not null && !IsFinal(_state.Phase))
                throw new InvalidOperationException("Music.Poetry.OtherOperation");
            _auxiliaryRunning = true; _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        NotifyChanged(); return new AuxiliaryLease(this);
    }
    private sealed class AuxiliaryLease(BackgroundOperationExecution owner) : IDisposable
    {
        private BackgroundOperationExecution? _owner = owner;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is not { } controller) return;
            lock (controller._gate) { controller._auxiliaryRunning = false; controller._idle.TrySetResult(); }
            controller.NotifyChanged();
        }
    }

    public void CheckpointForExit()
    {
        lock (_gate)
        {
            if (_state is null || IsFinal(_state.Phase) || _state.ManuallyStopped) return;
            if (!TryPersist(_state with { Phase = BackgroundOperationPhase.Waiting,
                RequiresDecision = _emergencyStopRequested || _state.RequiresDecision,
                UserPaused = _state.UserPaused || _pauseRequested, ElapsedSeconds = _running ? Elapsed : _state.ElapsedSeconds })) return;
        }
        NotifyChanged();
    }

    public void Register(string kind, Func<BackgroundOperationState, CancellationToken, Task> restore)
    {
        lock (_gate) _restorers.Add(kind, restore);
    }

    public bool TryLoad(Func<(BackgroundOperationState State, DateTime LastWrite)?> readMirror)
    {
        lock (_gate)
        {
            if (_running || _auxiliaryRunning) throw new InvalidOperationException("Cannot load over a running operation.");
            using var ownership = TryOwnProcess(checkCurrent: false);
            if (ownership is null) return false;
            try
            {
                _state = _store.Load();
                if (readMirror() is { } mirror && (_state is null || !_state.ManuallyStopped && !_state.ManualStopRequested &&
                    mirror.LastWrite >= _store.LastWriteUtc && mirror.State.UpdatedUtc >= _state.UpdatedUtc))
                {
                    _store.Save(mirror.State); _state = mirror.State;
                }
                _loadFailed = false;
            }
            catch { _loadFailed = true; throw; }
            if (_state is null) return false;
            if (_state is { NeedsAttention: true, Notice: not null, Notices.Count: 0 })
                Persist(_state with { Notices = [_state.Notice] });
            if (_state.ManualStopRequested)
            {
                _emergencyStopRequested = true;
                _state = _state with { Phase = BackgroundOperationPhase.Waiting, UserPaused = true, RequiresDecision = true };
            }
            else if (_state is { Phase: BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing or BackgroundOperationPhase.Countdown })
                Persist(_state with { Phase = BackgroundOperationPhase.Waiting, Detail = null });
        }
        NotifyChanged();
        return true;
    }

    public void SaveCheckpoint<T>(T checkpoint)
    {
        lock (_gate)
        {
            if (!_running || _state is null || _scope.Value != _runCancellation) throw new InvalidOperationException("No matching operation scope.");
            // A cancel handler may still flush the last confirmed step, within this run only.
            var next = _state with { Checkpoint = JsonSerializer.SerializeToElement(checkpoint), ElapsedSeconds = Elapsed };
            if (_emergencyStopRequested)
                next = next with { Phase = BackgroundOperationPhase.Pausing, ManualStopRequested = true, ManuallyStopped = false,
                    UserPaused = true, RequiresDecision = true };
            Persist(next);
        }
    }

    public async Task<T> RunAsync<T>(BackgroundOperationState input, Func<CancellationToken, Task<T>> execute,
        Func<Task> releaseModels, CancellationToken lifetime, bool? notifyOnCompletion = null)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        if (IsInOperationScope)
        {
            using var privacy = input.Private ? Reports.ReportEvents.Enter(input,ReadElapsed) : null;
            return await execute(lifetime);
        }
        using var ownership = OwnProcess();
        using var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        lifetime = runCancellation.Token;
        lock (_gate)
        {
            if (_emergencyStopRequested) throw new OperationCanceledException("Background.Stop.InProgress");
            if (_running || _auxiliaryRunning) throw new InvalidOperationException("Another model operation is active.");
            if (_loadFailed) throw new InvalidOperationException("A damaged background checkpoint requires review before starting a new operation.");
            if (_state is { Phase: not (BackgroundOperationPhase.Completed or BackgroundOperationPhase.Failed or BackgroundOperationPhase.Canceled) }
                && _state.Id != input.Id) throw new InvalidOperationException("Resume or discard the pending operation first.");
            if (_state is { } same && same.Id == input.Id)
                input = input with { InspectorAttempts = same.InspectorAttempts, LastInspectorFailure = same.LastInspectorFailure,
                    Checkpoint = same.ManuallyStopped ? same.Checkpoint : input.Checkpoint,
                    ElapsedSeconds = same.ManuallyStopped ? same.ElapsedSeconds : input.ElapsedSeconds,
                    ClipRepeats = same.ClipRepeats ?? input.ClipRepeats,
                    VideoCrashRetryUsed = same.VideoCrashRetryUsed || input.VideoCrashRetryUsed,
                    GenerationHistory = same.GenerationHistory ?? input.GenerationHistory };
            if (GenerationHistory.Includes(input) && input.GenerationHistory is null)
                input = input with { GenerationHistory = GenerationHistory.Begin(input) };
            else if (input.GenerationHistory is { StartedUtc: null } history && input.ElapsedSeconds == 0)
                input = input with { GenerationHistory = history with { StartedUtc = DateTimeOffset.UtcNow } };
            Persist(input with { Phase = BackgroundOperationPhase.Running, UserPaused = false, RequiresDecision = false, Detail = null,
                ManualStopRequested = false, ManuallyStopped = false,
                InspectorPreflightWarning = null,
                Notice = _state?.Notice ?? input.Notice, Notices = _state?.Notices ?? input.Notices,
                NeedsAttention = _state?.NeedsAttention ?? input.NeedsAttention });
            _running = true; _retiredAfterStop = _pauseRequested = false; _runCancellation = runCancellation;
            _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _previousElapsed = input.ElapsedSeconds; _elapsed.Restart();
        }
        _scope.Value = runCancellation;
        using var reportScope = Reports.ReportEvents.Enter(input,ReadElapsed);
        var previousClock = GenerationHistory.CurrentMeasure;
        var measure = input.GenerationHistory is not null ? new GenerationHistory.Measure(input.Kind, ReadElapsed) : null;
        if (measure is not null) GenerationHistory.CurrentMeasure = measure;
        using var timings = new CancellationTokenSource();
        var periodicCheckpoint = CheckpointElapsedAsync(input.Id, timings.Token);
        using var inspection = ApplicationInspector.Enter(input);
        GenerationInspectorAttempt? execution = null;
        Exception? pauseFailure = null;
        var retiredForPause = false;
        var parkedScript = false;
        NotifyChanged();
        try
        {
            while (true)
            {
                lifetime.ThrowIfCancellationRequested();
                if (measure is not null) measure.PublishedSeconds = null;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                bool cancelAttempt;
                lock (_gate) { _attempt = attempt; cancelAttempt = _pauseRequested; }
                if (cancelAttempt) attempt.Cancel();
                using var clip = SongClip.SongClipRecovery.Open(input.Kind, _state?.ClipRepeats);
                T result = default!;
                execution = null;
                try
                {
                    attempt.Token.ThrowIfCancellationRequested();
                    if (clip is not null)
                    {
                        StartClipRepeat(clip, attempt.Token);
                        clip.ReserveRepair = error =>
                        {
                            if (clip.AlreadyRepeated || !ReserveClipRepeat(clip, attempt.Token, error)) return false;
                            StartClipRepeat(clip, attempt.Token);
                            return true;
                        };
                    }
                    execution = await ApplicationInspector.BeginAttemptAsync(input.Kind, null, null, attempt.Token);
                    var caller = CurrentAttempt.Value;
                    CurrentAttempt.Value = attempt.Token;
                    Reports.ReportEvents.Measure(Reports.ReportWork.Begin);
                    try { result = await execute(attempt.Token); }
                    finally
                    {
                        Reports.ReportEvents.Measure(Reports.ReportWork.End);
                        CurrentAttempt.Value = caller;
                    }
                    AIHub.Services.Reports.ReportEvents.Result(result);
                    execution.Succeed();
                    clip?.Succeeded();
                }
                catch (OperationCanceledException error) when (!lifetime.IsCancellationRequested && PauseRequested)
                {
                    if (execution is not null) await execution.FailAsync(error, attempt.Token);
                }
                catch (Exception error) when (clip is not null && attempt.IsCancellationRequested
                    && (lifetime.IsCancellationRequested || PauseRequested))
                {
                    // A worker can report a broken pipe or nonzero exit while it is being stopped.
                    lifetime.ThrowIfCancellationRequested();
                    if (execution is not null)
                        await execution.FailAsync(new OperationCanceledException(null, error, attempt.Token), attempt.Token);
                }
                catch (Exception error) when (clip is not null && clip.IsFailure(error, attempt.Token))
                {
                    lifetime.ThrowIfCancellationRequested();
                    var retry = ReserveClipRepeat(clip, attempt.Token, error);
                    if (!retry && !PauseRequested) throw;
                    if (execution is not null) await execution.FailAsync(error, attempt.Token, Lopata.Inspector.InspectorOutcome.Unknown);
                    if (retry)
                    {
                        NotifyChanged();
                        clip.Notify(error);
                        // The worker has left its finally block and the lease has been released.
                        // A pause, stop or exit during retirement wins over the queued attempt.
                        await releaseModels();
                        continue;
                    }
                }
                catch (VideoGenerationWorkerCrashException error) when (clip is null && VideoGenerationWorkerCrashException.SupportsRetry(input.Kind))
                {
                    lifetime.ThrowIfCancellationRequested();
                    var retry = ReserveVideoCrashRetry(attempt.Token, error);
                    if (!retry && !PauseRequested) throw;
                    if (execution is not null) await execution.FailAsync(error, attempt.Token);
                    if (retry)
                    {
                        NotifyChanged();
                        error.OnRetryReserved?.Invoke();
                        await releaseModels();
                        continue;
                    }
                }
                lifetime.ThrowIfCancellationRequested();
                BackgroundOperationNotice? notice = null;
                bool finished;
                lock (_gate)
                {
                    // Completion and pause compete under the same lock; no orphaned pause waiter.
                    finished = !_pauseRequested && !_emergencyStopRequested;
                    if (finished)
                    {
                        var seconds = measure?.PublishedSeconds ?? Elapsed;
                        if (notifyOnCompletion ?? seconds > 30)
                            notice = new(_state!.Id, _state.Kind, _state.Title, _state.Project, _state.Private);
                        var notices = notice is null ? _state!.Notices : _state!.Notices.Where(n => n.Id != notice.Id).Append(notice).ToArray();
                        var history = _state.GenerationHistory;
                        if (history is not null)
                        {
                            var outputs = measure?.Outputs ?? GenerationHistory.ResultPaths(result);
                            history = history with { OutputPaths = outputs.Length > 0 ? outputs : history.OutputPaths,
                                ProjectName = measure?.ProjectName ?? history.ProjectName };
                        }
                        Persist(_state! with { Phase = BackgroundOperationPhase.Completed,
                            ClipRepeats = clip?.Completed() ?? _state!.ClipRepeats, NeedsAttention = notice is not null || _state!.NeedsAttention,
                            Notice = notice ?? _state!.Notice, Notices = notices,
                            ElapsedSeconds = seconds, UserPaused = false, GenerationHistory = history,
                            Detail = _state.Detail is "VideoGeneration.AutoContinuing" or "SongClip.Recovery.Auto" ? null : _state.Detail });
                        _attempt = null;
                    }
                }
                if (finished)
                {
                    if (notice is not null) NotifyCompleted(notice);
                    return result;
                }
                lifetime.ThrowIfCancellationRequested();
                _elapsed.Stop();
                // The canceled stage has unwound before its model processes are retired.
                await releaseModels();
                retiredForPause = true;
                // A writer has a persisted draft and a registered restorer. Do not retain
                // its editor and continuation while the user is away from this page.
                if (input.Kind == SongClip.SongClipScreenwriter.Kind)
                {
                    lock (_gate) parkedScript = !_emergencyStopRequested && _restorers.ContainsKey(input.Kind);
                    if (parkedScript)
                    {
                        runCancellation.Cancel();
                        lifetime.ThrowIfCancellationRequested();
                    }
                }
                Task resume;
                lock (_gate)
                {
                    lifetime.ThrowIfCancellationRequested();
                    Persist(_state! with { Phase = BackgroundOperationPhase.Paused, UserPaused = true, ElapsedSeconds = Elapsed });
                    _attempt = null; _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    resume = _resume.Task; _paused?.TrySetResult();
                }
                NotifyChanged();
                await resume.WaitAsync(lifetime);
                lock (_gate)
                {
                    if (_emergencyStopRequested) throw new OperationCanceledException("Background.Stop.InProgress", lifetime);
                    _pauseRequested = false; _resume = null; _paused = null;
                    Persist(_state! with { Phase = BackgroundOperationPhase.Running, UserPaused = false });
                }
                retiredForPause = false;
                lock (_gate) { if (!_emergencyStopRequested && !_pauseRequested) _elapsed.Start(); }
                NotifyChanged();
            }
        }
        catch (OperationCanceledException error) when (lifetime.IsCancellationRequested)
        {
            try
            {
                if (execution is not null) await execution.FailAsync(error, lifetime);
                if (!retiredForPause && !EmergencyStopRequested) await releaseModels();
                lock (_gate) if (!_emergencyStopRequested) Persist(_state! with { Phase = parkedScript && !_emergencyStopRequested
                        ? BackgroundOperationPhase.Paused : BackgroundOperationPhase.Waiting,
                    RequiresDecision = _emergencyStopRequested || _state!.RequiresDecision,
                    UserPaused = _state!.UserPaused || _pauseRequested, ElapsedSeconds = Elapsed });
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                pauseFailure = failure;
                throw;
            }
            throw;
        }
        catch (Exception error)
        {
            var emergencyStop = EmergencyStopRequested;
            if (!emergencyStop) pauseFailure = error;
            var deferred = error as InspectorDeferredException;
            if (!emergencyStop && deferred is null) ComponentAuditFailures.Report(error);
            var terminal = error is BackgroundOperationFailedException && !emergencyStop && !SongClip.SongClipRecovery.Supports(input.Kind);
            var videoWorkerStopped = error is VideoGenerationWorkerCrashException && VideoGenerationWorkerCrashException.SupportsRetry(input.Kind);
            var writerFailure = input.Kind == SongClip.SongClipScreenwriter.Kind && !emergencyStop;
            if ((terminal || deferred is not null || videoWorkerStopped || writerFailure || SongClip.SongClipRecovery.Supports(input.Kind)) && !emergencyStop) {
                try { await releaseModels(); }
                catch (Exception releaseError) {
                    terminal = false; // Do not advertise a free model gate when retirement was not confirmed.
                    OwnedProcessRegistry.Log("background_failure_retirement_failed", "Application", detail: releaseError.GetType().Name);
                }
            }
            var prior = ApplicationInspector.LastFailure(input.Id);
            var workerReportedCurrentFailure = prior is not null && prior.Attempt == ApplicationInspector.AttemptCount(input.Id)
                && GenerationFailureClassifier.FromException(error, lifetime) == Lopata.Inspector.InspectorOutcome.Failure;
            if (!emergencyStop && execution is not null)
                await execution.FailAsync(error, lifetime, error is BackgroundOperationWaitingException || workerReportedCurrentFailure
                    ? Lopata.Inspector.InspectorOutcome.Unknown : null);
            var diagnosis = emergencyStop ? null : workerReportedCurrentFailure ? prior : GenerationInspectorAttempt.Evidence(error);
            lock (_gate)
            {
                if (!_emergencyStopRequested && error is not (BackgroundOperationWaitingException or OperationCanceledException))
                    _islandFailure = (DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"));
                try { if (!_emergencyStopRequested) Persist(_state! with {
                    Phase = terminal ? BackgroundOperationPhase.Failed : BackgroundOperationPhase.Waiting,
                    RequiresDecision = !terminal,
                    UserPaused = terminal ? false : _state!.UserPaused,
                    Detail = FailureDetail(error),
                    LastInspectorFailure = diagnosis is { InMemoryOnly: false } issue && Lopata.Inspector.InspectorDiagnostics.IsFailure(issue.Outcome)
                        ? issue : _state!.LastInspectorFailure,
                    InspectorPreflightWarning = deferred?.Warning,
                    ElapsedSeconds = Elapsed }); }
                catch (Exception saveError) { OwnedProcessRegistry.Log("background_checkpoint_failed", "Application", detail: saveError.GetType().Name); }
            }
            if (emergencyStop) throw new OperationCanceledException("Background.Stop.InProgress", error, lifetime);
            throw;
        }
        finally
        {
            timings.Cancel();
            await periodicCheckpoint;
            lock (_gate)
            {
                if (parkedScript && _state?.Phase == BackgroundOperationPhase.Paused) _paused?.TrySetResult();
                else if (pauseFailure is null) _paused?.TrySetCanceled(lifetime);
                else _paused?.TrySetException(pauseFailure);
                _resume?.TrySetCanceled(lifetime);
                _paused = null;
                _resume = null;
                _pauseRequested = false;
                _attempt = null;
                _runCancellation = null;
                _running = false;
                _elapsed.Stop();
                _idle.TrySetResult();
            }
            GenerationHistory.CurrentMeasure = previousClock;
            _scope.Value = null; NotifyChanged();
        }
    }

    private async Task CheckpointElapsedAsync(string id, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                lock (_gate)
                    if (!_emergencyStopRequested && _state is { Phase: BackgroundOperationPhase.Running } state && state.Id == id && _elapsed.IsRunning)
                        TryPersist(state with { ElapsedSeconds = Elapsed });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { OwnedProcessRegistry.Log("generation_time_checkpoint_failed", "Application", detail: error.GetType().Name); }
    }

    private bool PauseRequested { get { lock (_gate) return _pauseRequested; } }
    private double ReadElapsed() { lock (_gate) return Elapsed; }
    private bool EmergencyStopRequested { get { lock (_gate) return _emergencyStopRequested; } }
    private double Elapsed => _previousElapsed + _elapsed.Elapsed.TotalSeconds;
    private static bool IsFinal(BackgroundOperationPhase phase) => phase is BackgroundOperationPhase.Completed or BackgroundOperationPhase.Failed or BackgroundOperationPhase.Canceled;

    private static string FailureDetail(Exception error) =>
        WorkspaceCapacityException.Find(error)?.StatusKey ??
        error switch
        {
            VideoGenerationWorkerCrashException crash => crash.StatusKey,
            System.IO.InvalidDataException { Message: SongClip.SongClipMontageProtocol.InvalidReply } => error.Message,
            BackgroundOperationWaitingException or BackgroundOperationFailedException => error.Message,
            _ => error.GetType().Name
        };
    private void NotifyChanged()
    {
        foreach (Action listener in Changed?.GetInvocationList() ?? [])
            try { listener(); } catch (Exception error) { OwnedProcessRegistry.Log("background_observer_failed", "Application", detail: error.GetType().Name); }
    }
    private void NotifyCompleted(BackgroundOperationNotice notice)
    {
        foreach (Action<BackgroundOperationNotice> listener in Completed?.GetInvocationList() ?? [])
            try { listener(notice); } catch (Exception error) { OwnedProcessRegistry.Log("background_observer_failed", "Application", detail: error.GetType().Name); }
    }
    private void Persist(BackgroundOperationState state)
    {
        if (!TryPersist(state)) throw new BackgroundOperationWaitingException("Tray.OperationHeldElsewhere");
    }

    private bool TryPersist(BackgroundOperationState state)
    {
        using var ownership = TryOwnProcess();
        if (ownership is null) return false;
        var previous = _state;
        var next = state with { UpdatedUtc = DateTimeOffset.UtcNow,
            InspectorAttempts = Math.Max(state.InspectorAttempts, ApplicationInspector.AttemptCount(state.Id)),
            LastInspectorFailure = ApplicationInspector.LastFailure(state.Id) ?? state.LastInspectorFailure };
        _store.Save(next); _state = next;
        AIHub.Services.Reports.ReportEvents.Observe(previous, next);
        ApplicationInspector.StateChanged(previous, next);
        if (previous is not null) VoiceNotifications.VoiceNotificationEvents.Background(previous, next);
        return true;
    }

    public async Task PauseAsync()
    {
        Task paused;
        CancellationTokenSource? attempt = null;
        lock (_gate)
        {
            if (_emergencyStopRequested || _state is null || _state.ManuallyStopped || IsFinal(_state.Phase)) return;
            if (!_running)
            {
                if (_state is not null && !TryPersist(_state with { UserPaused = true, Phase = BackgroundOperationPhase.Paused })) return;
                paused = Task.CompletedTask;
            }
            else if (_state?.Phase == BackgroundOperationPhase.Paused) return;
            else
            {
                Persist(_state! with { Phase = BackgroundOperationPhase.Pausing, UserPaused = true, ElapsedSeconds = Elapsed });
                _pauseRequested = true;
                _elapsed.Stop();
                _paused ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                paused = _paused.Task; attempt = _attempt;
            }
        }
        // Cancellation callbacks can checkpoint on another thread. Never invoke them while
        // holding the state lock; completion may have disposed this attempt in the meantime.
        try { attempt?.Cancel(); } catch (ObjectDisposedException) { }
        catch (AggregateException error) { OwnedProcessRegistry.Log("background_cancel_callback_failed", "Application", detail: error.GetType().Name); }
        NotifyChanged(); await paused;
    }

    public async Task ResumeAsync(CancellationToken token)
    {
        using var ownership = OwnProcess();
        Func<BackgroundOperationState, CancellationToken, Task>? restore;
        BackgroundOperationState? state;
        lock (_gate)
        {
            if (_emergencyStopRequested) throw new OperationCanceledException("Background.Stop.InProgress");
            if (_resume is not null) { _resume.TrySetResult(); return; }
            state = _state;
            if (state is null || _running || IsFinal(state.Phase)) return;
            _restorers.TryGetValue(state.Kind, out restore);
            if (state.ManuallyStopped && restore is null) throw new BackgroundOperationWaitingException("EmergencyStop.RepeatFromStart");
            if (restore is null) { Persist(state with { Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true, Detail = "adapter_required" }); }
        }
        NotifyChanged();
        if (restore is not null)
        {
            try { await restore(state!, token); }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                lock (_gate)
                    if (!_emergencyStopRequested && _state?.Id == state!.Id && !_state.ManuallyStopped && !_running && !IsFinal(_state.Phase))
                        Persist(_state with { Phase = BackgroundOperationPhase.Waiting, RequiresDecision = true, Detail = FailureDetail(error) });
                NotifyChanged(); throw;
            }
        }
    }

    public void SetCountdown(bool enabled)
    {
        lock (_gate)
        {
            if (_emergencyStopRequested || _running || _state is null || _state.UserPaused
                || IsFinal(_state.Phase)) return;
            var phase = enabled ? BackgroundOperationPhase.Countdown : BackgroundOperationPhase.Waiting;
            if (_state.Phase == phase || !TryPersist(_state with { Phase = phase })) return;
        }
        NotifyChanged();
    }

    public void Acknowledge(string id)
    {
        lock (_gate)
        {
            if (_state is { NeedsAttention: true } && _state.Notices.Any(n => n.Id == id))
            {
                var remaining = _state.Notices.Where(n => n.Id != id).ToArray();
                if (!TryPersist(_state with { NeedsAttention = remaining.Length > 0, Notice = remaining.LastOrDefault(), Notices = remaining })) return;
            }
        }
        NotifyChanged();
    }

    public void DiscardPending(string? expectedId = null, bool explicitAction = true)
    {
        lock (_gate)
        {
            if (_emergencyStopRequested || !explicitAction && (_running || _state is { ManuallyStopped: true })) return;
            if (_running) throw new InvalidOperationException("Cancel the active operation before discarding it.");
            if (expectedId is not null && _state?.Id != expectedId) return;
            if (_state is not null && !IsFinal(_state.Phase) &&
                !TryPersist(_state with { Phase = BackgroundOperationPhase.Canceled, UserPaused = false, ManuallyStopped = false, ManualStopRequested = false,
                    Detail = _state.GenerationHistory is null ? _state.Detail : "GenerationHistory.ManualStop" })) return;
        }
        NotifyChanged();
    }

    internal bool ConfirmPausedRetirement()
    {
        lock (_gate)
        {
            if (_emergencyStopRequested || _running || _auxiliaryRunning || _state is not { UserPaused: true, RequiresDecision: true,
                Phase: BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Paused }) return false;
            // The scheduler has just confirmed retirement under its exclusive lease.
            // Keep the failure detail and all inputs; the user pause forbids auto-resume.
            if (!TryPersist(_state with { Phase = BackgroundOperationPhase.Paused, RequiresDecision = false })) return false;
        }
        NotifyChanged(); return true;
    }

    /// <summary>Startup recovery of a positively identified executor failure; never cancels a live or explicitly paused task.</summary>
    public bool FailWaiting(string expectedId, string reason)
    {
        lock (_gate) {
            if (_running || _auxiliaryRunning || _state?.Id != expectedId ||
                _state is not { Phase: BackgroundOperationPhase.Waiting, RequiresDecision: true, UserPaused: false }) return false;
            if (!TryPersist(_state with { Phase = BackgroundOperationPhase.Failed, RequiresDecision = false, Detail = reason })) return false;
        }
        NotifyChanged(); return true;
    }

    internal bool CompleteWaitingMusicTiming(string expectedId, string[] outputs)
    {
        lock (_gate)
        {
            if (_running || _auxiliaryRunning || _emergencyStopRequested || _state?.Id != expectedId || outputs.Length == 0 ||
                _state is not { Kind: MusicGenerationRunner.BackgroundKind, Phase: BackgroundOperationPhase.Waiting,
                    Detail: MusicGenerationTiming.LegacyWaitingDetail, RequiresDecision: true, UserPaused: false,
                    GenerationHistory: { } history }) return false;
            if (!TryPersist(_state with { Phase = BackgroundOperationPhase.Completed, RequiresDecision = false, Detail = null,
                GenerationHistory = history with { OutputPaths = outputs } })) return false;
        }
        NotifyChanged();
        return true;
    }
}
