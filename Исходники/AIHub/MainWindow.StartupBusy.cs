using System.Windows;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.VideoEditor;

namespace AIHub;

public partial class MainWindow
{
    private int _preparationBusyCount;

    private void BeginPreparationBusy()
    {
        _preparationBusyCount++;
        if (_startupTerminalRunning) return;
        StartupBusyOverlay.Message = L("Startup.Checking");
        StartupBusyOverlay.Visibility = Visibility.Visible;
    }

    private void EndPreparationBusy()
    {
        if (--_preparationBusyCount == 0)
            StartupBusyOverlay.Visibility = Visibility.Collapsed;
    }

    private Task<bool>? _islandVoicePreparation;
    private bool _islandVoicePreparing;

    private async Task<bool> EnsureIslandMusicVoiceAsync()
    {
        if (App.SafeCrashRecoveryLaunch || !IslandRuntime.IsAvailable) return true;
        var task = _islandVoicePreparation ??= PrepareIslandMusicVoiceAsync();
        try { return await task; }
        finally
        {
            if (ReferenceEquals(_islandVoicePreparation, task)) _islandVoicePreparation = null;
        }
    }

    private async Task<bool> PrepareIslandMusicVoiceAsync()
    {
        var token = _backgroundLifetime.Token;
        var model = Services.Dictation.DictationComponents.ModelId;
        var library = new ManagedModelLibraryStore();
        BeginPreparationBusy();
        try
        {
            var kittenPrepared = IslandKittenVoice.IsPrepared(library);
            var cpuPrepared = ManagedPythonRuntime.HasCpu;
            if (kittenPrepared && cpuPrepared && Services.Dictation.DictationComponents.IsInstalled(_componentManager)
                && Services.Dictation.DictationComponents.HasAcknowledgement) return true;

            _islandVoicePreparing = true;
            if (!_startupTerminalRunning) StartupBusyOverlay.Message = L("Island.VoicePreparing");
            await Dispatcher.Yield(DispatcherPriority.Background);
            await ComponentLicenseGate.EnsureAsync(Services.Dictation.DictationComponents.TermsId, token);
            var voicePhase = 0;
            var phaseLabel = L("Startup.Terminal.VoiceRecognition");
            var lastProgress = -10;
            void ReportProgress(long downloaded, long total)
            {
                if (!_islandVoicePreparing) return;
                var percent = total > 0 ? (int)Math.Clamp(100d * downloaded / total, 0, 100) : 0;
                if (!_startupTerminalRunning)
                {
                    StartupBusyOverlay.Message = total > 0 ? LF("Island.VoicePrepareProgress", percent) : L("Island.VoicePreparing");
                    return;
                }
                var overall = (voicePhase * 100 + percent) / 3;
                if (overall - lastProgress < 4) return;
                lastProgress = overall;
                StartupReport("Voice", Controls.StartupStepState.Running, overall,
                    "VoiceDownloading", phaseLabel, FormatBytes(downloaded), FormatBytes(total));
            }
            var progress = new Progress<Models.ComponentDownloadProgress>(update =>
                ReportProgress(update.DownloadedBytes, update.TotalBytes));
            if (!Services.Dictation.DictationComponents.IsInstalled(_componentManager))
                await _componentManager.DownloadAndInstallAsync(model, progress, token);
            if (!Services.Dictation.DictationComponents.IsInstalled(_componentManager))
                throw new System.IO.InvalidDataException("The Island voice model is incomplete.");

            voicePhase = 1;
            phaseLabel = L("Startup.Terminal.VoiceRuntime");
            if (!cpuPrepared)
                await _componentManager.DownloadAndInstallAsync(HardwareRuntimeCatalog.PythonCpuId, progress, token);
            if (!ManagedPythonRuntime.HasCpu)
                throw new System.IO.InvalidDataException("The Island voice Python runtime is incomplete.");

            voicePhase = 2;
            phaseLabel = L("Startup.Terminal.VoiceSynthesis");
            if (!kittenPrepared)
            {
                var voice = VideoNarratorCatalog.KittenMini;
                var installedRoot = library.Load(VideoNarratorCatalog.ArtifactId(voice))?.ModelsRoot;
                var modelsRoot = new[] { installedRoot }.Concat(_storageSettings.Models.Locations.Select(location => location.Path))
                    .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path)) ?? AppDataPaths.ComponentModelsDirectory;
                using var preparation = new VideoModelPreparation(library)
                {
                    ParallelConnections = _appSettings.ModelDownloads?.MaximumParallelConnections ?? 0
                };
                var voiceProgress = new Progress<Models.ManagedModelDownloadProgress>(update =>
                    ReportProgress(update.DownloadedBytes, update.TotalBytes));
                if (!await preparation.PrepareAsync(modelsRoot, new("speech", [voice]), download: true, voiceProgress, token))
                    throw new System.IO.InvalidDataException("Kitten TTS 2 Mini is incomplete.");
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("island_voice_preparation_failed", "StartupPreparation", detail: error.GetType().Name);
            StatusText.Text = L("Island.VoicePrepareFailed");
            return false;
        }
        finally { _islandVoicePreparing = false; EndPreparationBusy(); }
    }
}
