using System.IO;
using AIHub.Models;
using AIHub.Services.LivingArcade;

namespace AIHub.Services;

/// <summary>One compute lease, independent durable jobs. A fully retired pause releases the lease.</summary>
public sealed class BackgroundOperationController(BackgroundOperationStore store)
{
    internal const string PendingWorkConflict = "Another background operation requires attention or is running.";
    private readonly object _gate = new();
    private readonly SongClip.SongClipGenerationTimes _songClipTimes = new();
    private readonly Dictionary<string, BackgroundOperationExecution> _jobs = [];
    private readonly Dictionary<string, Func<BackgroundOperationState, CancellationToken, Task>> _restorers = [];
    private readonly Dictionary<string, BackgroundOperationNotice> _notices = [];
    private readonly HashSet<string> _acknowledged = [];
    private BackgroundOperationExecution? _selected;
    private bool _auxiliary, _loadFailed, _emergencyStopping, _emergencyFailed;
    private long _auxiliaryVersion;
    private string? _resumingId;
    private TaskCompletionSource _auxiliaryIdle = CompletedSource();
    private CancellationTokenSource? _auxiliaryCancellation;
    private readonly Dictionary<CancellationTokenSource, Task> _restoring = [];
    public event Action? Changed;
    public event Action<BackgroundOperationNotice>? Completed;
    public event Action? WorkBlocked;
    public void ReportBlocked()
    {
        foreach (Action listener in WorkBlocked?.GetInvocationList() ?? [])
            try { listener(); } catch (Exception error) { OwnedProcessRegistry.Log("background_observer_failed", "Application", detail: error.GetType().Name); }
    }
    private InvalidOperationException Blocked(string message) { ReportBlocked(); return new(message); }

    private static TaskCompletionSource CompletedSource()
    { var value = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); value.SetResult(); return value; }
    private static bool Final(BackgroundOperationState? state) => state?.Phase is BackgroundOperationPhase.Completed or BackgroundOperationPhase.Failed or BackgroundOperationPhase.Canceled;
    private bool Visible(BackgroundOperationExecution job) => job.State is not { ManuallyStopped: true } state || state.Id == _resumingId;
    private bool Pending(BackgroundOperationExecution job) => job.HasPending && Visible(job);
    private static bool Parked(BackgroundOperationExecution job) => job.StopCheckpointProtected ||
        job.State is { UserPaused: true, RequiresDecision: false, Phase: BackgroundOperationPhase.Paused }
        || !job.IsRunning && job.State is { UserPaused: true, RequiresDecision: false, Phase: BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Countdown };

    // GenerateAheadAsync retires its runtimes before rethrowing an invalid-data error.
    // Other failure types can come from the retirement itself and still hold resources.
    internal static bool IsRetiredArcadeValidationFailure(BackgroundOperationState state) =>
        state is { Kind: LivingArcadeGeneration.Kind, Phase: BackgroundOperationPhase.Waiting,
            RequiresDecision: true, UserPaused: false, Detail: nameof(InvalidDataException) }
        && Guid.TryParseExact(state.Project, "N", out _);

    private static bool BlocksPendingWork(BackgroundOperationExecution job, string kind, string? project, string? operationId)
    {
        if (!job.HasPending || Parked(job) || job.State is not { } state || state.Id == operationId) return false;
        return job.IsRunning || !IsRetiredArcadeValidationFailure(state)
            || kind is not (LivingArcadeGeneration.Kind or LivingArcadeGeneration.FirstEventsKind)
            || !Guid.TryParseExact(project, "N", out var runId)
            || runId == Guid.ParseExact(state.Project!, "N");
    }

    private bool HasAdmissionConflict(string kind, string? project, string? operationId, bool allowIdleQueue = false) =>
        _loadFailed || _auxiliary || _resumingId is not null && _resumingId != operationId
        || _jobs.Values.Any(job => job.IsRunning && !Parked(job))
        || !allowIdleQueue && _jobs.Values.Any(job => BlocksPendingWork(job, kind, project, operationId));

    internal bool CanStartArcadePreparation(string runId)
    {
        lock (_gate)
            return !_emergencyStopping && !_emergencyFailed && !HasAdmissionConflict(LivingArcadeGeneration.Kind, runId, null);
    }

    private bool Busy => _emergencyStopping || _auxiliary || _resumingId is not null || _jobs.Values.Any(job => job.IsRunning && !Parked(job));
    public bool IsRunning { get { lock (_gate) return Busy; } }
    public bool BlocksNewWork { get { lock (_gate) return _emergencyFailed || _loadFailed || Busy || _jobs.Values.Any(job => job.HasPending && !Parked(job)); } }
    internal BackgroundOperationState? BlockingState
    {
        get
        {
            lock (_gate)
                return _jobs.Values.FirstOrDefault(job => job.IsRunning && !Parked(job))?.State
                    ?? (_selected is { HasPending: true } selected && !Parked(selected) ? selected.State : null)
                    ?? _jobs.Values.FirstOrDefault(job => job.HasPending && !Parked(job))?.State;
        }
    }
    public bool HasPending { get { lock (_gate) return _selected is { } job && Pending(job); } }
    public bool CanRestore { get { lock (_gate) return _selected?.State is { } state && Visible(_selected) && _restorers.ContainsKey(state.Kind); } }
    public bool CanRestoreKind(string kind) { lock (_gate) return _restorers.ContainsKey(kind); }
    internal bool IsInOperationScope { get { lock (_gate) return _jobs.Values.Any(job => job.IsInOperationScope); } }
    internal bool IsInVideoRetryScope
    {
        get
        {
            lock (_gate) return _jobs.Values.Any(job => job.IsInOperationScope
                && job.State is { } state && VideoGenerationWorkerCrashException.SupportsRetry(state.Kind));
        }
    }
    public BackgroundOperationState? State { get { lock (_gate) return _selected is { } job && Visible(job) ? VisibleState() : null; } }
    // Keep private jobs local to their own scenario. History never enumerates them.
    public IReadOnlyList<BackgroundOperationState> StoppedOperations
    { get { lock (_gate) return StoppedWhere(state => !state.Private); } }
    internal IReadOnlyList<BackgroundOperationState> StoppedFor(string kind, string? project = null)
    { lock (_gate) return StoppedWhere(state => state.Kind == kind && (project is null || state.Project == project)); }
    private BackgroundOperationState[] StoppedWhere(Func<BackgroundOperationState, bool> predicate) =>
        _jobs.Values.Where(job => !Visible(job)).Select(job => job.State!).Where(predicate).OrderByDescending(state => state.UpdatedUtc).ToArray();
    public IReadOnlyList<BackgroundOperationState> PausedOperations
    { get { lock (_gate) return _jobs.Values.Where(job => Pending(job) && Parked(job) && !job.State!.ManualStopRequested).Select(job => job.State!).OrderBy(state => state.UpdatedUtc).ToArray(); } }
    public BackgroundOperationState? LoadResult(string id) => store.LoadResult(id);
    internal IReadOnlyList<BackgroundOperationState> LoadGenerationHistory()
    {
        var saved = store.LoadOperations();
        return LiveGenerationHistory().Concat(saved).Where(GenerationHistory.Includes).DistinctBy(state => state.Id)
            .OrderByDescending(state => state.GenerationHistory?.StartedUtc ?? state.UpdatedUtc).ToArray();
    }

    internal double? SongClipGenerationSeconds(string projectId, string resultId)
    {
        lock (_gate) return _songClipTimes.Find(projectId, resultId);
    }

    internal BackgroundOperationState[] LiveGenerationHistory()
    {
        lock (_gate) return _jobs.Values.Select(job => job.HistoryState).OfType<BackgroundOperationState>()
            .Where(GenerationHistory.Includes).ToArray();
    }
    public bool HasLiveOperation(string id) { lock (_gate) return _jobs.GetValueOrDefault(id)?.IsRunning == true; }
    public IReadOnlyList<BackgroundOperationState> PendingOperations
    { get { lock (_gate) return _jobs.Values.Where(Pending).Select(job => job.State!).OrderBy(state => state.Id).ToArray(); } }
    internal void ReconcileStopConflicts()
    {
        lock (_gate)
            if (!_emergencyStopping)
                foreach (var job in _jobs.Values) job.ReconcileStopConflict();
    }
    internal (bool Active, long Version) AuxiliaryState { get { lock (_gate) return (_auxiliary, _auxiliaryVersion); } }

    internal string? RecentIslandFailure()
    {
        var cutoff = DateTimeOffset.UtcNow.AddSeconds(-5);
        lock (_gate)
            return _jobs.Values.Where(Visible).Select(job => job.IslandFailure)
                .Where(failure => failure.At >= cutoff)
                .DefaultIfEmpty()
                .MaxBy(failure => failure.At).Id;
    }

    private BackgroundOperationState? VisibleState()
    {
        if (_selected?.State is not { } state) return null;
        var notices = _notices.Values.ToArray();
        return state with { Notices = notices, Notice = notices.LastOrDefault(), NeedsAttention = notices.Length > 0 || state.NeedsAttention && state.Notice is null };
    }
    private void Collect(BackgroundOperationState? state)
    {
        if (state is null) return;
        _songClipTimes.Remember(state);
        foreach (var notice in state.Notices.Concat(state.Notice is null ? [] : new[] { state.Notice }))
            if (!_acknowledged.Contains(notice.Id)) _notices[notice.Id] = notice;
    }
    private BackgroundOperationExecution? Add(string id, Func<(BackgroundOperationState State, DateTime LastWrite)?>? recover = null)
    {
        var execution = new BackgroundOperationExecution(store.Operation(id));
        foreach (var (kind, restore) in _restorers) execution.Register(kind, restore);
        if (recover is not null && !execution.TryLoad(recover)) return null;
        _jobs.Add(id, execution);
        execution.Changed += () => Update(execution);
        execution.Completed += notice => {
            foreach (Action<BackgroundOperationNotice> listener in Completed?.GetInvocationList() ?? [])
                try { listener(notice); } catch (Exception error) { OwnedProcessRegistry.Log("background_observer_failed", "Application", detail: error.GetType().Name); }
        };
        return execution;
    }
    private void Update(BackgroundOperationExecution execution)
    {
        lock (_gate)
        {
            Collect(execution.State);
            if (execution.State is { } current && current.Id == _resumingId && current.Phase != BackgroundOperationPhase.Paused) _resumingId = null;
            if (ReferenceEquals(execution, _selected)) SaveVisibleState();
        }
        Notify();
    }
    private void SaveVisibleState()
    {
        if (_selected is { } selected && VisibleState() is { } state) selected.SaveMirror(store, state);
    }
    private void Notify()
    {
        foreach (Action listener in Changed?.GetInvocationList() ?? [])
            try { listener(); } catch (Exception error) { OwnedProcessRegistry.Log("background_observer_failed", "Application", detail: error.GetType().Name); }
    }
    public void Register(string kind, Func<BackgroundOperationState, CancellationToken, Task> restore)
    { lock (_gate) { _restorers.Add(kind, restore); foreach (var job in _jobs.Values) job.Register(kind, restore); } }
    public BackgroundOperationState? FindOperation(string kind)
    { lock (_gate) return _selected?.State?.Kind == kind && Visible(_selected) ? _selected.State : _jobs.Values.Where(Visible).Select(job => job.State).LastOrDefault(state => state?.Kind == kind && !Final(state)); }
    public IReadOnlyList<BackgroundOperationState> FindOperations(string kind, string project)
    {
        lock (_gate) return _jobs.Values.Where(Visible).Select(job => job.State)
            .Where(state => state?.Kind == kind && state.Project == project && !Final(state))
            .OrderByDescending(state => state!.UpdatedUtc).Select(state => state!).ToArray();
    }

    // Adopt only a newly created local job. Never restore a scheduler document,
    // notification, active lease or auto-resume decision supplied by an archive.
    internal void RegisterImportedPause<T>(string kind, string title, string project, T input, double elapsed)
    {
        var state = new BackgroundOperationState
        {
            Kind = kind, Title = title, Project = project, ElapsedSeconds = elapsed,
            Phase = BackgroundOperationPhase.Paused, UserPaused = true,
            Input = System.Text.Json.JsonSerializer.SerializeToElement(input)
        };
        lock (_gate)
        {
            if (_emergencyStopping || _emergencyFailed || _loadFailed
                || _jobs.Values.Any(job => job.HasPending && job.State?.Project == project)
                || _jobs.ContainsKey(state.Id) || store.Operation(state.Id).Load() is not null)
                throw new InvalidOperationException(PendingWorkConflict);
            var imported = Add(state.Id, () => (state, DateTime.UtcNow))
                ?? throw new InvalidOperationException(PendingWorkConflict);
            _selected ??= imported;
        }
        Notify();
    }

    // Explicit navigation or a model switch can park a failed writer. Never clear
    // another project's decision or release its models to perform this operation.
    internal async Task ParkScreenwriterAsync(string project, string id, Func<Task> release)
    {
        BackgroundOperationExecution job;
        lock (_gate)
        {
            if (!_jobs.TryGetValue(id, out job!) || job.State is not { Kind: SongClip.SongClipScreenwriter.Kind } state
                || state.Project != project || !job.HasPending || job.IsRunning || _emergencyFailed || _loadFailed)
                throw Blocked("SongClip.OtherOperation");
            if (Parked(job)) return;
            if (Busy || state.Phase is not (BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting))
                throw Blocked("SongClip.OtherOperation");
            _auxiliary = true; ++_auxiliaryVersion; _auxiliaryIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        using var lease = new Lease(this);
        Notify();
        await release();
        await job.PauseAsync();
        if (!Parked(job) && !job.ConfirmPausedRetirement()) throw Blocked("SongClip.OtherOperation");
    }

    public async Task RetryPausedRetirementAsync(Func<Task> releaseModels)
    {
        BackgroundOperationExecution[] waiting;
        lock (_gate)
        {
            if (_emergencyFailed || _loadFailed || Busy || _jobs.Values.Any(job => job.HasPending && !Parked(job)
                && job.State?.UserPaused != true)) return;
            waiting = _jobs.Values.Where(job => !job.IsRunning && job.State is { UserPaused: true, RequiresDecision: true, ManualStopRequested: false,
                Phase: BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Paused }).ToArray();
            if (waiting.Length == 0) return;
            // Hold the compute lease throughout asynchronous retirement. A failed
            // release must remain blocking, even when no execution task is running.
            _auxiliary = true; ++_auxiliaryVersion; _auxiliaryIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Notify();
        try
        {
            await releaseModels();
            foreach (var job in waiting) job.ConfirmPausedRetirement();
        }
        finally
        {
            lock (_gate) { _auxiliary = false; _auxiliaryIdle.TrySetResult(); }
            Notify();
        }
    }
    public void Load()
    {
        lock (_gate)
        {
            if (_emergencyFailed || Busy || _jobs.Values.Any(job => job.IsRunning)) throw Blocked("Cannot reload running operations.");
            try
            {
                var selected = store.Load();
                var states = store.LoadOperations().Concat(selected is null ? [] : new[] { selected })
                    .GroupBy(state => state.Id).Select(group => group.MaxBy(state => state.UpdatedUtc)!).ToArray();
                _songClipTimes.Load(states);
                _jobs.Clear(); _notices.Clear();
                foreach (var state in states.Where(state => state.Id == selected?.Id || !Final(state)))
                {
                    (BackgroundOperationState, DateTime)? ReadSelected() =>
                        store.Load() is { } current && current.Id == state.Id ? (current, store.LastWriteUtc) : null;
                    var loaded = Add(state.Id, state.Id == selected?.Id ? ReadSelected : static () => null);
                    Collect(loaded?.State);
                }
                _selected = selected is not null && _jobs.TryGetValue(selected.Id, out var execution) ? execution : _jobs.Values.LastOrDefault();
                if (_selected is { } parked && !Visible(parked)) _selected = _jobs.Values.LastOrDefault(Visible);
                if (_selected?.HasPending != true || Parked(_selected))
                    _selected = _jobs.Values.FirstOrDefault(job => job.HasPending && !Parked(job)) ?? _selected;
                _loadFailed = false;
                if (selected is null || _jobs.ContainsKey(selected.Id)) SaveVisibleState();
            }
            catch { _loadFailed = true; throw; }
        }
        Notify();
    }
    public void CheckpointForExit()
    {
        BackgroundOperationExecution[] jobs; lock (_gate) jobs = _jobs.Values.ToArray();
        foreach (var job in jobs) job.CheckpointForExit();
    }
    public void SaveCheckpoint<T>(T checkpoint)
    {
        BackgroundOperationExecution? execution; lock (_gate) execution = _jobs.Values.SingleOrDefault(job => job.IsInOperationScope);
        if (execution is null) throw new InvalidOperationException("No matching operation scope.");
        execution.SaveCheckpoint(checkpoint);
    }
    public async Task<T> RunAsync<T>(BackgroundOperationState input, Func<CancellationToken, Task<T>> execute,
        Func<Task> releaseModels, CancellationToken lifetime, bool allowIdleQueue = false, bool? notifyOnCompletion = null)
    {
        BackgroundOperationExecution.CheckAttempt();
        BackgroundOperationExecution execution = null!;
        Task<T> running;
        async Task Release()
        {
            if (execution.State is { UserPaused: true, Phase: BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting }) return;
            await releaseModels();
        }
        lock (_gate)
        {
            if (_emergencyStopping || _emergencyFailed) throw Blocked("Background.Stop.InProgress");
            var nested = _jobs.Values.FirstOrDefault(job => job.IsInOperationScope);
            if (nested is not null) execution = nested;
            else
            {
                if (HasAdmissionConflict(input.Kind, input.Project, input.Id, allowIdleQueue))
                    throw Blocked(PendingWorkConflict);
                if (_jobs.TryGetValue(input.Id, out var previous) && (!Visible(previous) || previous.State is { ManualStopRequested: true }))
                    throw new OperationCanceledException("Background.Stop.InProgress");
                execution = previous ?? Add(input.Id)!;
            }
            using var ownership = execution.OwnProcess();
            if (nested is null)
            {
                Collect(_selected?.State);
                _selected = execution;
                input = input with { Notices = _notices.Values.ToArray(), Notice = _notices.Values.LastOrDefault(), NeedsAttention = _notices.Count > 0 || input.NeedsAttention };
            }
            // Enter execution while both leases are held. RunAsync keeps its process lease until the run ends.
            running = execution.RunAsync(input, execute, Release, lifetime, notifyOnCompletion);
        }
        return await running;
    }
    public IDisposable BeginAuxiliary() => BeginAuxiliary("Music.Poetry.OtherOperation");
    internal IDisposable BeginAuxiliary(CancellationTokenSource cancellation) =>
        BeginAuxiliary("Music.Poetry.OtherOperation", cancellation);

    // Link only this invocation. STOP must never cancel an entire editor/window lifetime.
    internal IDisposable BeginAuxiliary(ref CancellationToken token, string message = "Music.Poetry.OtherOperation")
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var lease = BeginAuxiliary(message, source);
            token = source.Token;
            return new LinkedLease(lease, source);
        }
        catch { source.Dispose(); throw; }
    }

    private sealed class LinkedLease(IDisposable lease, CancellationTokenSource source) : IDisposable
    {
        public void Dispose() { lease.Dispose(); source.Dispose(); }
    }

    internal IDisposable BeginAuxiliary(string blockedMessage, CancellationTokenSource? emergencyCancellation = null)
    {
        BackgroundOperationExecution.CheckAttempt();
        lock (_gate)
        {
            if (BlocksNewWork) throw Blocked(blockedMessage);
            _auxiliary = true; ++_auxiliaryVersion; _auxiliaryIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _auxiliaryCancellation = emergencyCancellation;
        }
        Notify(); return new Lease(this);
    }
    private sealed class Lease(BackgroundOperationController owner) : IDisposable
    {
        private BackgroundOperationController? _owner = owner;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is not { } controller) return;
            lock (controller._gate)
            {
                controller._auxiliaryCancellation = null;
                controller._auxiliary = false;
                controller._auxiliaryIdle.TrySetResult();
            }
            controller.Notify();
        }
    }
    public Task WaitForIdleAsync()
    {
        lock (_gate) return Task.WhenAll(_jobs.Values.Where(job => !Parked(job) || !_auxiliary && ReferenceEquals(job, _selected))
            .Select(job => job.WaitForIdleAsync()).Append(_auxiliaryIdle.Task));
    }
    public Task WaitForAllIdleAsync()
    {
        // A restorer can own resources during preparation, before RunAsync has an executor.
        lock (_gate) return Task.WhenAll(_jobs.Values.Select(job => job.WaitForIdleAsync())
            .Append(_auxiliaryIdle.Task).Concat(_restoring.Values));
    }
    public Task WaitForIdleAsync(string id)
    { lock (_gate) return _jobs.GetValueOrDefault(id)?.WaitForIdleAsync() ?? Task.CompletedTask; }
    public Task PauseAsync()
    { BackgroundOperationExecution? job; lock (_gate) job = _selected; return job?.PauseAsync() ?? Task.CompletedTask; }
    public Task PauseAsync(string id)
    { BackgroundOperationExecution? job; lock (_gate) job = _jobs.GetValueOrDefault(id); return job?.PauseAsync() ?? Task.CompletedTask; }
    public Task ResumeAsync(CancellationToken token) => ResumeAsync(null, token);
    internal void ResumeMailSchedule(string id)
    {
        lock (_gate)
        {
            if (_emergencyStopping || _emergencyFailed) throw Blocked("Background.Stop.InProgress");
            _jobs.GetValueOrDefault(id)?.ResumeMailSchedule();
        }
    }
    internal BackgroundOperationState? FindIslandOperation(string id)
    { lock (_gate) return _jobs.GetValueOrDefault(id) is { } job && Visible(job) ? job.State : null; }

    internal bool CanResumeFromIsland(string id)
    {
        lock (_gate)
            return !Busy && !_emergencyFailed && !_loadFailed
                && _jobs.GetValueOrDefault(id) is { HasPending: true, State: { RequiresDecision: false, ManuallyStopped: false } state } job
                && Parked(job) && (job.IsRunning || _restorers.ContainsKey(state.Kind))
                && _jobs.Values.All(other => !BlocksPendingWork(other, state.Kind, state.Project, state.Id));
    }

    public Task ResumeAsync(string? id, CancellationToken token) => ResumeCoreAsync(id, token);

    // A reader's temporary fragments and model requests belong to the still-open document.
    // The global (expired) adapter must never replay them under a different document.
    internal Task ResumeReaderAsync(string id, string session, Func<CancellationToken, Task> resume, CancellationToken token)
        => ResumeCoreAsync(id, token, session, resume);

    private async Task ResumeCoreAsync(string? id, CancellationToken token, string? session = null, Func<CancellationToken, Task>? resume = null)
    {
        using var restoreCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        BackgroundOperationExecution? job;
        TaskCompletionSource resumeIdle;
        lock (_gate)
        {
            if (_emergencyStopping || _emergencyFailed) throw Blocked("Background.Stop.InProgress");
            job = id is null ? _selected : _jobs.GetValueOrDefault(id);
            if (job?.HasPending != true || job.State is not { } state) return;
            if (resume is not null && (!state.ManuallyStopped || !state.Private || state.Project != session ||
                state.Kind is not (OfficeReader.ReaderSpeechWork.Kind or OfficeReader.ReaderTranslationWork.Kind))) return;
            if (id is null && state.ManuallyStopped) return;
            if (state.ManualStopRequested) throw Blocked("Background.Stop.InProgress");
            if (_resumingId == state.Id) return;
            if (_resumingId is not null) throw Blocked("Music.Poetry.OtherOperation");
            if (state.Phase == BackgroundOperationPhase.Running) return;
            if (_auxiliary || _jobs.Values.Any(other => !ReferenceEquals(other, job)
                && (other.IsRunning && !Parked(other) || BlocksPendingWork(other, state.Kind, state.Project, state.Id))))
                throw Blocked("Music.Poetry.OtherOperation");
            // A failed mirror write must not leave a phantom restorer that STOP waits on forever.
            var previous = _selected;
            _selected = job;
            try { SaveVisibleState(); }
            catch { _selected = previous; throw; }
            resumeIdle = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _restoring.Add(restoreCancellation, resumeIdle.Task);
            _resumingId = state.Id;
        }
        Notify();
        try
        {
            if (resume is null) await job.ResumeAsync(restoreCancellation.Token);
            else await resume(restoreCancellation.Token);
        }
        finally { lock (_gate) { if (_resumingId == job.State!.Id && (!job.IsRunning || job.State.Phase != BackgroundOperationPhase.Paused)) _resumingId = null; _restoring.Remove(restoreCancellation); resumeIdle.TrySetResult(); } Notify(); }
    }
    public void SetCountdown(bool enabled) { BackgroundOperationExecution? job; lock (_gate) job = _selected; job?.SetCountdown(enabled); }
    public void Acknowledge(string id)
    {
        BackgroundOperationExecution[] jobs;
        lock (_gate) { _acknowledged.Add(id); _notices.Remove(id); jobs = _jobs.Values.ToArray(); }
        foreach (var job in jobs) job.Acknowledge(id);
        lock (_gate) SaveVisibleState();
        Notify();
    }
    public void DiscardPending(string? expectedId = null, bool explicitAction = true)
    {
        BackgroundOperationExecution? job; lock (_gate) { if (_emergencyStopping || _emergencyFailed) return; job = expectedId is null ? _selected : _jobs.GetValueOrDefault(expectedId); }
        job?.DiscardPending(expectedId, explicitAction);
    }
    public bool FailWaiting(string expectedId, string reason)
    { BackgroundOperationExecution? job; lock (_gate) { if (_emergencyStopping || _emergencyFailed) return false; job = _jobs.GetValueOrDefault(expectedId); } return job?.FailWaiting(expectedId, reason) == true; }

    internal bool CompleteWaitingMusicTiming(string expectedId, string[] outputs)
    {
        BackgroundOperationExecution? job;
        lock (_gate)
        {
            if (_emergencyStopping || _emergencyFailed) return false;
            job = _jobs.GetValueOrDefault(expectedId);
        }
        return job?.CompleteWaitingMusicTiming(expectedId, outputs) == true;
    }

    internal EmergencyLease BeginEmergencyStop(EmergencyStopPlan plan)
    {
        lock (_gate)
        {
            if (_emergencyStopping || _loadFailed) throw Blocked("Background.Stop.InProgress");
            var reviewed = plan.Tasks.ToDictionary(task => task.Id, StringComparer.Ordinal);
            var current = _jobs.Values.Where(Pending).ToArray();
            if (current.Any(job => !reviewed.TryGetValue(job.State!.Id, out var shown)
                    || shown.Kind != job.State.Kind || shown.Title != job.State.Title)
                || _auxiliary && (!plan.HasAuxiliary || plan.AuxiliaryVersion != _auxiliaryVersion))
                throw Blocked("Background.Stop.PlanChanged");
            _emergencyStopping = true;
            // Capture the source together with the reviewed lease, never look it up after releasing the gate.
            return new(this, current, _auxiliaryIdle.Task, _auxiliaryCancellation, _restoring.ToArray());
        }
    }
    internal sealed class EmergencyLease(BackgroundOperationController owner, BackgroundOperationExecution[] jobs,
        Task auxiliaryIdle, CancellationTokenSource? auxiliaryCancellation,
        KeyValuePair<CancellationTokenSource, Task>[] restoring) : IDisposable
    {
        private bool _mutated, _complete;
        internal Task RequestAsync()
        {
            _mutated = true;
            var auxiliary = auxiliaryCancellation == null ? Task.CompletedTask : CancelSourceAsync(auxiliaryCancellation);
            return Task.WhenAll(jobs.Select(job => job.RequestEmergencyStopAsync())
                .Concat(restoring.Select(pair => CancelSourceAsync(pair.Key))).Append(auxiliary));
        }
        private static Task CancelSourceAsync(CancellationTokenSource source)
        {
            try { return source.CancelAsync(); }
            catch (ObjectDisposedException) { return Task.CompletedTask; }
        }
        internal Task IdleAsync() => Task.WhenAll(jobs.Select(job => job.WaitForIdleAsync()).Append(auxiliaryIdle).Concat(restoring.Select(pair => pair.Value)));
        internal void Complete()
        {
            Exception? failure = null;
            foreach (var job in jobs)
            {
                try { job.ConfirmEmergencyStop(); }
                catch (Exception error)
                {
                    failure ??= error;
                    OwnedProcessRegistry.Log("stop_checkpoint_unconfirmed", job.State?.Kind ?? "Application",
                        detail: $"{job.State?.Id} {error.GetType().Name}");
                }
            }
            lock (owner._gate)
            {
                _complete = jobs.All(job => !job.HasPending || job.StopCheckpointProtected);
                if (owner._selected is { } selected && !owner.Visible(selected))
                    owner._selected = owner._jobs.Values.LastOrDefault(owner.Visible);
            }
            if (failure is not null) throw failure;
        }
        public void Dispose()
        {
            lock (owner._gate) { owner._emergencyStopping = false; if (_mutated) owner._emergencyFailed = !_complete; }
            owner.Notify();
        }
    }
}
