using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Button=System.Windows.Controls.Button;
using ComboBox=System.Windows.Controls.ComboBox;
using ListBox=System.Windows.Controls.ListBox;
using ListBoxItem=System.Windows.Controls.ListBoxItem;
using ProgressBar=System.Windows.Controls.ProgressBar;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Control=System.Windows.Controls.Control;
using TextBox=System.Windows.Controls.TextBox;
using UserControl=System.Windows.Controls.UserControl;
using Orientation=System.Windows.Controls.Orientation;

namespace AIHub.Controls;

/// <summary>Song workspace owns presentation; runtimes and durable project state live in services.</summary>
public sealed partial class SongClipControl:UserControl
{
    private Func<string,string> _l;
    private readonly SongClipStore _store=new();
    private SongClipProject _project=FreshProject();
    private readonly TextBox _name=new(),_lyrics=new(),_timings=new(),_prompt;
    private readonly ExampleTextInput _promptInput;
    private readonly Button _model=new();
    private readonly ComboBox _size=new(),_steps=new(),_interval=new();
    private readonly ComboBox _motionSize=new(),_motionSteps=new();
    private readonly ListBox _results=new();
    private readonly MediaElement _preview=new(){LoadedBehavior=MediaState.Manual,UnloadedBehavior=MediaState.Close,Stretch=Stretch.Uniform,IsMuted=true};
    private readonly TextBlock _status=new(){TextWrapping=TextWrapping.Wrap},_reference=new(){TextWrapping=TextWrapping.Wrap};
    private readonly TextBox _log=new(){IsReadOnly=true,IsUndoEnabled=false,TextWrapping=TextWrapping.NoWrap,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    private readonly ProgressBar _progress=new(){Height=12,Maximum=100};
    private readonly DispatcherTimer _saveTimer=new(){Interval=TimeSpan.FromMilliseconds(700)};
    private readonly DispatcherTimer _clock=new(){Interval=TimeSpan.FromSeconds(1)};
    private Button? _generate,_pause,_stop;
    private string _root="";private int _connections;private bool _busy,_loading,_playing,_backgroundAttached,_stopRequested;
    private CancellationTokenSource? _cancel;
    private DateTimeOffset _started;private double _fraction;
    private string _stage="";
    public event Action? HomeRequested,BackRequested;
    public event Action<string, MusicPerformedLine[]?>? EditorRequested;
    public SongClipControl(Func<string,string> localize) : this(localize,new SongClipStore()) { }
    internal SongClipControl(Func<string,string> localize,SongClipStore store)
    {
        _l=localize;_store=store;
        if (ApplicationBackgroundOperations.Current is { } controller
            && PausedProject(store, controller) is { } paused) _project = paused;
        Services.VoiceNotifications.VoiceNotificationContext.Bind(this, () => _project.Id);
        _promptInput=new(_l("SongClip.Prompt"),_l("SongClip.PromptExample"),"SongClip.Prompt",multiline:true);
        _prompt=_promptInput.Input;_prompt.Height=double.NaN;
        _prompt.Loaded+=(_,_)=>LiterarySpellChecking.Enable(_prompt,_l("VideoPrep.SpellingLanguage"));
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/AIHub;component/Controls/SongClipResources.xaml",UriKind.Relative)});
        ConfigureSizePresentation();
        SetResourceReference(ForegroundProperty,"TextPrimaryBrush");
        _saveTimer.Tick+=(_,_)=>{_saveTimer.Stop();if(!_busy)Checkpoint();};
        _clock.Tick+=(_,_)=>UpdateStatus();
        _progressTimer.Tick+=(_,_)=>{FlushGenerationProgress();FlushLivePreview();};
        _log.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueDeferredJournalRefresh()));
        _log.SelectionChanged += (_, _) => QueueDeferredJournalRefresh();
        _log.LostMouseCapture += (_, _) => QueueDeferredJournalRefresh();
        Build();LoadFields();
        foreach(var box in new[]{_name,_lyrics,_timings,_prompt})box.TextChanged+=(_,_)=>{if(!_loading&&!_busy){_saveTimer.Stop();_saveTimer.Start();}};
        _size.SelectionChanged+=(_,_)=>ChangeOutputSize();
        foreach(var choice in new[]{_steps,_interval,_motionSize,_motionSteps,_montageClipSeconds})choice.SelectionChanged+=(_,_)=>{if(!_loading&&!_modeSettingsLoading&&!_busy&&!_syncingSizes)Checkpoint();};
        _motionSize.SelectionChanged+=(_,_)=>UpdateFrameSizeHint(_motionSize);
        _geekSize.SelectionChanged+=(_,_)=>UpdateFrameSizeHint(_geekSize);
        _h3Mode.SelectionChanged+=(_,_)=>ChangeClipMode();
        _results.SelectionChanged+=(_,_)=>{ShowResult();RefreshExportAction();};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){CloseGenerationSettings();ReleaseWorkspacePreview();}};
        IsVisibleChanged += (_, _) => { if (IsVisible) Dispatcher.BeginInvoke(CheckVisibleUltra); };
        Unloaded+=(_,_)=>{ReleaseWorkspacePreview();Checkpoint();_ = RetireHiddenScreenwriterAsync();LiterarySpellChecking.ReleaseTree(_promptInput);LiterarySpellChecking.ReleaseTree(_referenceMeaningPanel);};
    }
    public void Configure(Func<string,string> l,string root,int connections){
        var storageChanged = !string.Equals(root,_root,StringComparison.OrdinalIgnoreCase);
        _l=l;_root=root;_connections=connections;
        if(!_backgroundAttached&&ApplicationBackgroundOperations.Current is {} controller){controller.Changed+=()=>Dispatcher.BeginInvoke(RefreshActions);_backgroundAttached=true;}
        RecoverInvalidWaitingAttempt();
        if(storageChanged && IsUltra) QueueUltraCheck();
    }
    public void OpenProject(string id)
    {
        if (_busy || _openingScreenwriter || !Checkpoint()) return;
        if (_lightHost != null && id == _project.Id) return;
        if (_lightHost != null) LightLeave(false);
        _project = _store.Load(id);
        LoadFields();
        RecoverInvalidWaitingAttempt();
        QueueUltraCheck();
    }
    public bool Checkpoint()
    {
        if(_loading||_generationAttempt is not null||_lightHost != null && _project.Song.Length == 0)return true;
        try
        {
            if (_lightHost is null) Capture();
            if (_store.SaveDraft(_project) && _lightSaved != null) _lightSaved.Text = _l("LightPro.Saved");
            return true;
        }
        catch(Exception error){_status.Text=error.Message;LightNotice(error.Message);return false;}
    }
    private void Capture()
    {
        _project.Name=_name.Text;_project.Lyrics=_lyrics.Text;_project.Timings=_timings.Text;_project.Settings.Prompt=_prompt.Text;
        if(_size.SelectedItem is FrameSize size)
        {
            if (IsUltra)
            {
                var deno = _project.Settings.Deno!;
                if (SongClipUltraSwitch.Supported(deno))
                    _project.UltraSettings = _project.Settings.Deno = deno with { Width = size.Width, Height = size.Height };
            }
            else if(IsDeno) _project.Settings.Deno = new(size.Width, size.Height)
                { Accelerate = _denoManualAcceleration, Turbo = _denoTurbo.IsChecked == true,
                  SituationalTurbo = _denoTurbo.IsChecked == true && _denoSituationalTurbo,
                  Quality = _project.Settings.Deno?.Quality ?? DenoQuality.None,
                  LipSync = _project.Settings.Deno?.LipSync };
            else { _project.Settings.Width=size.Width; _project.Settings.Height=size.Height; }
        }
        if(_steps.SelectedItem is int steps)_project.Settings.Steps=steps;
        if(_interval.SelectedItem is int interval)_project.Settings.Interval=interval;
        CaptureMotionSettings();
    }
    private void LoadFields()
    {
        ShowProjectObservation();
        SongClipAttemptRetirement.ClearRetiredCheckpoint(_store, _project);
        RefreshPin();
        _loading=true;
        try{
            _name.Text=_project.Name;_lyrics.Text=_project.Lyrics;_timings.Text=_project.Timings;_prompt.Text=_project.Settings.Prompt;
            LoadOutputSize();
            _denoManualAcceleration = _project.Settings.Deno?.Accelerate == true;
            _denoSituationalTurbo = _project.Settings.Deno?.SituationalTurbo == true;
            _denoTurbo.IsChecked = _project.Settings.Deno?.Turbo == true;
            UpdateDenoAcceleration();
            _steps.SelectedItem=_project.Settings.Steps;_interval.SelectedItem=_project.Settings.Interval;
            LoadMotionSettings();RefreshEnginePresentation();
            RefreshReference();
            _results.ItemsSource=_project.Results.Select(r=>new ListBoxItem{Content=ResultLabel(r),Tag=r}).ToArray();
            if(_results.Items.Count>0)_results.SelectedIndex=_results.Items.Count-1;
            ShowResult();
            LoadIntroSetting();
            RefreshActions();
        }finally{_loading=false;}
    }
    private bool OwnOperation=>OwnOperationState is not null;
    private void RefreshActions(){RefreshGenerationActions();RefreshExportAction();RefreshIntroToggle();RefreshDirectionVision();}
    private Button Button(string key,Action action,string id="")
    {
        var b=new Button{Content=_l("SongClip."+key),Margin=new(3),Padding=new(10,7,10,7),VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(b,_l("SongClip."+key));
        if(id.Length>0)AutomationProperties.SetAutomationId(b,"SongClip."+id);b.Click+=(_,_)=>action();return b;
    }
    private TextBlock Label(string key)=>new(){Text=_l("SongClip."+key),Margin=new(3,5,3,5),TextWrapping=TextWrapping.Wrap};
    private Border Panel(UIElement child){var b=new Border{Child=child,Padding=new(10),Margin=new(5),CornerRadius=new(8)};b.SetResourceReference(Border.BackgroundProperty,"PanelBrush");return b;}
    private static void Multiline(TextBox box,string id){box.AcceptsReturn=true;box.TextWrapping=TextWrapping.Wrap;box.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;AutomationProperties.SetAutomationId(box,"SongClip."+id);}
    private async Task ImportSong(bool external = false)
    {
        if(_busy||Window.GetWindow(this) is not { } owner||
            ExternalSongImportWindow.Pick(owner,_l,external) is not { } source||!Checkpoint())return;
        _busy=true;SetInputs(false);RefreshActions();
        try{
            string? original = external ? source : null;
            if(external)
            {
                if(ExternalSongImportWindow.Open(owner,source,_l) is not { } prepared)return;
                source=prepared.Path;
            }
            await ImportPreparedSongAsync(_project, source, original);
        }catch(Exception error){_status.Text=error.Message;}
        finally{_busy=false;SetInputs(true);LoadFields();}
    }
    internal async Task ImportWorkshopSongAsync(string source)
    {
        if (_busy || OwnOperation) { _status.Text = _l("SongClip.OtherOperation"); return; }
        if (!Checkpoint()) return;
        _busy = true; SetInputs(false); RefreshActions();
        try { await ImportPreparedSongAsync(FreshProject(), source); }
        catch (Exception error) { _status.Text = error.Message; }
        finally { _busy = false; SetInputs(true); LoadFields(); }
    }

    private async Task ImportPreparedSongAsync(SongClipProject project, string source, string? original = null)
    {
        var token = ApplicationBackgroundOperations.ExitToken;
        var next = await SongClipImport.AddSongAsync(_store, project, source, token);
        if (original != null && !string.Equals(source, original, StringComparison.OrdinalIgnoreCase))
            await CreditMetadata.RememberExternalSongAsync(next, original, _l, token);
        var metadata = await SongClipSourceMetadata.ReadAsync(_store.Resolve(next.Id, next.Song), token);
        if (next.Lyrics.Length == 0) next.Lyrics = metadata.Lyrics;
        if (next.Timings.Length == 0) next.Timings = metadata.Timings;
        AdoptImportedSong(next);
        _status.Text = _l("SongClip.SongReady");
    }
    private void ImportLrc(){if(_busy)return;var d=new Microsoft.Win32.OpenFileDialog{Filter="Lyrics|*.lrc;*.txt"};if(d.ShowDialog(Window.GetWindow(this))==true){try{_timings.Text=File.ReadAllText(d.FileName);Checkpoint();}catch(Exception e){_status.Text=e.Message;}}}
    private SongClipResult? SelectedResult()=>(_results.SelectedItem as ListBoxItem)?.Tag as SongClipResult;
    private void SendSelectedResultToEditor()
    {
        if (SelectedResult() is not { } result) return;
        MusicPerformedLine[]? cues = null;
        try
        {
            var snapshot = _store.Resolve(_project.Id, $"attempts/{result.Id}/snapshot.json");
            if (File.Exists(snapshot) && JsonSerializer.Deserialize<SongClipAttempt>(File.ReadAllText(snapshot)) is { } attempt &&
                attempt.Id == result.Id && attempt.ProjectId == _project.Id)
                cues = attempt.ConfirmedTiming;
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        { OwnedProcessRegistry.Log("song_clip_subtitles_not_available", "SongClip", detail: error.GetType().Name); }
        EditorRequested?.Invoke(_store.Resolve(_project.Id, result.File), cues);
    }
    private async Task StartAsync(SongClipAttempt? restoredAttempt=null,BackgroundOperationState? restored=null,CancellationToken token=default)
    {
        try{
            if (restoredAttempt is null
                ? !SongClipVariantCatalog.CanGenerateModel(_project.Model, _project.Settings.Motion.Mode)
                : !SongClipVariantCatalog.CanGenerateModel(restoredAttempt.Model, restoredAttempt.Settings.Motion.Mode)) {
                _status.Text=_l(SongClipVariantCatalog.RetiredMessageKey);return;
            }
            RecoverInvalidWaitingAttempt();
            if(restored is null&&OwnOperationState is {} own&&ApplicationBackgroundOperations.Current is {} c){if(CanResume(own)){await c.RetryPausedRetirementAsync(ApplicationBackgroundOperations.RetireModelsAsync);await c.ResumeAsync(own.Id,ApplicationBackgroundOperations.ExitToken);}return;}
            await StartCoreAsync(restoredAttempt,restored,token);
        }
        catch(Exception error){_status.Text=FormatEngineFailure(error);}
    }
    private async Task StartCoreAsync(SongClipAttempt? restoredAttempt,BackgroundOperationState? restored,CancellationToken token)
    {
        if(_busy||!Checkpoint()||_project.Song.Length==0)return;
        if(restored is null&&ApplicationBackgroundOperations.Current is { BlocksNewWork:true } background){background.ReportBlocked();_status.Text=_l("SongClip.OtherOperation");return;}
        // A new launch of an old project must not revive its obsolete planning workflow.
        // Tray and pause-button continuations carry the original snapshot instead.
        var upgrade = restoredAttempt is null && IsDeno && _project.NewDirection != true;
        if (restoredAttempt is null && !await ResolveStartReferencesAsync()) return;
        var attempt=SelectStartAttempt(restoredAttempt, fresh: upgrade);
        if (restored is null && restoredAttempt?.ApprovedScript is not null)
            attempt = SongClipApprovedResume.Resolve(_store, _project, attempt);
        if(!TryValidateStartAttempt(attempt))return;
        if (!PrepareClipComponents(attempt)) return;
        _cancel=CancellationTokenSource.CreateLinkedTokenSource(token);_busy=true;_stopRequested=false;_deviceSummary="";SetInputs(false);RefreshActions();_started=DateTimeOffset.UtcNow;_fraction=0;_clock.Start();_progressTimer.Start();
        _restoreProgress = new();
        var watchResult = "Failed";
        try{
            var song = _store.Resolve(attempt.ProjectId, attempt.Song);
            var fresh = restoredAttempt is null && attempt.Id != _project.PendingAttemptId;
            using var audioLease = fresh || attempt.ConfirmedAudioHash is not null ? File.OpenRead(song) : null;
            if (fresh) attempt = await ConfirmStartTimingAsync(attempt, song, _cancel.Token);
            else if (attempt.ConfirmedAudioHash is { } hash && !hash.Equals(
                await MusicLyricsTimingMetadata.AudioPayloadHashAsync(song, _cancel.Token), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SongClip.VisualPlanMismatch");
            _store.EnsureAttemptSnapshot(attempt);
            if (fresh) _project.NewDirection = attempt.NewDirection;
            _project.PendingAttemptId = attempt.Id;
            _project.RecordRun(attempt, "running");
            _store.Save(_project);
            ShowGenerationInputs(attempt);
            var preview = BeginLivePreview(attempt);
            var result=await ApplicationBackgroundOperations.RunAsync(attempt.Model==InfiniteTalkRunner.ModelId?InfiniteTalkRunner.Kind:attempt.Model=="h3_music_context"?H3MusicRunner.Kind:SongClipAttempt.Kind,EngineName(attempt.Model),attempt.ProjectId,attempt,
                async ct =>
                {
                    SongClipRecovery.Current?.Listen(QueueGenerationProgress);
                    using var inspection = ObserveInspection(attempt);
                    var output = await RunEngineAsync(attempt, QueueGenerationProgress, ct, preview);
                    SongClipRecovery.Current?.Work("publish");
                    var published = await _store.PublishAsync(attempt.ProjectId, output, ct);
                    if (GenerationHistory.CurrentMeasure is { } history)
                    {
                        history.ProjectName = _project.Name;
                        history.Outputs = GenerationHistory.MediaPaths([_store.Resolve(attempt.ProjectId, published.File)]);
                    }
                    return published;
                },_cancel.Token,restored,historyProjectName: _project.Name);
            result = result with { GeneratedWith = MusicSongMetadata.AppVersion };
            if (!_project.Results.Any(r => r.Id == result.Id))
            {
                _project.Results.Add(result);
                var credits = _project.Credits ?? new();
                var details = credits.For(result.Id);
                _project.Credits = credits.WithDetails(result.Id, details with { Passport = CreditPassport.Capture(_l) });
            }
            _project.RecordRun(attempt, "ready");
            _project.PendingAttemptId = "";
            _store.Save(_project);
            await Task.Run(() => _store.ReleasePublished(attempt.ProjectId, result));
            watchResult = "Done";
            _stage = _l("SongClip.Complete");
            _fraction = 1;
        }
        catch (OperationCanceledException)
        {
            watchResult = _stopRequested || OwnOperationState is null ? "Stopped" : "Paused";
            RecordInterruption(attempt, _stopRequested ? "stopped" : "paused");
            _stage = _l("SongClip.Canceled");
        }
        catch(AIHub.Services.VideoPreparation.VideoStructuredContextException error)
        {RecordInterruption(attempt, "failed");_stage=string.Format(System.Globalization.CultureInfo.CurrentCulture,_l("SongClip.PlanningContextSize"),error.RequiredTokens,error.Capacity);}
        catch(Exception error){RecordInterruption(attempt, "failed");_stage=FormatEngineFailure(error);}
        finally
        {
            _generationAttempt = null;
            RefreshGenerationInspection(null);
            _progressTimer.Stop();FlushGenerationProgress(preserveStage:true);EndLivePreview(watchResult);
            _busy=false;SetInputs(true);_clock.Stop();_cancel.Dispose();_cancel=null;LoadFields();UpdateStatus();
        }
    }

    private async Task<bool> ResolveStartReferencesAsync()
    {
        if (IsNewDirection) return await ReviewInheritedReferencesAsync() && VerifyDirectionReferences() && await ReviewCastAsync();
        var references = SongClipReferences.For(_project);
        var descriptions = references.Select(reference => new VideoReferenceDescription(
            reference.File, Path.GetFileName(_store.Resolve(_project.Id, reference.File)), reference.Description)).ToArray();
        var resolved = VideoReferenceDescriptionsWindow.Resolve(this, _l, descriptions);
        if (resolved is null) return false;
        if (resolved != descriptions)
        {
            _project.References = references.Select((reference, index) => reference with { Description = resolved[index].Text }).ToArray();
            _store.Save(_project);
            RefreshReference();
        }
        return true;
    }

    private static async Task<SongClipAttempt> ConfirmStartTimingAsync(SongClipAttempt attempt, string song, CancellationToken token)
    {
        var timing = await SongClipSourceMetadata.TryReadVerifiedAsync(song, token);
        return timing is null ? attempt : attempt.WithVerifiedTiming(timing);
    }
    public async Task ResumeAsync(BackgroundOperationState state,CancellationToken token)
    {
        if (_lightHost != null) { if (!Checkpoint()) return; LightLeave(false); }
        // A tray resume must never replace a draft in the middle of component verification.
        if (_ultraChecking is { } check) await check.Task.WaitAsync(token);
        var attempt=state.Input.Deserialize<SongClipAttempt>()??throw new InvalidDataException("Missing song-clip checkpoint.");
        if (SongClipVariantCatalog.IsRetired(attempt)) throw new InvalidOperationException(_l(SongClipVariantCatalog.RetiredMessageKey));
        _project=_store.Load(attempt.ProjectId);LoadFields();if(RecoverInvalidWaitingAttempt())return;await StartAsync(attempt,state,token);
    }
    private void UpdateStatus(){UpdateWatchStatus();_progress.Value=_fraction*100;if(OwnOperationState is {Phase:BackgroundOperationPhase.Paused}){_status.Text=_l("SongClip.Paused");return;}var elapsed=DateTimeOffset.UtcNow-_started;_status.Text=(_busy&&_deviceSummary.Length>0&&_stage!=_deviceSummary?_deviceSummary+" · ":"")+_stage+(_busy?$" · {elapsed:hh\\:mm\\:ss} · {_fraction:P0}":"");}
    private void SetInputs(bool enabled)
    {
        foreach (var control in new Control[] { _name, _prompt, _model, _size, _steps, _interval,
            _motionSize, _motionSteps, _h3Mode, _montageClipSeconds, _geekSize, _geekSteps, _geekCardSteps,
            _geekSeconds, _geekStrength, _infiniteSize, _infiniteSteps, _infiniteAudioCfg, _infiniteVramReserve })
            control.IsEnabled = enabled;
        _model.IsEnabled = enabled && !IsUltra;
        var canRead = enabled || _generationAttempt is not null;
        _lyrics.IsEnabled = _timings.IsEnabled = canRead;
        _lyrics.IsReadOnly = _timings.IsReadOnly = !enabled;
        SetReferenceInputs(enabled, canRead);
    }
}
