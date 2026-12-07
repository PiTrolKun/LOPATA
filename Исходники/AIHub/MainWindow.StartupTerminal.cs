using System.Diagnostics;
using System.Windows;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub;

public partial class MainWindow
{
    private Task? _startupArchive;
    private Task? _startupCatalog;
    private Task? _startupProfile;
    private Task? _startupPassport;
    private Task<bool>? _startupReadiness;
    private int _archiveRevision;
    private bool _startupTerminalRunning;
    private readonly Dictionary<string, StartupStepState> _startupStates = new(StringComparer.Ordinal);

    private void InitializeStartupTerminal()
    {
        StartupTerminal.Configure(L);
        StartupTerminal.ApplyTheme(_isDarkTheme);
        StartupTerminal.RetryRequested += async (_, _) =>
        {
            if (_firstLaunch?.Phase == "download") await RunFirstLaunchDownloadsAsync();
            else await RetryStartupReadinessAsync();
        };
        StartupTerminal.ContinueRequested += (_, _) =>
        {
            if (_firstLaunchDownloading && _firstLaunchCancellation is { } cancellation) cancellation.Cancel();
            else if (_firstLaunch?.Phase == "download") FinishFirstLaunch(keepDownload: true);
            else ShowStartupWorkspace();
        };
        _startupTerminalRunning = true;
        PrimaryActionButton.IsEnabled = false;
        ReconfigureButton.IsEnabled = false;
        if (ApplicationUpdateStartup.LaunchedByUpdater)
            StartupReport("Launcher", StartupStepState.Completed, 100, "LauncherFinished");
        StartupReport("Window", StartupStepState.Running, 50, "WindowReady");
        StartupReport("Storage", _storageConfigurationError is null ? StartupStepState.Completed : StartupStepState.Failed, 0,
            "StorageRead", _storageSettings.Models.Locations.Count, _storageSettings.Results.Locations.Count,
            _storageConfigurationError is null ? L("Startup.Terminal.StorageAvailable") : SetupConfigurationMessage() ?? "");
        foreach (var (id, description) in new[]
        {
            ("Engines", "EnginesWaiting"), ("Passport", "PassportWaiting"), ("Archive", "ArchiveWaiting"),
            ("Models", "ModelsWaiting"), ("Hardware", "HardwareWaiting"), ("Voice", "VoiceWaiting"),
            ("Recovery", "ReadinessWaiting"), ("ImageRecovery", "ReadinessWaiting"), ("Integration", "ReadinessWaiting"),
            ("Dictation", "ReadinessWaiting"), ("Updates", "ReadinessWaiting")
        })
            StartupReport(id, StartupStepState.Waiting, 0, description);
        ContentRendered += FirstStartupFrameRendered;
    }

    private void FirstStartupFrameRendered(object? sender, EventArgs e)
    {
        ContentRendered -= FirstStartupFrameRendered;
        StartupReport("Window", StartupStepState.Completed, 100, "WindowRendered");
        OwnedProcessRegistry.Log("startup_first_frame", "Application");
    }

    private void StartupReport(string id, StartupStepState state, int percent, string detail, params object[] args)
    {
        if (_processShutdownPending || _processShutdownComplete || Dispatcher.HasShutdownStarted) return;
        _startupStates.TryGetValue(id, out var previous);
        var transition = !_startupStates.ContainsKey(id) || previous != state;
        _startupStates[id] = state;
        if (state == StartupStepState.Completed) percent = 100;
        var text = args.Length == 0 ? L("Startup.Terminal." + detail) : LF("Startup.Terminal." + detail, args);
        StartupTerminal.Report(id, state, percent, text);
        if (transition)
            OwnedProcessRegistry.Log("startup_step", id, detail: $"{state} {percent}%");
    }

    private async Task TrackStartupStepAsync(string id, string start, Func<Task> action, string end)
    {
        StartupReport(id, StartupStepState.Running, 0, start);
        var clock = Stopwatch.StartNew();
        try
        {
            await action();
            StartupReport(id, StartupStepState.Completed, 100, end, clock.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested || _updateLifetime.IsCancellationRequested)
        {
            StartupReport(id, StartupStepState.Cancelled, 0, "Cancelled");
        }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("startup_step_failed", id, detail: error.GetType().Name);
            StartupReport(id, StartupStepState.Failed, 0, "OperationFailed", error.GetType().Name);
        }
    }

    private Task TrackStartupCatalogAsync()
    {
        StartupReport("Catalog", StartupStepState.Running, 0, "CatalogChecking");
        return RefreshModelCatalogOnStartupAsync();
    }

    private Task TrackStartupDictationAsync()
    {
        if (!_appSettings.Dictation.Prewarm || !Services.Dictation.DictationComponents.IsInstalled(_componentManager)
            || !Services.Dictation.DictationComponents.HasAcknowledgement)
        {
            StartupReport("Dictation", StartupStepState.Skipped, 0, "DictationSkipped");
            return Task.CompletedTask;
        }
        return TrackStartupStepAsync("Dictation", "DictationWarming", () => PrepareDictationAsync(false), "DictationFinished");
    }

    private async Task<bool> PrepareStartupReadinessAsync()
    {
        var passport = _startupPassport ??= LoadStartupPassportAsync();
        StartupReport("Engines", StartupStepState.Running, 0, "EnginesChecking");
        try
        {
            await InitializeEngineSetsAsync(new Progress<EngineSetStartupProgress>(update =>
            {
                if (_startupStates.GetValueOrDefault("Engines") != StartupStepState.Running) return;
                StartupReport("Engines", StartupStepState.Running, update.Percent, update.CheckingIntegrity
                    ? "EnginesIntegrity" : "EnginesFiles", update.Id, update.CheckedFiles, update.TotalFiles);
            }));
            var active = EngineSetService.Shared.GetState().ActiveId;
            StartupReport("Engines", StartupStepState.Completed, 100, "EnginesSelected", active);
            await passport;
            if (_backgroundLifetime.IsCancellationRequested) return false;
            StartupReport("Voice", StartupStepState.Skipped, 0, "ScenarioPreparation");
            StartupReport("Models", StartupStepState.Skipped, 0, "ScenarioPreparation");
            StartupReport("Hardware", StartupStepState.Skipped, 0, "ScenarioPreparation");
            return true;
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested)
        {
            StartupReport("Engines", StartupStepState.Cancelled, 0, "Cancelled");
            return false;
        }
        catch (Exception error)
        {
            if (!_engineSetsInitialized)
            {
                EngineSetFailure(error);
                StartupReport("Engines", StartupStepState.Failed, 0, "EnginesFailed", error.GetType().Name);
                StartupReport("Models", StartupStepState.Skipped, 0, "EnginesRequired");
                StartupReport("Hardware", StartupStepState.Skipped, 0, "EnginesRequired");
                StartupReport("Voice", StartupStepState.Skipped, 0, "EnginesRequired");
                StatusText.Text = L("Startup.Terminal.EngineRetry");
            }
            else
            {
                OwnedProcessRegistry.Log("startup_step_failed", "Models", detail: error.GetType().Name);
                StartupReport("Models", StartupStepState.Failed, 0, "OperationFailed", error.GetType().Name);
                StartupReport("Hardware", StartupStepState.Skipped, 0, "ModelsDeferred");
            }
            await passport;
            return false;
        }
    }

    private async Task RetryStartupReadinessAsync()
    {
        if (_startupReadiness is { IsCompleted: false }) return;
        PrimaryActionButton.IsEnabled = false;
        try
        {
            if (_applicationStartupTask is { } pending) await pending;
            if (_engineSetsInitialized || _backgroundLifetime.IsCancellationRequested) return;
            StartupTerminal.Visibility = Visibility.Visible;
            ApplicationWorkspace.Visibility = Visibility.Collapsed;
            _startupTerminalRunning = true;
            StartupTerminal.ShowSummary("Startup.Terminal.Preparing");
            _applicationStartupTask = null;
            await EnsureApplicationStartupAsync();
        }
        finally
        {
            if (!_backgroundLifetime.IsCancellationRequested && ApplicationWorkspace.Visibility == Visibility.Visible)
                PrimaryActionButton.IsEnabled = true;
        }
    }

    private async Task LoadStartupPassportAsync()
    {
        var fullAudit = ComponentAudit.Enabled;
        StartupReport("Passport", StartupStepState.Running, 0, fullAudit ? "PassportScan" : "PassportRead");
        var clock = Stopwatch.StartNew();
        OwnedProcessRegistry.Log("startup_check_started", "ComputerPassport");
        try
        {
            var progress = new Progress<PassportStartupProgress>(snapshot =>
            {
                if (_startupStates.GetValueOrDefault("Passport") == StartupStepState.Running)
                    StartupReport("Passport", StartupStepState.Running, snapshot.Percent, snapshot.DetailKey, snapshot.Arguments);
            });
            var passport = await Task.Run(() => _computerPassportService.ForStartup(fullAudit, progress), _backgroundLifetime.Token);
            if (_backgroundLifetime.IsCancellationRequested) return;
            _lastPassport = passport;
            SavePassportState(passport);
            UpdateComputerPassportStep(passport);
            if (WelcomePage.Visibility == Visibility.Visible) UpdateWelcomeStatus();
            StartupReport("Passport", StartupStepState.Completed, 100, "PassportFinished", passport.CpuName,
                passport.LogicalProcessorCount, FormatGbForText(passport.RamTotalGb), passport.Gpus.Count, passport.Drives.Count,
                clock.ElapsedMilliseconds);
            OwnedProcessRegistry.Log("startup_check_finished", "ComputerPassport", detail: $"elapsedMs={clock.ElapsedMilliseconds}");
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested)
        {
            StartupReport("Passport", StartupStepState.Cancelled, 0, "Cancelled");
        }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("startup_step_failed", "ComputerPassport", detail: error.GetType().Name);
            StartupReport("Passport", StartupStepState.Failed, 0, "PassportFailed", error.GetType().Name);
            StatusText.Text = L("Status.PassportMissing");
        }
        finally { if (!_backgroundLifetime.IsCancellationRequested) ReconfigureButton.IsEnabled = true; }
    }

    private async Task<bool> PrepareStartupVoiceAsync()
    {
        if (!IsVisible || App.SafeCrashRecoveryLaunch || !IslandRuntime.IsAvailable)
        {
            StartupReport("Voice", StartupStepState.Skipped, 0, "VoiceSkipped");
            return true;
        }
        StartupReport("Voice", StartupStepState.Running, 0, "VoiceChecking");
        var ready = await EnsureIslandMusicVoiceAsync();
        StartupReport("Voice", ready ? StartupStepState.Completed : StartupStepState.Failed, 0,
            ready ? "VoiceFinished" : "VoiceFailed");
        return ready;
    }

    private async Task LoadStartupArchiveAsync()
    {
        var revision = _archiveRevision;
        var settings = new StorageSettings
        {
            Models = SnapshotStorageCategory(_storageSettings.Models),
            Results = SnapshotStorageCategory(_storageSettings.Results)
        };
        StartupReport("Archive", StartupStepState.Running, 0, "ArchiveReading",
            ScenarioSessionArchiveService.GetProjectsRoot(settings));
        var clock = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<SessionArchiveProgress>(update =>
            {
                if (_startupStates.GetValueOrDefault("Archive") == StartupStepState.Running)
                    StartupReport("Archive", StartupStepState.Running,
                        update.Total == 0 ? 0 : 80 * update.Processed / update.Total,
                        "ArchiveCounting", update.Processed, update.Total, update.Loaded);
            });
            var (sessions, missing) = await Task.Run(() =>
            {
                var sessions = _sessionArchiveService.LoadAll(settings, progress, _backgroundLifetime.Token);
                var lookup = new SessionExecutorLookup(() => _choiceModelDiscoveryService.Discover(settings));
                var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var session in sessions)
                {
                    _backgroundLifetime.Token.ThrowIfCancellationRequested();
                    if (HasExecutorSelection(session) && lookup.Find(session) is null)
                        missing.Add(session.SessionId);
                }
                return (sessions, missing);
            }, _backgroundLifetime.Token);
            if (_backgroundLifetime.IsCancellationRequested) return;
            StartupReport("Archive", StartupStepState.Running, 90, "ArchiveCards", sessions.Count);
            if (revision == _archiveRevision) ApplyPreviousSessions(sessions, missing);
            StartupReport("Archive", StartupStepState.Completed, 100, "ArchiveFinished", sessions.Count,
                sessions.Count(session => session.Status == ResumableSessionStatuses.Unavailable), missing.Count, clock.ElapsedMilliseconds);
            OwnedProcessRegistry.Log("startup_archive_ready", "Application", detail: $"elapsedMs={clock.ElapsedMilliseconds}");
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested)
        {
            StartupReport("Archive", StartupStepState.Cancelled, 0, "Cancelled");
        }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("startup_step_failed", "Archive", detail: error.GetType().Name);
            StartupReport("Archive", StartupStepState.Failed, 0, "ArchiveFailed", error.GetType().Name);
        }
    }

    private static StorageCategorySettings SnapshotStorageCategory(StorageCategorySettings source) => new()
    {
        TotalLimitGb = source.TotalLimitGb,
        AllowTemporaryOverflow = source.AllowTemporaryOverflow,
        TemporaryOverflowGb = source.TemporaryOverflowGb,
        Locations = source.Locations.Select(location => new StorageLocationSettings
        {
            Path = location.Path,
            LimitGb = location.LimitGb
        }).ToList()
    };

    private void SkipUnavailableStartupOperations()
    {
        foreach (var id in new[] { "Recovery", "ImageRecovery", "Integration", "Dictation", "Updates" })
            StartupReport(id, StartupStepState.Skipped, 0, "EnginesRequired");
    }

    private void FinishStartupTerminal()
    {
        if (Dispatcher.HasShutdownStarted || _processShutdownPending || _processShutdownComplete) return;
        foreach (var item in _startupStates.Where(item => item.Value is StartupStepState.Waiting or StartupStepState.Running).ToArray())
            StartupReport(item.Key, StartupStepState.Skipped, 0, "StepUnavailable");
        _startupTerminalRunning = false;
        var blocked = !_engineSetsInitialized && _startupStates.GetValueOrDefault("Engines") == StartupStepState.Failed;
        var summary = _startupStates.ContainsValue(StartupStepState.Failed)
            ? "Startup.Terminal.WithErrors" : "Startup.Terminal.Finished";
        StartupTerminal.ShowSummary(summary, offerRecovery: blocked);
        if (!blocked) ShowStartupWorkspace();
        OwnedProcessRegistry.Log("startup_terminal_finished", "Application");
    }

    private void ShowStartupWorkspace()
    {
        StartupTerminal.Visibility = Visibility.Collapsed;
        ApplicationWorkspace.Visibility = Visibility.Visible;
        PrimaryActionButton.IsEnabled = true;
        RouteAfterStartup();
        OwnedProcessRegistry.Log("startup_entry_enabled", "Application");
    }
}
