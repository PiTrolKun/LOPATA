using System.IO;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Reports;

namespace AIHub.Controls;

/// <summary>One current playback binding. Missing analysis joins the application's durable operation gate.</summary>
public sealed partial class MusicLyricsPlaybackController : IDisposable
{
    private readonly MusicWorkspaceControl _view;
    private readonly MusicGenerationJobs _jobs;
    private readonly IMusicLyricsSynchronization _sync;
    private readonly BackgroundOperationController? _background;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<string> _attempted = [];
    private CancellationTokenSource? _reading;
    private MusicTimedLyrics? _timing;
    private MusicKaraokeText? _karaokeText;
    private MusicTrack? _selection;
    private long _selectionRevision;
    private bool _enabled, _disposed, _syncing, _deferred, _reviewing;
    private Func<string, string> _l = key => key;

    public MusicLyricsPlaybackController(MusicWorkspaceControl view, MusicGenerationJobs jobs, IMusicLyricsSynchronization? synchronize = null)
    {
        _view = view; _jobs = jobs; _sync = synchronize ?? new MusicLyricsSynchronization(jobs); _background = ApplicationBackgroundOperations.Current;
        _sync.Log += view.Status.AppendLog;
        view.Player.TrackChanged += TrackSelected;
        view.Player.PositionChanged += Refresh;
        view.Player.PlaybackSeeked += FollowPlayback;
        view.Editor.LyricsChanged += TextChanged;
        view.Projects.LyricsContextChanged += RebuildKaraoke;
        view.Player.KaraokeModeChanged += ApplyKaraokeMode;
        view.Editor.ResultMenuOpening += FillReviewMenu;
        view.Player.ReadLyricsForExportAsync = ReadForExportAsync;
        if (_background is not null) _background.Changed += BackgroundChanged;
    }

    public void Configure(Func<string, string> localize)
    {
        _l = localize; _enabled = true;
        if (_view.Player.CurrentTrack is { } selected) ReadSelected(selected);
    }
    public void Localize(Func<string, string> localize) => _l = localize;

    public void GenerationCanceled(MusicGenerationJob job)
    {
        for (var index = 0; index < job.Variants.Length; index++) _attempted.Add(job.Id + ":" + index);
        if (_selection?.JobId == job.Id) _deferred = false;
    }

    private void TrackSelected(MusicTrack? track)
    {
        _view.Editor.ResumePlaybackFollow();
        // Programmatic delivery, including a delayed Flash preview handoff, is part of
        // the existing attempt. An explicit selection may still request a fresh analysis.
        if (track is not null && !_view.Tracks.IsDelivering) _attempted.Remove(Key(track));
        _selectionRevision++;
        _selection = track; _timing = null; _deferred = false;
        RebuildKaraoke();
        _view.Editor.ClearPlaybackHighlight();
        _reading?.Cancel(); _reading?.Dispose(); _reading = null;
        if (track is not null) ReadSelected(track);
    }

    private void ReadSelected(MusicTrack track)
    {
        if (_disposed) return;
        // Refreshing a cache must not erase a verified clock while another operation finishes.
        _selection = track;
        if (!track.IsExample && track.JobId is not null && _timing is null)
            _view.Player.SetLyricsPreparation(track, pending: true);
        _reading?.Cancel(); _reading?.Dispose();
        _reading = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, ApplicationBackgroundOperations.ExitToken);
        _ = ReadSelectionAsync(track, _selectionRevision, _reading.Token);
    }

    private async Task ReadSelectionAsync(MusicTrack track, long revision, CancellationToken token)
    {
        if (track.IsExample || track.JobId is null || track.Path is null) return;
        try {
            var (timing, readiness, needsLyrics) = await Task.Run(async () => {
                var job = _jobs.Load(track.JobId);
                if (track.Variant < 0 || track.Variant >= job.Variants.Length) throw new InvalidDataException("Unknown playback variant.");
                var primary = string.Equals(track.Path, job.Variants[track.Variant].ResultPath, StringComparison.OrdinalIgnoreCase);
                var result = primary ? await _sync.ReadAsync(job, track.Variant, token) : await _sync.ReadAdditionalAsync(job, track.Variant, token);
                var fresh = _jobs.Load(job.Id);
                await MusicLyricsSynchronization.VerifyTrackAsync(fresh, track.Variant, track.Path, token);
                return (result, fresh.Variants[track.Variant].KaraokeReadiness,
                    fresh.Wishes?.Instrumental != true && !string.IsNullOrWhiteSpace(fresh.Lyrics));
            }, token);
            token.ThrowIfCancellationRequested();
            if (_view.Dispatcher.HasShutdownStarted) return;
            await _view.Dispatcher.InvokeAsync(() => {
                if (_disposed || token.IsCancellationRequested || revision != _selectionRevision || _selection != track) return;
                _timing = timing; if (timing is not null) _deferred = false;
                RebuildKaraoke();
                if (timing is not null || !needsLyrics)
                    _view.Player.SetLyricsPreparation(track, pending: false, unavailable: needsLyrics && timing?.HasPlaybackTiming != true);
                if (readiness == MusicKaraokeReadiness.Unavailable || timing is not null && readiness == MusicKaraokeReadiness.Ready)
                    _view.Tracks.RefreshKaraokeReadiness(track.JobId, track.Variant, readiness.Value);
                // A legacy unavailable flag must not veto a repaired/new provider; its durable negative cache governs retries.
                if (needsLyrics && _enabled && (timing is null ||
                        (!timing.HasPlaybackTiming || MusicLyricsSynchronization.NeedsUpgrade(timing)) && !_attempted.Contains(Key(track))))
                    RequestAnalysis(track);
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) {
            if (!_view.Dispatcher.HasShutdownStarted) await _view.Dispatcher.InvokeAsync(() => {
                if (!_disposed && !token.IsCancellationRequested && revision == _selectionRevision && _selection == track) {
                    _timing = null;
                    RebuildKaraoke();
                    _view.Editor.ClearPlaybackHighlight();
                    _view.Player.SetLyricsPreparation(track, pending: false, unavailable: true);
                    _view.Status.AppendLog(_l("Music.LyricsSync.Unavailable") + " " + error.Message);
                }
            });
        }
    }

    private void RequestAnalysis(MusicTrack track)
    {
        if (_disposed || !_enabled || track.JobId is null) return;
        if (_attempted.Contains(Key(track))) {
            // A deliberate pause or unresolved retirement is still pending, not a completed refusal.
            var state = _background?.State;
            if (_background?.HasPending == true && state?.Kind == MusicLyricsSynchronization.BackgroundKind &&
                state.Project == track.JobId) { _deferred = true; return; }
            _deferred = false;
            _view.Player.SetLyricsPreparation(track, pending: false, unavailable: true);
            return;
        }
        if (_syncing || _background?.IsRunning == true || _background?.BlocksNewWork == true || _background?.HasPending == true)
        { _deferred = true; return; }
        _deferred = false; _ = AnalyzeSelectedAsync(track);
    }

    internal Task SynchronizeForResingAsync(MusicTrack track, CancellationToken token) =>
        AnalyzeSelectedAsync(track, token: token);

    private async Task AnalyzeSelectedAsync(MusicTrack track, BackgroundOperationState? restored = null, CancellationToken token = default)
    {
        if (_syncing || track.JobId is null) return;
        _syncing = true; _attempted.Add(Key(track));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        var operation = _view.Status.Telemetry.Begin();
        try {
            await ApplicationBackgroundOperations.RunAsync(MusicLyricsSynchronization.BackgroundKind,
                _l("Music.LyricsSync.Title") + ": " + track.Title, track.JobId,
                new { JobId = track.JobId, Variant = track.Variant }, async attempt => {
                    _view.Status.Telemetry.Report(operation, MusicGenerationStage.Synchronizing);
                    var timing = await SynchronizeSelectedAsync(track, attempt);
                    if (ApplicationBackgroundOperations.Current is { IsInOperationScope: true } controller)
                        controller.SaveCheckpoint(new { JobId = track.JobId, Variant = track.Variant, AnalysisFinished = true });
                    return timing;
                }, lifetime.Token, restored);
            _view.Status.Telemetry.Report(operation, MusicGenerationStage.Completed);
        }
        catch (OperationCanceledException) { _view.Status.Telemetry.Report(operation,
            ApplicationBackgroundOperations.ExitToken.IsCancellationRequested ? MusicGenerationStage.Paused : MusicGenerationStage.Cancelled); }
        catch (Exception error) {
            _view.Status.Telemetry.Report(operation, MusicGenerationStage.Error);
            if (!_disposed) _view.Status.AppendLog(_l("Music.LyricsSync.Unavailable") + " " + error.Message);
            OwnedProcessRegistry.Log("music_lyrics_sync_failed", "Music.LyricsAlignment", detail: error.GetType().Name);
        }
        finally {
            _syncing = false;
            if (!_disposed && _selection is { } current) {
                if (Key(current) == Key(track)) ReadSelected(current);
                else if (_deferred) RequestAnalysis(current);
            }
        }
    }

    private async Task<MusicTimedLyrics?> SynchronizeSelectedAsync(MusicTrack track, CancellationToken token)
    {
        using var scope = ReportEvents.EnterLyricsSync(track.Variant);
        bool? synchronized = null;
        try {
            var timing = await Task.Run(() => _sync.SynchronizeAsync(track.JobId!, track.Variant, token), token);
            token.ThrowIfCancellationRequested();
            synchronized = timing?.HasPlaybackTiming == true;
            if (!synchronized.Value) {
                var job = _jobs.Load(track.JobId!);
                if (job.Wishes?.Instrumental != true && !string.IsNullOrWhiteSpace(job.Lyrics))
                    ReportEvents.LyricsSyncFailed(track.Variant);
            }
            return timing;
        }
        // Cancellation keeps pause/exit semantics. Registry retirement failures are AggregateException and cannot release the gate.
        catch (Exception error) when (error is not OperationCanceledException and not AggregateException) {
            token.ThrowIfCancellationRequested();
            ReportEvents.LyricsSyncFailed(track.Variant, error);
            await ApplicationBackgroundOperations.RetireModelsAsync();
            token.ThrowIfCancellationRequested();
            OwnedProcessRegistry.Log("music_lyrics_sync_failed", "Music.LyricsAlignment", detail: error.GetType().Name);
            var verified = false;
            try {
                var fresh = _jobs.Load(track.JobId!);
                if (track.Variant < 0 || track.Variant >= fresh.Variants.Length) throw new InvalidDataException("Unknown playback variant.");
                await MusicLyricsSynchronization.VerifyTrackAsync(fresh, track.Variant, fresh.Variants[track.Variant].ResultPath, token);
                verified = true;
            }
            catch (Exception receiptError) when (receiptError is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException) {
                // A damaged source is not an unresolved model operation; reject timing without rewriting its receipt/readiness.
                _view.Status.AppendLog(_l("Music.LyricsSync.Unavailable") + " " + receiptError.Message);
            }
            token.ThrowIfCancellationRequested();
            var cached = verified ? await _sync.ReadAsync(_jobs.Load(track.JobId!), track.Variant, token) : null;
            token.ThrowIfCancellationRequested();
            if (verified) {
                var readiness = cached?.HasPlaybackTiming == true ? MusicKaraokeReadiness.Ready : MusicKaraokeReadiness.Unavailable;
                _jobs.SetKaraokeReadiness(track.JobId!, track.Variant, readiness);
                if (!_view.Dispatcher.HasShutdownStarted) await _view.Dispatcher.InvokeAsync(() => {
                    if (!_disposed) _view.Tracks.RefreshKaraokeReadiness(track.JobId!, track.Variant, readiness);
                });
            }
            synchronized = cached?.HasPlaybackTiming == true;
            if (!synchronized.Value) _view.Status.AppendLog(_l("Music.LyricsSync.Unavailable") + " " + error.Message);
            return cached;
        }
        finally { ReportEvents.LyricsSyncFinished(track.Variant, synchronized); }
    }

    public async Task SynchronizeGeneratedAsync(MusicGenerationJob job, int index, CancellationToken token)
    {
        if (!_enabled) { _jobs.SetKaraokeReadiness(job.Id, index, MusicKaraokeReadiness.Unavailable); return; }
        try {
            token.ThrowIfCancellationRequested();
            if (job.Wishes?.Instrumental == true || string.IsNullOrWhiteSpace(job.Lyrics)) {
                _jobs.SetKaraokeReadiness(job.Id, index, MusicKaraokeReadiness.Ready); return;
            }
            _view.Status.AppendLog(_l("Music.LyricsSync.Title"));
            var ready = await Task.Run(() => MusicGenerationRunner.PrepareKaraokeAsync(_jobs, _sync, job, index, token), token);
            if (!ready) _view.Status.AppendLog(_l("Music.LyricsSync.Unavailable"));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) {
            token.ThrowIfCancellationRequested();
            _jobs.SetKaraokeReadiness(job.Id, index, MusicKaraokeReadiness.Unavailable);
            _view.Status.AppendLog(_l("Music.LyricsSync.Unavailable") + " " + error.Message);
            OwnedProcessRegistry.Log("music_lyrics_sync_failed", "Music.LyricsAlignment", detail: error.GetType().Name);
        }
        finally {
            await _view.Dispatcher.InvokeAsync(() => {
                _attempted.Add(job.Id + ":" + index);
                if (!_disposed && _selection is { } track && track.JobId == job.Id && track.Variant == index) ReadSelected(track);
            });
        }
    }

    public Task ResumeAsync(BackgroundOperationState state, CancellationToken token)
    {
        if (state.Kind != MusicLyricsSynchronization.BackgroundKind) throw new InvalidDataException("Unexpected lyrics operation.");
        var jobId = state.Input.GetProperty("JobId").GetString() ?? throw new InvalidDataException("Missing lyrics job.");
        var index = state.Input.GetProperty("Variant").GetInt32();
        var job = _jobs.Load(jobId);
        if (index < 0 || index >= job.Variants.Length || !job.Variants[index].Completed) throw new InvalidDataException("Missing completed music variant.");
        return AnalyzeSelectedAsync(MusicGenerationJobs.Track(job, job.Variants[index], index), state, token);
    }

    private static string Key(MusicTrack track) => track.JobId + ":" + track.Variant;
    private void TextChanged(object? sender, EventArgs args) => RebuildKaraoke();
    private void FollowPlayback() { _view.Editor.ResumePlaybackFollow(); Refresh(); }
    private void BackgroundChanged()
    {
        if (_disposed || _view.Dispatcher.HasShutdownStarted) return;
        _view.Dispatcher.BeginInvoke(() => {
            if (_disposed) return;
            Refresh();
            if (_deferred && _background?.IsRunning != true && _background?.BlocksNewWork != true
                && _background?.HasPending != true && _selection is { } track)
                ReadSelected(track);
        });
    }
    private void Refresh()
    {
        if (_disposed) return;
        if (!_view.Player.CanHighlightPlayback) { _view.Editor.ClearPlaybackHighlight(); return; }
        var seconds = _view.Player.PlaybackPosition.TotalSeconds;
        var playing = _view.Player.IsPlaying;
        var cue = _karaokeText?.At(seconds);
        if (_view.Player.KaraokeByResult)
            _view.Editor.SetResultHighlight(cue?.Result, playing);
        else
        {
            var range = cue?.Intent;
            if (cue?.Mark is null && range is null && _timing is { } timing && _view.Player.CurrentTrack is { } track)
                range = MusicLyricsPlaybackBinding.TryGetRange(timing, track, _view.Editor.Lyrics, seconds);
            _view.Editor.SetIntentHighlight(range, cue?.Mark, playing);
        }
    }

    internal string? ResultLyrics => _view.Player.CanUseResultLyrics && _selection == _view.Player.CurrentTrack
        ? _karaokeText?.Text : null;

    private void RebuildKaraoke()
    {
        if (_disposed) return;
        _karaokeText = null;
        if (_timing is { } timing && _selection is { } track && track.JobId == timing.JobId && track.Variant == timing.Variant)
        {
            var editor = _view.Editor.Lyrics;
            var draft = MusicTimedLyrics.Normalize(editor);
            var project = _view.Projects.Current;
            var bindsDraft = draft == timing.SourceLyrics || timing.ProjectId == project.Id &&
                project.Steps.Any(step => step.JobId == timing.JobId && step.Number == timing.ProjectStep &&
                    MusicTimedLyrics.Normalize(step.Snapshot.Lyrics) == draft);
            try { _karaokeText = MusicKaraokeText.Build(timing, editor, bindsDraft); }
            catch (InvalidDataException) { /* Existing authored karaoke remains usable for oversize lyrics. */ }
        }
        _view.Player.SetKaraokeAvailability(_karaokeText is not null, _karaokeText?.Cues.Any(cue => cue.Line.IsSpoken) == true,
            _karaokeText?.MostSungLinesChanged() == true);
        ApplyKaraokeMode();
    }

    private void ApplyKaraokeMode()
    {
        if (_disposed) return;
        var result = _view.Player.KaraokeByResult;
        int[] marks = result || _karaokeText is null ? [] :
            _karaokeText.Cues.Where(cue => cue.Mark.HasValue).Select(cue => cue.Mark!.Value).Distinct().ToArray();
        _view.Editor.ShowKaraoke(result ? _karaokeText : null, marks);
        Refresh();
    }

    private void PlayPerformedLine(MusicPerformedLine line)
    {
        if (line.StartSeconds is { } start && _timing?.Performance?.Entries.Contains(line) == true)
            _view.Player.PlayLyricRange(start, line.EndSeconds);
    }

    private void ConfirmPerformedLine(MusicPerformedLine line) =>
        _ = SaveReviewAsync(line, line with { Kind = MusicPerformedLine.Addition });

    private void MarkVocalEvent(MusicPerformedLine? line, string name, double seconds)
    {
        var start = line?.StartSeconds ?? seconds;
        _ = SaveReviewAsync(line, new("[" + name + "]", start, line?.EndSeconds, MusicPerformedLine.VocalEvent));
    }

    private async Task SaveReviewAsync(MusicPerformedLine? previous, MusicPerformedLine replacement)
    {
        if (_reviewing || _disposed || _selection is not { JobId: { } id, Path: { } path } track ||
            track != _view.Player.CurrentTrack || _timing?.Performance is not { } take) return;
        if (previous is not null && (previous.Kind != MusicPerformedLine.Candidate || !take.Entries.Contains(previous))) return;
        var selectedTiming = _timing;
        var revision = _selectionRevision;
        _reviewing = true;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, ApplicationBackgroundOperations.ExitToken);
        try
        {
            var job = _jobs.Load(id);
            var additional = string.Equals(path, job.Variants[track.Variant].AdditionalPath, StringComparison.OrdinalIgnoreCase);
            await MusicLyricsSynchronization.VerifyTrackAsync(job, track.Variant, path, lifetime.Token);
            var store = new MusicLyricsTimingStore(_jobs);
            var primary = await store.ReadAsync(job, track.Variant, lifetime.Token);
            if (primary?.Performance is not { } performance) return;
            var offset = additional ? selectedTiming.Clock?.OffsetSeconds ?? throw new InvalidDataException("Missing playback clock.") : 0;
            var entries = performance.Entries.ToList();
            var mapped = new MusicLyricsPerformance([replacement]).Shift(-offset, primary.DurationSeconds).Entries.SingleOrDefault()
                ?? throw new InvalidDataException("The selected time is outside the song.");
            if (previous is null) entries.Add(mapped);
            else
            {
                var matches = entries.Select((line, index) => (line, index)).Where(item =>
                    item.line.Kind == previous.Kind && item.line.Text == previous.Text &&
                    item.line.StartSeconds + offset == previous.StartSeconds && item.line.EndSeconds + offset == previous.EndSeconds).ToArray();
                if (matches.Length != 1) return;
                entries[matches[0].index] = mapped;
            }
            var timing = primary with { Performance = performance with { Entries = entries.OrderBy(item => item.StartSeconds ?? double.PositiveInfinity).ToArray() } };
            await store.SaveAnalysisAsync(id, track.Variant, timing, additional: false, lifetime.Token);
            if (timing.HasPlaybackTiming)
            {
                _jobs.SetKaraokeReadiness(id, track.Variant, MusicKaraokeReadiness.Ready);
                if (!_disposed) _view.Tracks.RefreshKaraokeReadiness(id, track.Variant, MusicKaraokeReadiness.Ready);
            }
            if (!_disposed && _selection == track && revision == _selectionRevision) ReadSelected(track);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            if (!_disposed) _view.Status.AppendLog(_l("Music.LyricsPerformance.SaveError") + " " + error.Message);
        }
        finally { _reviewing = false; }
    }

    private async Task<MusicTimedLyrics?> ReadForExportAsync(MusicTrack track, CancellationToken token)
    {
        if (track.JobId is null || track.Path is null || track.IsExample) return null;
        var job = _jobs.Load(track.JobId);
        await MusicLyricsSynchronization.VerifyTrackAsync(job, track.Variant, track.Path, token);
        return string.Equals(track.Path, job.Variants[track.Variant].ResultPath, StringComparison.OrdinalIgnoreCase)
            ? await _sync.ReadAsync(job, track.Variant, token) : await _sync.ReadAdditionalAsync(job, track.Variant, token);
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true; _lifetime.Cancel(); _reading?.Cancel(); _reading?.Dispose(); _lifetime.Dispose();
        _view.Player.TrackChanged -= TrackSelected; _view.Player.PositionChanged -= Refresh;
        _view.Player.PlaybackSeeked -= FollowPlayback;
        _view.Editor.LyricsChanged -= TextChanged; _view.Projects.LyricsContextChanged -= RebuildKaraoke;
        _view.Player.KaraokeModeChanged -= ApplyKaraokeMode;
        _view.Editor.ResultMenuOpening -= FillReviewMenu;
        _view.Player.ReadLyricsForExportAsync = null;
        if (_background is not null) _background.Changed -= BackgroundChanged;
        _sync.Log -= _view.Status.AppendLog; _view.Editor.ClearPlaybackHighlight();
    }
}
