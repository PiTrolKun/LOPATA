using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.SongClip;
using AIHub.Services.ThrowingGames;

namespace AIHub;

public partial class MainWindow
{
    private BackgroundOperationController? _backgroundOperations;
    private readonly BackgroundResumeCountdown _backgroundCountdown = new();
    private readonly DispatcherTimer _backgroundTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _backgroundLifetime = new();
    private bool _backgroundCommandRunning;
    private Guid _shownBackgroundDiagnosis;
    private string? _videoRecoveryStatus;
    private bool _applicationReady;
    internal bool CanStartInTray => _applicationTray?.IsAvailable == true;
    internal void OpenFromSecondInstance() { CompleteApplicationStartup(); RestoreFromTray(); }

    private void InitializeBackgroundOperations()
    {
        _backgroundOperations = new(new(System.IO.Path.Combine(AppDataPaths.BaseDirectory, "Background", "operation.json")));
        ApplicationBackgroundOperations.Current = _backgroundOperations;
        InitializeEmergencyStop();
        ApplicationBackgroundOperations.ExitToken = _backgroundLifetime.Token;
        _backgroundOperations.Register(Controls.LiteraryStudioControl.BackgroundKind,
            (state, token) => LiteraryPage.ResumeBackgroundStudioAsync(state, token));
        _backgroundOperations.Register(Controls.LiteraryWorkspaceControl.MemoryBackgroundKind,
            (state, token) => LiteraryPage.ResumeBackgroundMemoryAsync(state, token));
        _backgroundOperations.Register(Controls.LiteraryImportControl.BackgroundKind,
            (state, token) => LiteraryPage.ResumeBackgroundImportAsync(state, token));
        RegisterImageBackgroundOperations();
        _backgroundOperations.Register(Services.ImageLayers.LayerAnalysisWork.Kind, ResumeImageLayerAnalysisAsync);
        RegisterSandboxBackgroundOperations();
        _backgroundOperations.Register(Services.NeuroConstructor.NeuroService.TrainingKind, Services.NeuroConstructor.NeuroService.RestoreAsync);
        _backgroundOperations.Register(Services.NeuroConstructor.NeuroService.PackageKindId, Services.NeuroConstructor.NeuroService.RestorePackageAsync);
        RegisterFinancialBackgroundOperation();
        RegisterImageGenerationBackgroundOperation();
        RegisterProfessionalImageBackgroundOperation();
        _backgroundOperations.Register(ThrowingGameExpansion.BackgroundKind,
            (state, token) => CreateThrowingGameExpansion().RestoreAsync(state, token));
        _backgroundOperations.Register(ThrowingGamePerspectiveWork.BackgroundKind,
            (state, token) => CreateThrowingGameExpansion().CreatePerspectiveWork().RestoreAsync(state, token));
        _backgroundOperations.Register(ThrowingGameProjectileTextureWork.BackgroundKind,
            (state, token) => CreateThrowingGameExpansion().CreateProjectileTextureWork().RestoreAsync(state, token));
        _backgroundOperations.Register(ThrowingGameRoundTargetImageWork.BackgroundKind,
            (state, token) => CreateThrowingGameExpansion().CreateRoundTargetImageWork().RestoreAsync(state, token));
        _backgroundOperations.Register(ThrowingGameRoundTargetImageWork.PartTextureKind,
            (state, token) => CreateThrowingGameExpansion().CreatePartTextureWork().RestoreAsync(state, token));
        _backgroundOperations.Register(ThrowingGameSideRepairWork.BackgroundKind,
            (state, token) => CreateThrowingGameExpansion().CreateSideRepairWork().RestoreAsync(state, token));
        _backgroundOperations.Register(ThrowingGameTerrainWork.BackgroundKind,
            (state, token) => new ThrowingGameTerrainWork().RestoreAsync(state, token));
        RegisterVectorBackgroundOperation();
        RegisterImageUtilityBackgroundOperation();
        RegisterRagBookBackgroundOperation();
        RegisterImageShellBackgroundOperation();
        RegisterLyricVideoBackgroundOperation();
        RegisterPhotoNarratorOperation();
        RegisterVideoEditorOperations();
        RegisterUpscaleOperations();
        RegisterVideoConverterOperation();
        RegisterVideoConceptBackgroundOperations();
        RegisterSongClipBackgroundOperations();
        _backgroundOperations.Register(Character3DWindow.JobKind, ResumeSceneJobAsync);
        _backgroundOperations.Register(ExternalSongPreparation.Kind, ExternalSongPreparation.RestoreAsync);
        _backgroundOperations.Register(Services.Shorts.ShortsJob.Kind, (state, token) => OpenShorts().ResumeAsync(state, token));
        _backgroundOperations.Register(Controls.CharacterCards.CharacterCardsControl.Kind,
            (state, token) => RevealCharacterCards().RestoreAsync(state, token));
        _backgroundOperations.Register(Controls.CharacterCards.CharacterCardsControl.WarmupKind,
            (state, token) => RevealCharacterCards().RestoreWarmupAsync(state, token));
        _backgroundOperations.Register(Controls.VisualScenario.VisualScenarioControl.DrawingKind,
            (state, token) => RevealVisualScenario().RestoreAsync(state, token));
        _backgroundOperations.Register(Services.VisualScenario.VisualAdvisor.ChatKind,
            (state, token) => RevealVisualScenario().RestoreAsync(state, token));
        _backgroundOperations.Register(Services.AnimatedAssets.AnimationModelService.OperationKind,
            (state, token) => ShowAnimatedAssets().RestoreOperationAsync(state, token));
        RegisterLetItOutBackgroundOperation();
        RegisterLivingArcadeBackgroundOperations();
        RegisterChatSpeech();
        _backgroundOperations.Register(Services.OneC.OneCWork.Kind,
            (state, token) => ScenarioNavigationPage.ShowOneC(this).ResumeAsync(state, token));
        _backgroundOperations.Register(Services.VisualConstructor.ConstructorGemmaWork.Kind, (state, token) =>
        {
            PrepareScenarioNavigation(ScenarioNavigationCatalog.VisualConstructor);
            ScenarioNavigationPage.ShowVisualConstructor();
            return ScenarioNavigationPage.VisualConstructorView!.ResumeGemmaAsync(state, token);
        });
        _backgroundOperations.Register(Services.VisualConstructor.ConstructorResearchWork.Kind, (state, token) =>
        {
            PrepareScenarioNavigation(ScenarioNavigationCatalog.VisualConstructor);
            ScenarioNavigationPage.ShowVisualConstructor();
            return ScenarioNavigationPage.VisualConstructorView!.ResumeResearcherAsync(state, token);
        });
        _backgroundOperations.Register(Services.GameSounds.GameSoundModelSession.Kind,
            (state, token) => ScenarioNavigationPage.RestoreGameSoundsAsync(this, () => _localizationService.CurrentLanguageCode, state, token));
        _backgroundOperations.Register(Services.SpeechAssets.SpeechAssetWork.Kind,
            (state, token) => ScenarioNavigationPage.ShowSpeechAssets(this).ResumeAsync(state, token));
        _backgroundOperations.Register(Services.OfficeReader.ReaderSpeechWork.Kind, (_, _) =>
            Task.FromException(new BackgroundOperationFailedException("Reader.Speech.Expired")));
        _backgroundOperations.Register(Services.OfficeReader.ReaderTranslationWork.Kind, (_, _) =>
            Task.FromException(new BackgroundOperationFailedException("Reader.Translation.Expired")));
        RegisterBookSmartBackgroundOperation();
        RegisterLyricLibraryBackgroundOperation();
        _backgroundOperations.Register(Services.VideoRepair.VideoRepairSession.Kind, ResumeVideoRepairAsync);
        SoundWorkshopAudio.RegisterBackground(_backgroundOperations);
        _backgroundOperations.Register(MusicGenerationRunner.BackgroundKind, (state, token) =>
        { ConfigureMusic(); return MusicPage.ResumeGenerationAsync(state, token); });
        _backgroundOperations.Register(MusicLoraTrainingWork.Kind, MusicLoraTrainingWork.RestoreAsync);
        _backgroundOperations.Register(MusicResingWork.Kind, (state, token) =>
        { ConfigureMusic(); return MusicPage.ResumeResingAsync(state, token); });
        _backgroundOperations.Register(Services.MusicScore.MusicScorePlanWork.Kind,(state,token)=>
        {ConfigureMusic();return MusicPage.ResumeScoreAsync(state,token);});
        _backgroundOperations.Register(Services.MusicAceIdeas.MusicAceIdeaWork.Kind,(state,token)=>
        {ConfigureMusic();return MusicPage.ResumeAceIdeasAsync(state,token);});
        _backgroundOperations.Register(MusicLyricsSynchronization.BackgroundKind, (state, token) =>
        { ConfigureMusic(); return MusicPage.ResumeLyricsSyncAsync(state, token); });
        _backgroundOperations.Register(MusicRhymeWork.Kind, (state, token) =>
        { ConfigureMusic(); return MusicPage.ResumeRhymeAsync(state, token); });
        _backgroundOperations.Register(MusicCoverWork.Kind, (state, token) =>
        { ConfigureMusic(); return MusicPage.ResumeCoverAsync(state, token); });
        _backgroundOperations.Changed += () =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() =>
            {
                RefreshBackgroundTray();
                ScenarioNavigationPage.Shorts?.RefreshActions();
                ScenarioNavigationPage.VisualWorkspace?.UpdateCommands();
                ScenarioNavigationPage.CardsWorkspace?.UpdateCommands();
                ScenarioNavigationPage.AnimatedAssetsWorkspace?.RefreshBackgroundState();
            });
        };
        _backgroundOperations.Completed += notice => Dispatcher.BeginInvoke(() =>
        {
            var voiceContext = Services.VoiceNotifications.VoiceNotificationContext.Project(notice.Project);
            var voiceKey = Services.VoiceNotifications.VoiceNotificationEvents.CompletionKey(notice.Kind);
            if (Services.VoiceNotifications.VoiceNotificationEvents.CanSpeak?.Invoke(voiceKey, voiceContext) != true &&
                Services.VoiceNotifications.VoicePlaybackHub.Allows(voiceContext)) System.Media.SystemSounds.Asterisk.Play();
            _applicationTray?.Notify(L("Tray.ResultReady"), notice.Title, onOpen: ViewBackgroundResult);
            RefreshBackgroundTray();
        });
        try {
            _backgroundOperations.Load();
            SongClipAttemptRetirement.StopQueued(_backgroundOperations, new SongClipStore());
            ImageGenerationFailureRecovery.Recover(_backgroundOperations);
            ChatSpeechWork.RecoverFailedAttempts(_backgroundOperations);
            Services.OfficeReader.ReaderSpeechWork.DiscardOrphans(_backgroundOperations);
            Services.OfficeReader.ReaderTranslationWork.DiscardOrphans(_backgroundOperations);
            Services.VectorGraphics.VectorWork.RecoverFailedContent(_backgroundOperations);
            MusicDiffRhythmFailureRecovery.Recover(_backgroundOperations, MusicGenerationJobs.Default);
        }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("background_restore_failed", "Application", detail: error.GetType().Name);
            StatusText.Text = L("Tray.RestoreFailed");
        }
        _backgroundTimer.Tick += async (_, _) =>
        {
            RefreshBackgroundTray();
            if (!_emergencyStopRunning && _backgroundCountdown.IsActive && _backgroundCountdown.Remaining(DateTimeOffset.UtcNow) == 0)
            {
                var target = _backgroundOperations.State;
                _backgroundCountdown.Cancel(); _backgroundOperations.SetCountdown(false);
                if (target is not { Phase: BackgroundOperationPhase.Countdown, UserPaused: false, RequiresDecision: false }
                    || _backgroundOperations.State?.Id != target.Id || _backgroundOperations.IsRunning) return;
                using var unattended = ApplicationInspector.UnattendedScope();
                await ResumeBackgroundOperationAsync();
            }
        };
        Closed += (_, _) =>
        {
            _backgroundTimer.Stop(); _backgroundLifetime.Cancel();
            ApplicationBackgroundOperations.Current = null;
        };
        _backgroundTimer.Start();
    }

    private Task? _applicationStartupTask;
    internal void CompleteApplicationStartup() => _ = EnsureApplicationStartupAsync();
    internal Task EnsureApplicationStartupAsync() => _applicationStartupTask ??= CompleteApplicationStartupCoreAsync();
    private async Task CompleteApplicationStartupCoreAsync()
    {
        try
        {
            // Let the first render and input run before starting the disk work.
            await Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            _stateBeforeTray = WindowState == System.Windows.WindowState.Minimized ? _lastNonMinimizedWindowState : WindowState;
            var archive = _startupArchive ??= LoadStartupArchiveAsync();
            var catalog = _startupCatalog ??= TrackStartupCatalogAsync();
            var profile = _startupProfile ??= TrackStartupStepAsync("Profile", "ProfileChecking", InitializeUserContextAsync, "ProfileFinished");
            _startupReadiness = PrepareStartupReadinessAsync();
            var ready = await _startupReadiness;
            if (!ready && !_engineSetsInitialized)
            {
                SkipUnavailableStartupOperations();
                await Task.WhenAll(archive, catalog, profile);
                return;
            }
            if (_backgroundLifetime.IsCancellationRequested || _processShutdownPending || _processShutdownComplete) return;
            if (_backgroundOperations is { } controller)
                await TrackStartupStepAsync("Recovery", "RecoveryChecking",
                    () => MusicGenerationTiming.RecoverWaitingAsync(controller, MusicGenerationJobs.Default,
                        MusicProjects.Default, _backgroundLifetime.Token), "RecoveryFinished");
            if (_backgroundLifetime.IsCancellationRequested || _processShutdownPending || _processShutdownComplete) return;
            var imageRecovery = PrepareImageRecoveryOnStartupAsync();
            var dictation = TrackStartupDictationAsync();
            var integration = PrepareWindowsIntegrationOnStartupAsync();
            var updates = TrackStartupStepAsync("Updates", "UpdatesChecking", CompleteUpdateStartupAsync, "UpdatesFinished");
            await Task.WhenAll(archive, catalog, profile, imageRecovery, dictation, integration, updates);
            if (_backgroundLifetime.IsCancellationRequested || _processShutdownPending || _processShutdownComplete) return;
            _applicationReady = true;
            RefreshBackgroundResumeSchedule(); RefreshBackgroundTray();
            if (_backgroundOperations?.PendingOperations.Any(job => job.ManualStopRequested) == true)
            {
                _emergencyStopAttention = true;
                StatusText.Text = _blockedWorkStatus = L("EmergencyStop.Notice");
                RefreshEmergencyStopWarning();
            }
        }
        finally
        {
            FinishStartupTerminal();
            if (!Dispatcher.HasShutdownStarted && !_processShutdownPending && !_processShutdownComplete)
                _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(AnnounceComponentAuditStartup));
        }
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,
            new Action(() => _ = CompleteStartupOffersAsync()));
    }

    private async Task CompleteStartupOffersAsync()
    {
        if (_backgroundLifetime.IsCancellationRequested || _processShutdownPending || _processShutdownComplete) return;
        try { await OfferEngineSetAsync(); }
        catch (OperationCanceledException) { return; }
        catch (Exception error) { EngineSetFailure(error); }
        await PumpImageShellAsync();
        _ = CheckStorageMaintenanceAsync();
    }

    private async Task PrepareImageRecoveryOnStartupAsync()
    {
        var timing = ImageGenerationTiming.Default;
        var token = _backgroundLifetime.Token;
        await TrackStartupStepAsync("ImageRecovery", "ImageRecoveryChecking",
            () => Task.Run(() => timing.RecoverPending(token), token), "ImageRecoveryFinished");
        if (!token.IsCancellationRequested)
            _ = Task.Run(() => timing.MonitorRecoveryAsync(token), token);
    }

    private Task PrepareWindowsIntegrationOnStartupAsync()
    {
#if UPDATE_STAND
        StartupReport("Integration", Controls.StartupStepState.Skipped, 0, "IntegrationStand");
        return Task.CompletedTask;
#else
        return TrackStartupStepAsync("Integration", "IntegrationChecking", async () =>
        {
            await Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            ApplyImageShellIntegration();
        }, "IntegrationFinished");
#endif
    }

    private void RefreshBackgroundResumeSchedule()
    {
        if (!_applicationReady || _backgroundOperations is null) return;
        if (_storageConfigurationError is not null)
        {
            _backgroundCountdown.Cancel();
            _backgroundOperations.SetCountdown(false);
            return;
        }
        var state = _backgroundOperations.State;
        var autoResume = !App.SafeCrashRecoveryLaunch && _appSettings.Behavior.AutoResumeBackgroundOperation;
        if (autoResume && !_emergencyStopRunning && !_backgroundOperations.IsRunning
            && _backgroundOperations.CanRestore && state is { UserPaused: false, RequiresDecision: false, Phase: BackgroundOperationPhase.Waiting })
        { _backgroundCountdown.Start(DateTimeOffset.UtcNow); _backgroundOperations.SetCountdown(true); }
        else if (!autoResume)
        { _backgroundCountdown.Cancel(); _backgroundOperations.SetCountdown(false); }
        RefreshBackgroundTray();
    }

    private void RefreshBackgroundTray()
    {
        var state = _backgroundOperations?.State;
        var recoveryKey = state switch
        {
            { Kind: Controls.CharacterCards.CharacterCardsControl.Kind, Phase: BackgroundOperationPhase.Failed,
                Detail: { } key } when key.StartsWith("Cards.", StringComparison.Ordinal) => key,
            { Phase: BackgroundOperationPhase.Running, Detail: "VideoGeneration.AutoContinuing" } => state.Detail,
            { Phase: BackgroundOperationPhase.Waiting, Detail: SongClipMontageProtocol.InvalidReply } => state.Detail,
            { Phase: BackgroundOperationPhase.Waiting, Detail: { } detail } when MusicFlashGpu.IsStatusKey(detail) => detail,
            { Phase: BackgroundOperationPhase.Waiting, Detail: { } detail } when VideoGenerationWorkerCrashException.IsWaitingStatus(detail) => detail,
            { Phase: BackgroundOperationPhase.Waiting, Detail: { } detail } when WorkspaceCapacityException.IsStatusKey(detail) => detail,
            _ => null
        };
        if (recoveryKey is not null) StatusText.Text = _videoRecoveryStatus = L(recoveryKey);
        else if (_videoRecoveryStatus is { } shown)
        {
            if (StatusText.Text == shown) StatusText.Text = "";
            _videoRecoveryStatus = null;
        }
        if (IsActive && recoveryKey is null && state is { Phase: BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Paused or BackgroundOperationPhase.Failed,
                LastInspectorFailure: { } issue } && !VideoGenerationWorkerCrashException.IsWaitingStatus(state.Detail)
                && !WorkspaceCapacityException.IsStatusKey(state.Detail) && issue.Id != _shownBackgroundDiagnosis &&
            (ImageGenerationNativeFiles.IsFileFailure(state.Detail) ? L(state.Detail!) : ApplicationInspector.Explain(issue)) is { } reason)
        {
            _shownBackgroundDiagnosis = issue.Id;
            StatusText.Text = state.Detail == ProfessionalImageJoyType.Filtered ? L(ProfessionalImageJoyType.Filtered) : reason;
        }
        _applicationTray?.SetOperation(_backgroundOperations?.HasPending == true ? state?.Phase : null,
            _backgroundCountdown.IsActive ? _backgroundCountdown.Remaining(DateTimeOffset.UtcNow) : null);
        _applicationTray?.SetPausedOperations(_backgroundOperations?.PausedOperations ?? [], _backgroundOperations?.BlocksNewWork == true,
            id => Dispatcher.BeginInvoke(() => ResumePausedOperation(id)));
        _applicationTray?.SetAttention(state?.NeedsAttention == true, ApplicationUpdateNotice.Visibility == System.Windows.Visibility.Visible || _availableUpdate is not null);
        var books = state?.Kind is RagBookAcquisitionWork.Kind or RagBookPreparation.Kind ? state
            : _backgroundOperations?.FindOperation(RagBookPreparation.Kind) ?? _backgroundOperations?.FindOperation(RagBookAcquisitionWork.Kind);
        _applicationTray?.SetRagBooksStatus(books is not null ? L("RagBooks.State." + books.Phase) : null);
        NotifyRagBooksWaiting();
    }

    private async void ResumePausedOperation(string id)
    {
        if (_storageConfigurationError is not null) { StatusText.Text = SetupConfigurationMessage(); return; }
        try
        {
            _backgroundCountdown.Cancel();
            var job = _backgroundOperations?.PausedOperations.FirstOrDefault(state => state.Id == id);
            if (job is null) return;
            if (job.Kind is RagBookPreparation.Kind or RagBookAcquisitionWork.Kind) RevealRagBooksPage(job.Kind == RagBookAcquisitionWork.Kind);
            else RestoreFromTray();
            await _backgroundOperations!.ResumeAsync(id, _backgroundLifetime.Token);
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested) { }
        catch (Exception error) { ReportBackgroundFailure(error); }
        finally { RefreshBackgroundTray(); }
    }

    private async Task ChangeBackgroundOperationAsync()
    {
        if (_backgroundCommandRunning || _backgroundOperations is null) return;
        _backgroundCommandRunning = true;
        try
        {
            if (_backgroundCountdown.IsActive || _backgroundOperations.State?.Phase is BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing)
            { _backgroundCountdown.Cancel(); await _backgroundOperations.PauseAsync(); }
            else await ResumeBackgroundOperationAsync();
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested) { }
        catch (Exception error) { ReportBackgroundFailure(error); }
        finally { _backgroundCommandRunning = false; RefreshBackgroundTray(); }
    }

    private async Task ResumeBackgroundOperationAsync()
    {
        if (_storageConfigurationError is not null) { StatusText.Text = SetupConfigurationMessage(); return; }
        try
        {
            if (_backgroundOperations is null) return;
            var state = _backgroundOperations.State;
            if (state?.InspectorPreflightWarning is not null && !IsVisible) RestoreFromTray();
            if (state?.Kind == Services.ImageLayers.LayerAnalysisWork.Kind && !_backgroundOperations.HasLiveOperation(state.Id))
            {
                if (state.RequiresDecision) RestoreFromTray();
                _ = ContinueSavedImageLayerAnalysisAsync(state.Id);
                return;
            }
            if (state?.Kind is RagBookAcquisitionWork.Kind or RagBookPreparation.Kind)
            {
                if (state.RequiresDecision) RevealRagBooksPage(state.Kind == RagBookAcquisitionWork.Kind);
                if (_backgroundOperations.HasLiveOperation(state.Id)) await _backgroundOperations.ResumeAsync(_backgroundLifetime.Token);
                else QueueRagBooksResume();
                return; // Observe restored work separately so the tray remains able to pause it.
            }
            if (state is { RequiresDecision: true, Kind: Services.Books.Smart.BookSmartWork.Kind })
            { RestoreFromTray(); OpenBookConversionUtility(); }
            if (state is { RequiresDecision: true } && state.Kind is ImageBackgroundWork.Kind or ImageBatchBackgroundKind
                or ImageSpeechBackgroundKind or ImagePreparationBackgroundKind or SandboxCoreBackgroundKind or ExecutorWorkflowService.BackgroundKind)
                RestoreFromTray();
            if (state is { RequiresDecision: true, Project: not null, Kind: Controls.LiteraryImportControl.BackgroundKind })
                RevealLiteraryBackgroundPage(() => LiteraryPage.RestoreImportPage(state.Project));
            if (state is { RequiresDecision: true, Project: not null }
                && state.Kind is Controls.LiteraryStudioControl.BackgroundKind or Controls.LiteraryWorkspaceControl.MemoryBackgroundKind)
                RevealLiteraryBackgroundWorkspace(state.Project);
            if (state is { RequiresDecision: true, Project: not null, Kind: FinancialAnalysisPlan.BackgroundKind })
            {
                ViewFinancialBackgroundResult(new(state.Id, state.Kind, state.Title, state.Project, true));
                return; // Let the user choose a model or review the private files before retrying.
            }
            await _backgroundOperations.ResumeAsync(_backgroundLifetime.Token);
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested) { }
        catch (Exception error) { ReportBackgroundFailure(error); }
    }

    private void ReportBackgroundFailure(Exception error)
    {
        OwnedProcessRegistry.Log("background_command_failed", "Application", detail: error.GetType().Name);
        if (error is InspectorDeferredException deferred) { StatusText.Text = deferred.Warning; return; }
        if (WorkspaceCapacityException.Find(error) is { } capacity)
        { StatusText.Text = capacity.Localize(L); return; }
        if (error is BackgroundOperationWaitingException && MusicFlashGpu.IsStatusKey(error.Message))
        { StatusText.Text = L(error.Message); return; }
        if (error is System.IO.InvalidDataException { Message: SongClipMontageProtocol.InvalidReply }
            || ImageGenerationNativeFiles.IsFileFailure(error.Message))
        { StatusText.Text = L(error.Message); return; }
        if (error is BackgroundOperationFailedException && error.Message.StartsWith("Cards.", StringComparison.Ordinal))
        { StatusText.Text = L(error.Message); return; }
        if (error is BackgroundOperationFailedException { Message: ProfessionalImageJoyType.Filtered })
        { StatusText.Text = L(ProfessionalImageJoyType.Filtered); return; }
        if (ApplicationInspector.Explain(GenerationInspectorAttempt.Evidence(error)) is { } explanation)
        { StatusText.Text = explanation; return; }
        StatusText.Text = L(error is BackgroundOperationWaitingException waiting ? waiting.Message : "Tray.OperationFailed");
        _applicationTray?.Notify(L("Settings.Title"), StatusText.Text, warning: true);
    }

    private async void ViewBackgroundResult()
    {
        var notice = _backgroundOperations?.State?.Notice;
        if (notice is null) return;
        try
        {
            if (notice.Kind == Services.VideoRepair.VideoRepairSession.Kind && notice.Project is { } repairFile)
            {
                RestoreFromTray();
                if (_videoRepair == null)
                {
                    ShowWorkStartPage();
                    if (WorkStartPage.Visibility != System.Windows.Visibility.Visible) return;
                    PrepareScenarioNavigation(ScenarioNavigationCatalog.VideoRepair);
                    await OpenVideoRepairAsync(repairFile);
                }
                if (_videoRepair?.ProjectPath.Equals(repairFile, StringComparison.OrdinalIgnoreCase) == true &&
                    WorkStartPage.Visibility == System.Windows.Visibility.Visible) _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == SoundWorkshopAudio.SeparationKind && notice.Project is { } workshopId)
            {
                RestoreFromTray();
                if (SoundWorkshopStore.Get(workshopId)?.Source is not { } source ||
                    !System.IO.File.Exists(source.VoicePath) || !System.IO.File.Exists(source.MusicPath))
                    throw new System.IO.InvalidDataException(L("SoundWorkshop.Audio.Invalid"));
                if (_soundWorkshop is { } editor && WorkStartPage.Visibility == System.Windows.Visibility.Visible)
                {
                    if (editor.TryShowResult(source)) _backgroundOperations!.Acknowledge(notice.Id);
                    return;
                }
                ShowWorkStartPage();
                if (WorkStartPage.Visibility != System.Windows.Visibility.Visible) return;
                PrepareScenarioNavigation(ScenarioNavigationCatalog.SoundWorkshop);
                OpenSoundWorkshop(source);
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Services.NeuroConstructor.NeuroService.PackageKindId)
            {
                var operation=_backgroundOperations!.LoadResult(notice.Id) ?? _backgroundOperations.State!;
                var file=Services.NeuroConstructor.NeuroService.PackageResult(operation.Input.GetProperty("Job").GetString()!);
                RestoreFromTray();
                _fileViewerService.Open(this,file,_appSettings.FileViewer,_isDarkTheme,_localizationService);
                _backgroundOperations.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Services.NeuroConstructor.NeuroService.TrainingKind && notice.Project is { } neuroProject)
            {
                var controller = _backgroundOperations!;
                var operation = controller.LoadResult(notice.Id) ?? controller.FindIslandOperation(notice.Id);
                if (operation?.Project != neuroProject) return;
                var input = operation.Input;
                var runId = input.TryGetProperty("AutoBuild", out var automatic) && automatic.GetBoolean()
                    ? input.GetProperty("RunId").GetString() : null;
                RestoreFromTray();
                if (ShowNeuroConstructorResult(neuroProject, runId)) controller.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Services.ImageLayers.LayerAnalysisWork.Kind)
            {
                await ViewImageLayerResultAsync(notice); return;
            }
            if (notice.Kind is Services.LivingArcade.LivingArcadeGeneration.Kind or Services.LivingArcade.LivingArcadeGeneration.WarmupKind or Services.LivingArcade.LivingArcadeGeneration.FirstEventsKind)
            { ViewLivingArcadeResult(notice); return; }
            if (notice.Kind == ChatSpeechWork.Kind)
            {
                OpenChatSpeechFolder(); _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.OneC.OneCWork.Kind)
            {
                RestoreFromTray(); ShowWorkStartPage();
                if (WorkStartPage.Visibility != System.Windows.Visibility.Visible) return;
                foreach (var page in new System.Windows.FrameworkElement[] { FinancialPage, CapturePage, GenerationPage, ImageUtilityPage, MusicPage, VectorPage, RagBooksPageHost }) page.Visibility = System.Windows.Visibility.Collapsed;
                ScenarioNavigationPage.Visibility = System.Windows.Visibility.Visible;
                var state = _backgroundOperations!.LoadResult(notice.Id) ?? _backgroundOperations.State!;
                var pointer = Services.OneC.OneCWork.ReadPointer(state);
                await ScenarioNavigationPage.ShowOneC(this).EnterAsync(pointer.ProjectId);
                _backgroundOperations.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.GameSounds.GameSoundModelSession.Kind && notice.Project is { } soundProject)
            {
                RestoreFromTray(); ShowWorkStartPage();
                if (WorkStartPage.Visibility != System.Windows.Visibility.Visible) return;
                await ScenarioNavigationPage.OpenGameSoundProjectAsync(this, () => _localizationService.CurrentLanguageCode, soundProject);
                _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.SpeechAssets.SpeechAssetWork.Kind)
            {
                RestoreFromTray(); ShowWorkStartPage();
                if (WorkStartPage.Visibility != System.Windows.Visibility.Visible) return;
                foreach (var page in new System.Windows.FrameworkElement[] { FinancialPage, CapturePage, GenerationPage, ImageUtilityPage, MusicPage, VectorPage, RagBooksPageHost })
                    page.Visibility = System.Windows.Visibility.Collapsed;
                ScenarioNavigationPage.Visibility = System.Windows.Visibility.Visible;
                var view = ScenarioNavigationPage.ShowSpeechAssets(this);
                if (notice.Project is { } session && view.SessionId != session) view.OpenSavedSession(session);
                _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind is LetItOutChatWork.Kind or LetItOutChatRuntime.MemoryWorkKind or LetItOutChatRuntime.TreeWorkKind)
            {
                ViewLetItOutResult(notice); return;
            }
            if (notice.Kind == Services.Books.Smart.BookSmartWork.Kind)
            {
                var result = _backgroundOperations!.LoadResult(notice.Id) ?? _backgroundOperations.State!;
                RestoreFromTray(); OpenBookConversionUtility(); _bookConversionWindow!.ViewSmartResult(result);
                _backgroundOperations.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.LyricVideo.ClipWork.Kind && notice.Project is { } clipPath)
            {
                RestoreFromTray();
                _fileViewerService.Open(this, clipPath, _appSettings.FileViewer, _isDarkTheme, _localizationService);
                _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.VideoEditor.VideoWork.Kind)
            {
                var state = _backgroundOperations!.LoadResult(notice.Id) ?? _backgroundOperations.State!;
                var request = System.Text.Json.JsonSerializer.Deserialize<Services.VideoEditor.VideoWorkRequest>(state.Input);
                if (request is null) return;
                RestoreFromTray();
                if (request.Action == "export" && request.Destination is {} output && System.IO.File.Exists(output))
                    _fileViewerService.Open(this, output, _appSettings.FileViewer, _isDarkTheme, _localizationService);
                else
                {
                    var project = Services.VideoEditor.VideoProjectStore.Load(request.ProjectPath);
                    var result = System.IO.Path.Combine(Services.VideoEditor.VideoProjectStore.Work(project.Id), "Operations", request.Id, "result.lopataVideo");
                    OpenVideoEditorUtility(System.IO.File.Exists(result) ? result : request.ProjectPath);
                }
                _backgroundOperations.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.VideoUpscale.UpscalePipeline.Kind || notice.Kind == Services.VideoUpscale.UpscaleAssembly.PartialKind)
            {
                var state = _backgroundOperations!.LoadResult(notice.Id) ?? _backgroundOperations.State!;
                var checkpoint = System.Text.Json.JsonSerializer.Deserialize<Services.VideoUpscale.UpscaleCheckpoint>(state.Input);
                if (checkpoint is null) return;
                var job = Services.VideoUpscale.UpscaleStore.Load<Services.VideoUpscale.UpscaleJob>(checkpoint.JobFile);
                RestoreFromTray();
                if (System.IO.File.Exists(job.Output)) _fileViewerService.Open(this, job.Output, _appSettings.FileViewer, _isDarkTheme, _localizationService);
                else OpenUpscaleUtility(job.Project);
                _backgroundOperations.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.VideoConverter.ConversionBatch.Kind)
            {
                var job = notice.Project is { } id ? Services.VideoConverter.ConversionStore.ReadJob(id) : null;
                var lastId = Services.VideoConverter.ConversionStore.ReadDraft().JobId;
                RestoreFromTray();
                if (job is not null && job.Id != lastId && job.Items.Select(item => item.Output?.Path).FirstOrDefault(System.IO.File.Exists) is { } output)
                    _fileViewerService.Open(this, output, _appSettings.FileViewer, _isDarkTheme, _localizationService);
                else OpenVideoConverter();
                _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == MusicRhymeWork.Kind)
            {
                RestoreFromTray(); OpenMusicScenario(false); MusicPage.ViewRhymeResult(notice.Project);
                _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == Services.MusicLibrary.LyricLibrarySearch.BackgroundKind)
            {
                ViewLyricLibrary(); _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == MusicCoverWork.Kind)
            {
                var result = _backgroundOperations!.LoadResult(notice.Id) ?? _backgroundOperations.State!;
                RestoreFromTray(); OpenMusicScenario(false); MusicPage.ViewCoverResult(result);
                _backgroundOperations.Acknowledge(notice.Id); return;
            }
            if (notice.Kind is RagBookAcquisitionWork.Kind or RagBookPreparation.Kind)
            {
                RevealRagBooksPage(notice.Kind == RagBookAcquisitionWork.Kind); _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if(notice.Kind==Services.MusicAceIdeas.MusicAceIdeaWork.Kind && notice.Project is not null) {
                RestoreFromTray();OpenMusicScenario(false);MusicPage.ViewAceIdeaResult(notice.Project);
                _backgroundOperations!.Acknowledge(notice.Id);return;
            }
            if(notice.Kind==Services.MusicScore.MusicScorePlanWork.Kind && notice.Project is not null) {
                RestoreFromTray();OpenMusicScenario(false);MusicPage.ViewScoreResult(notice.Project);
                _backgroundOperations!.Acknowledge(notice.Id);return;
            }
            if (notice.Kind is MusicGenerationRunner.BackgroundKind or MusicLyricsSynchronization.BackgroundKind && notice.Project is not null)
            {
                RestoreFromTray(); OpenMusicScenario(false); MusicPage.ViewGenerationResult(notice.Project);
                _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == MusicLoraTrainingWork.Kind)
            {
                RestoreFromTray();
                if (_backgroundOperations!.LoadResult(notice.Id) is { } result && ShowMusicLoraTrainingJob(result))
                    _backgroundOperations.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == FinancialAnalysisPlan.BackgroundKind)
            {
                if (ViewFinancialBackgroundResult(notice)) _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Services.VectorEditor.VectorEditorGeneration.BackgroundKind && notice.Project is not null)
            {
                var job=Services.VectorGraphics.VectorStore.Load(notice.Project);
                if(job.Request.Editor is {} context){
                    var window=_vectorEditors.FirstOrDefault(w=>w.ProjectId==context.ProjectId)
                        ?? OpenVectorEditor(Services.VectorEditor.VectorProjectArchive.Load(Services.VectorEditor.VectorProjectRecovery.PathFor(context.ProjectId)));
                    window.Show();window.Activate();_backgroundOperations!.Acknowledge(notice.Id);
                }
                return;
            }
            if (notice.Kind == Services.VectorGraphics.VectorStore.BackgroundKind && notice.Project is not null)
            {
                RestoreFromTray(); ShowBackgroundScenarioPage(WorkStartPage); OpenVectorGenerationScenario();
                VectorPage.ViewResult(notice.Project); _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind == ImageGenerationCatalog.BackgroundKind && notice.Project is not null)
            {
                RestoreFromTray(); ShowBackgroundScenarioPage(WorkStartPage);
                OpenImageGenerationScenario(); GenerationPage.Restore(notice.Project);
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == ImageShellQueueRunner.BackgroundKind && notice.Project is not null)
            {
                ViewImageShellResult(notice.Project);
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == ImageUtilityQueue.BackgroundKind && notice.Project is not null)
            {
                RestoreFromTray(); ShowBackgroundScenarioPage(WorkStartPage);
                OpenImageUtilityScenario(); ImageUtilityPage.Restore(notice.Project);
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == ThrowingGameTerrainWork.BackgroundKind)
            {
                if (_backgroundOperations!.LoadResult(notice.Id) is { } state &&
                    ThrowingGameTerrainWork.TryGetResult(state) is { } terrain)
                {
                    RestoreFromTray();
                    ShowBackgroundScenarioPage(WorkStartPage);
                    ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
                    if (await ScenarioNavigationPage.TryShowThrowingGameTerrainAsync(terrain))
                        _backgroundOperations.Acknowledge(notice.Id);
                }
                return;
            }
            if (notice.Kind == ThrowingGamePerspectiveWork.BackgroundKind)
            {
                if (_backgroundOperations!.LoadResult(notice.Id) is { } state &&
                    ThrowingGamePerspectiveWork.TryGetResult(state) is { } perspective)
                {
                    RestoreFromTray();
                    ShowBackgroundScenarioPage(WorkStartPage);
                    ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
                    await ScenarioNavigationPage.TryShowThrowingGamePerspectiveAsync(perspective);
                }
                return;
            }
            if (notice.Kind == ThrowingGameExpansion.BackgroundKind)
            {
                if (_backgroundOperations!.LoadResult(notice.Id) is { } state &&
                    ThrowingGameExpansion.TryGetResult(state) is { } expansion)
                {
                    RestoreFromTray();
                    ShowBackgroundScenarioPage(WorkStartPage);
                    ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
                    if (await ScenarioNavigationPage.TryShowThrowingGameExpansionAsync(expansion))
                        _backgroundOperations.Acknowledge(notice.Id);
                }
                return;
            }
            if (notice.Kind == ThrowingGameProjectileTextureWork.BackgroundKind && notice.Project is { } projectileProject)
            {
                var state = _backgroundOperations!.LoadResult(notice.Id);
                if (ThrowingGameProjectileTextureWork.TryGetResult(state, projectileProject) is { } textures)
                {
                    RestoreFromTray();
                    ShowBackgroundScenarioPage(WorkStartPage);
                    ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
                    ScenarioNavigationPage.TryShowProjectileTextures(projectileProject, textures);
                }
                return;
            }
            if (notice.Kind == ThrowingGameRoundTargetImageWork.BackgroundKind && notice.Project is { } targetProject)
            {
                var state = _backgroundOperations!.LoadResult(notice.Id);
                if (ThrowingGameRoundTargetImageWork.TryGetResult(state, targetProject) is { } face)
                {
                    RestoreFromTray();
                    ShowBackgroundScenarioPage(WorkStartPage);
                    ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
                    ScenarioNavigationPage.TryShowRoundTargetImage(targetProject, face);
                }
                return;
            }
            if (notice.Kind == ThrowingGameRoundTargetImageWork.PartTextureKind && notice.Project is { } partProject)
            {
                var state = _backgroundOperations!.LoadResult(notice.Id);
                if (ThrowingGameRoundTargetImageWork.TryGetPartTextureResult(state, partProject) is { } texture)
                {
                    RestoreFromTray();
                    if (!ScenarioNavigationPage.IsThrowingGames)
                        ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
                    if (ScenarioNavigationPage.TryShowPartTexture(partProject, texture))
                        ShowBackgroundScenarioPage(WorkStartPage);
                    else
                        _fileViewerService.Open(this, texture, _appSettings.FileViewer, _isDarkTheme, _localizationService);
                }
                return;
            }
            if (notice.Kind == ThrowingGameSideRepairWork.BackgroundKind && notice.Project is { } repairProject)
            {
                if (ThrowingGameSideRepairWork.TryGetResult(_backgroundOperations!.LoadResult(notice.Id), repairProject) is { } repair)
                {
                    RestoreFromTray();
                    if (!ScenarioNavigationPage.IsThrowingGames)
                        ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.ThrowingGames);
                    if (await ScenarioNavigationPage.TryShowThrowingGameSideRepairAsync(repairProject, repair))
                        ShowBackgroundScenarioPage(WorkStartPage);
                    else
                        _fileViewerService.Open(this, repair.Path, _appSettings.FileViewer, _isDarkTheme, _localizationService);
                }
                return;
            }
            if (notice.Kind is Services.ProfessionalImages.ProfessionalImageExecutor.BackgroundKind
                or Services.ProfessionalImages.ProfessionalObjectWork.Kind or Services.ProfessionalImages.ProfessionalImageTextWork.Kind)
            {
                await OpenProfessionalImageBackgroundResultAsync(notice);
                return;
            }
            if (notice.Kind == Controls.CharacterCards.CharacterCardsControl.Kind && notice.Project is { } cardsId)
            {
                RestoreFromTray();
                if (RevealCharacterCards().ShowResult(cardsId)) _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind is Controls.VisualScenario.VisualScenarioControl.DrawingKind or Services.VisualScenario.VisualAdvisor.ChatKind
                && notice.Project is { } visualId)
            {
                RevealVisualScenario().RestoreProject(visualId);
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Services.AnimatedAssets.AnimationModelService.OperationKind && notice.Project is { } animationPath)
            {
                RestoreFromTray();
                await ShowAnimatedAssets().OpenRecoveryAsync(animationPath, ApplicationBackgroundOperations.ExitToken);
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Services.Shorts.ShortsJob.Kind && notice.Project is { } shortsId)
            {
                RestoreFromTray();
                if (OpenShorts().ShowResult(shortsId)) _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == ExternalSongPreparation.Kind)
            {
                RestoreFromTray();
                System.Windows.MessageBox.Show(this, L("ExternalSong.PreparedInCache"), L("ExternalSong.Title"));
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Services.SongClip.SongClipReferenceVisionJob.Kind)
            {
                RestoreFromTray();
                if (_backgroundOperations!.LoadResult(notice.Id) is { } result && result.Project == notice.Project)
                    await OpenSongClip().ShowDirectionVisionResultAsync(result);
                return;
            }
            if (notice.Kind is Services.SongClip.SongClipAttempt.Kind or Services.SongClip.H3MusicRunner.Kind
                or Services.SongClip.InfiniteTalkRunner.Kind or Services.SongClip.SongClipScreenwriter.Kind
                or Services.SongClip.LightProDraft.Kind)
            {
                RestoreFromTray(); var songClip=OpenSongClip(); if(notice.Project is {} projectId)songClip.OpenProject(projectId); _backgroundOperations!.Acknowledge(notice.Id); return;
            }
            if (notice.Kind is Services.VideoPreparation.VideoConceptWork.Kind or Services.VideoPreparation.VideoTranslationProtocol.Kind
                or Services.VideoPreparation.VideoDevelopment.Kind or Services.VideoPreparation.VideoDevelopment.TranslationKind
                or Services.VideoPreparation.VideoWorld.Kind or Services.VideoPreparation.VideoWorld.CardKind or Services.VideoPreparation.VideoWorld.TranslationKind
                or Services.VideoPreparation.VideoConceptWarmup.Kind or Services.VideoPreparation.VideoReferenceWork.Kind or Services.VideoPreparation.VideoReferenceImageWork.Kind or Services.VideoPreparation.VideoShots.Kind or Services.VideoPreparation.VideoShots.TranslationKind or Services.VideoPreparation.VideoH3Job.Kind or Services.VideoPreparation.VideoVaceJob.Kind or Controls.VideoPreparationControl.ExportKind)
            {
                if (ViewVideoConceptResult(notice)) _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind is ImagePromptAssistant.BackgroundKind or ImageReferenceAnalyzer.BackgroundKind)
            {
                RestoreFromTray(); ShowBackgroundScenarioPage(WorkStartPage);
                OpenImageGenerationScenario();
                if (notice.Kind == ImageReferenceAnalyzer.BackgroundKind) GenerationPage.RestoreReferenceResult(notice);
                else GenerationPage.RestorePromptResult(notice);
                _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind is ImageBackgroundWork.Kind or ImageBatchBackgroundKind or ImageSpeechBackgroundKind or ImagePreparationBackgroundKind)
            {
                if (ViewBackgroundImageResult(notice)) _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind is SandboxCoreBackgroundKind or ExecutorWorkflowService.BackgroundKind)
            {
                if (await ViewBackgroundSandboxResultAsync(notice)) _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Kind == Controls.LiteraryImportControl.BackgroundKind && notice.Project is not null)
            {
                RevealLiteraryBackgroundPage(() => LiteraryPage.RestoreImportPage(notice.Project));
                if (await LiteraryPage.ViewBackgroundImportResultAsync(notice, _backgroundLifetime.Token))
                    _backgroundOperations!.Acknowledge(notice.Id);
                return;
            }
            if (notice.Project is not null && notice.Kind is Controls.LiteraryStudioControl.BackgroundKind or Controls.LiteraryWorkspaceControl.MemoryBackgroundKind)
            {
                RevealLiteraryBackgroundWorkspace(notice.Project);
                if (LiteraryPage.ViewBackgroundResult(notice)) _backgroundOperations!.Acknowledge(notice.Id);
            }
        }
        catch (Exception error) { ReportBackgroundFailure(error); }
    }

    private void RevealLiteraryBackgroundWorkspace(string project)
    {
        RevealLiteraryBackgroundPage(() => LiteraryPage.RestoreWorkspace(project));
    }

    private void RevealLiteraryBackgroundPage(Action restore)
    {
        restore();
        RestoreFromTray();
        ApplicationBackgroundOperations.PreserveHiddenWork = true;
        foreach (var page in new System.Windows.FrameworkElement[] { WelcomePage, SettingsPage, SetupPage, ProfilePage,
            ProfileReminderPage, WorkStartPage, ChoiceScenarioPage, ImageAnalysisWorkspacePage,
            ImageAnalysisBundleConfirmationPage, ImageAnalysisBundleSelectorPage }) page.Visibility = System.Windows.Visibility.Collapsed;
        LiteraryPage.Visibility = System.Windows.Visibility.Visible;
        ApplicationBackgroundOperations.PreserveHiddenWork = false;
    }
}
