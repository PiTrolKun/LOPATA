using System.IO;
using System.Security.Cryptography;
using System.Windows;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.MusicScore;
using AIHub.Services.MusicLora;
using MessageBox=System.Windows.MessageBox;

namespace AIHub.Controls;

public sealed class MusicScoreController : IDisposable
{
    private readonly MusicWorkspaceControl _view;
    private readonly MusicGenerationJobs _jobs;
    private MusicScoreWindow? _window;
    private int _lastTab;
    private Func<string,string> _l=k=>k;
    private string _modelsRoot="";
    private Task? _run;
    private bool _disposed;
    private bool _reviewingIntro;
    private bool _stopAfterCurrent;
    private readonly HashSet<string> _shownErrors=[];
    public event Action? Changed;
    public MusicScoreWorkspace State=>_view.Generation.Scores;
    public bool Running=>_run is {IsCompleted:false};
    public bool Busy=>_view.Projects.Busy&&!Running;
    public MusicExpertSettings Expert=>_view.Generation.ExpertSettings;
    internal bool IsFlash => MusicFlashCatalog.IsFlash(_view.Generation.Variation);
    internal MusicExpertSettings SongSettings(MusicScoreWorkspace scores)
    {
        // A selected Flash score needs full mode for this job only. Keep the
        // user's automatic composition preference intact when clearing the score.
        var settings = Expert;
        if (IsFlash && scores.Enabled) settings.Values["abc"] = 1;
        return settings;
    }
    public string Lyrics=>IsFlash && _view.Wishes.State.Instrumental ? "" : _view.Editor.Lyrics;
    public string Style=>_view.Wishes.RequestStyle;
    public MusicLoraUse[] Loras=>_view.Lora.Capture();
    public MusicScoreController(MusicWorkspaceControl view,MusicGenerationJobs jobs) {
        _view=view;_jobs=jobs;
        view.Generation.ScorePlansButton.Click+=(_,_)=>Open();
    }
    public void Configure(string root)=>_modelsRoot=root;
    internal void CloseForModelChange() => _window?.Close();
    public void Localize(Func<string,string> l)=>_l=l;
    public void Open(int? tab=null) {
        if(_disposed)return;
        if(MusicAceCatalog.IsAce(_view.Generation.Variation)){_view.AceIdeas.Open();return;}
        if(MusicFtwCatalog.IsFtw(_view.Generation.Variation)){_ = OpenFtwIntroAsync();return;}
        if(_window is not null){_window.Activate();if(tab is {} selected)_window.SelectTab(selected);return;}
        _window=new(this,_l){Owner=Window.GetWindow(_view)};
        var window=_window;
        window.Closed+=(_,_)=>{_lastTab=window.SelectedTab;_window=null;};
        window.SelectTab(tab??_lastTab);window.Show();
    }

    private async Task OpenFtwIntroAsync()
    {
        if (_reviewingIntro || Busy) return;
        _reviewingIntro = true;
        try
        {
            if (_view.Player.CurrentTrack is not { JobId: { } jobId } track)
                throw new InvalidDataException("Music.Ftw.Intro.NoScore");
            var source = _jobs.Load(jobId);
            if (track.Variant < 0 || track.Variant >= source.Variants.Length)
                throw new InvalidDataException("Music.Ftw.Intro.NoScore");
            var project = _view.Projects.Current.Id;
            _view.Status.AppendLog(_l("Music.Ftw.Intro.Checking"));
            var review = await MusicFtwIntro.ReviewAsync(source, source.Variants[track.Variant], ApplicationBackgroundOperations.ExitToken);
            if (_disposed || _view.Projects.Current.Id != project || !MusicFtwCatalog.IsFtw(_view.Generation.Variation)) return;
            var state = State;
            var alreadyApplied = state.Enabled && state.Versions.Any(version =>
                version.Origin == MusicFtwIntro.Origin && state.Selected.Contains(version.Id));
            var dialog = new MusicFtwIntroWindow(review, _l, alreadyApplied) { Owner = Window.GetWindow(_view) };
            if (dialog.ShowDialog() != true) return;
            if (dialog.UseOriginal)
            {
                Update(state with { Enabled = false });
                return;
            }
            if (review.Proposal is not { } proposal) return;
            var binding = MusicScoreVersion.Bind(source.Style, source.Lyrics, source.Expert.Cot, source.Loras);
            if (binding != MusicScoreVersion.Bind(Style, Lyrics, Expert.Cot, Loras))
                throw new InvalidDataException("Music.Score.InputChanged");
            var hash = MusicScoreVersion.Stamp(proposal);
            var version = state.Versions.FirstOrDefault(item =>
                item.Origin == MusicFtwIntro.Origin && item.Hash == hash && item.InputHash == binding);
            if (version is null)
            {
                if (state.Versions.Length >= 128) throw new InvalidDataException("Music.Score.HistoryFull");
                version = new MusicScoreVersion
                {
                    Name = _l("Music.Ftw.Intro.Proposal"), Origin = MusicFtwIntro.Origin, Abc = proposal,
                    Hash = hash, InputHash = binding, Cot = source.Expert.Cot,
                    RuntimeRevision = source.RuntimeRevision, RuntimePack = source.RuntimePack,
                    ModelRevision = source.ModelRevision
                };
                state = state with { Versions = [.. state.Versions, version] };
            }
            var next = state with { Selected = [version.Id], Enabled = true, Keep = false, FollowSections = false, LyricTiming = false };
            MusicScorePipeline.Validate(next, _view.Generation.Variation, Expert, _view.Generation.AudioTask, _view.Generation.Melody, Lyrics);
            Update(next);
            _view.Status.AppendLog(_l("Music.Ftw.Intro.Applied"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_disposed) Error(ex); }
        finally { _reviewingIntro = false; }
    }

    public void Update(MusicScoreWorkspace next) {
        if(Busy)throw new InvalidOperationException("Music.Generation.OtherOperation");
        if(next.Enabled&&next.Selected.Length==0)throw new InvalidDataException("Music.Score.NeedSelection");
        next.Validate();_view.Generation.Scores=next;_view.Projects.SaveScores(_view.Projects.Current.Id);Changed?.Invoke();
    }
    public void ReplaceDraft(string id,string draft) => Update(State with {Versions=State.Versions.Select(v=>v.Id==id?v with {Draft=draft}:v).ToArray()});
    public async Task<MusicScoreVersion> AddAsync(string abc,string origin,string? parent=null,string? name=null,MusicScoreVersion? provenance=null) {
        if(State.Versions.Length>=128)throw new InvalidDataException("Music.Score.HistoryFull");
        var old=State.Versions.FirstOrDefault(v=>v.Id==parent)??provenance;
        var cot=IsFlash?"full":old?.Cot??(Expert.Cot=="off"?"full":Expert.Cot);
        // An explicit import/apply binds the score to the current song, never to an external path.
        _=await MusicScoreNative.InspectAsync(abc,ApplicationBackgroundOperations.ExitToken);
        var text=IsFlash?abc:await MusicScoreNative.MarkAsync(abc,MusicLoraCatalog.EffectiveStyle(Style,Loras),Lyrics,cot,State.Keep,ApplicationBackgroundOperations.ExitToken);
        var version=new MusicScoreVersion {Parent=parent,Name=name??(State.Versions.Length+1).ToString(),Origin=origin,Abc=text,
            Hash=MusicScoreVersion.Stamp(text),Cot=cot,InputHash=MusicScoreVersion.Bind(Style,Lyrics,cot,Loras),
            RuntimeRevision=old?.RuntimeRevision,RuntimePack=old?.RuntimePack,ModelRevision=old?.ModelRevision,Seed=old?.Seed};
        Update(State with {Versions=[..State.Versions,version],Selected=[version.Id]});return version;
    }
    public async Task FromMidiAsync() {
        var melody=_view.Generation.Melody;
        if(melody.Notes.Length==0)throw new InvalidDataException("Music.Midi.Empty");
        await AddAsync(AIHub.Services.MusicMidi.MusicMelodyAbc.Build(melody),"midi",provenance:new(){Cot="melody"});
    }
    public async Task FromSongAsync() {
        var track=_view.Player.CurrentTrack;
        if(track?.JobId is null)throw new InvalidDataException("Music.Score.NoSongPlan");
        var job=_jobs.Load(track.JobId);var variant=job.Variants[track.Variant];
        var path=variant.EffectivePlanFile??variant.PlanFile;
        if(path is null)throw new InvalidDataException("Music.Score.NoSongPlan");
        var abc=await File.ReadAllTextAsync(path);
        var hash=variant.EffectivePlanHash??variant.PlanHash;
        if(MusicScoreVersion.Stamp(abc)!=hash)throw new InvalidDataException("Music.Score.Invalid");
        await AddAsync(abc,"song",name:track.Title,provenance:new(){Cot=job.Expert.Cot,RuntimeRevision=job.RuntimeRevision,RuntimePack=job.RuntimePack,
            ModelRevision=job.ModelRevision,Seed=variant.LanguageSeed});
    }
    public async Task PlanAsync(int count,string cot) {
        if(Running)return;
        if(State.Versions.Length+count>128)throw new InvalidDataException("Music.Score.HistoryFull");
        if(ApplicationBackgroundOperations.Current is {HasPending:true,State.Kind:MusicScorePlanWork.Kind} pending) {
            await pending.ResumeAsync(ApplicationBackgroundOperations.ExitToken);return;
        }
        if(ApplicationBackgroundOperations.Current is {BlocksNewWork:true} blocker){blocker.ReportBlocked();throw new InvalidOperationException("Music.Generation.OtherOperation");}
        if(!MusicScorePipeline.Supported(_view.Generation.Variation))throw new InvalidDataException("Music.Score.Unsupported");
        var input=_view.Projects.Capture();var expert=input.Expert.Snapshot();
        if(IsFlash) { expert.Values["abc"]=1; input=input with {Lyrics=Lyrics}; }
        else expert.Values["cot"]=cot=="melody"?1:0;
        var flags=State with {Enabled=false,Selected=[],Versions=[],PendingWorkId=null};
        MusicScorePipeline.Validate(flags,input.Variation,expert,null,null,input.Lyrics);
        input=input with {Expert=expert,Scores=flags,AudioTask=new(),Melody=new()};
        var (revision,pack)=IsFlash ? (MusicFlashCatalog.SourceRevision,MusicFlashCatalog.RuntimeRevision)
            : (MusicStudioRuntime.SelectedProfile.Revision,MusicStudioRuntime.SelectedProfile.Pack);
        var work=new MusicScorePlanRequest(Guid.NewGuid().ToString("N"),_view.Projects.Current.Id,_modelsRoot,input,Style,Loras,
            revision,pack,Enumerable.Range(0,Math.Clamp(count,1,8)).Select(i=>new MusicScoreCandidate(
                expert.Integer("lm_seed")<0?RandomNumberGenerator.GetInt32(1,int.MaxValue):(int)(((long)expert.Integer("lm_seed")+i)%int.MaxValue))).ToArray());
        MusicScorePlanWork.Save(work);Update(State with {PendingWorkId=work.Id});
        _run=RunAsync(work,null,ApplicationBackgroundOperations.ExitToken);await _run;
    }
    public Task ResumeAsync(BackgroundOperationState state,CancellationToken token) {
        var id=state.Input.GetProperty("Id").GetString()!;var work=MusicScorePlanWork.Load(id);
        if(_view.Projects.Current.Id!=work.ProjectId)_view.Projects.Open(work.ProjectId);
        _run=RunAsync(work,state,token);return _run;
    }
    public async Task PauseAsync() {
        if(ApplicationBackgroundOperations.Current is {State.Kind:MusicScorePlanWork.Kind} controller)await controller.PauseAsync();
    }
    private async Task RunAsync(MusicScorePlanRequest work,BackgroundOperationState? restored,CancellationToken token) {
        _view.Projects.SetBusy(true);Changed?.Invoke();
        _stopAfterCurrent=false;
        IMusicYueWorker worker=MusicFlashCatalog.IsFlash(work.Input.Variation)
            ?new MusicFlashWorker(work.ModelsRoot):new MusicStudioWorker();
        worker.Log+=text=>_view.Dispatcher.Invoke(()=>_view.Status.AppendLog(text));
        try {
            await MusicScorePlanWork.RunAsync(work,worker,changed=>_view.Dispatcher.Invoke(()=>Accept(changed)),token,restored,()=>_stopAfterCurrent);
            Accept(MusicScorePlanWork.Load(work.Id));
        } catch(OperationCanceledException) { }
        catch(Exception error) {Error(error);}
        finally {_view.Projects.SetBusy(false);Changed?.Invoke();}
    }
    private void Accept(MusicScorePlanRequest work) {
        if(_view.Projects.Current.Id!=work.ProjectId)throw new InvalidDataException("Music.Score.InputChanged");
        var current=State;var versions=current.Versions.ToList();
        for(var index=0;index<work.Candidates.Length;index++) {
            var candidate=work.Candidates[index];
            if(candidate.Version is {} version && versions.All(v=>v.Id!=version.Id))versions.Add(version);
            if(candidate.Error is {} error) {
                var errorId=MusicScoreVersion.Stamp(work.Id+":"+index)[..32].ToLowerInvariant();
                if(versions.All(v=>v.Id!=errorId))versions.Add(new(){Id=errorId,Name=(index+1)+" · "+_l("Music.Score.PlanFailed"),Origin="generated",Abc="",Hash=MusicScoreVersion.Stamp(""),
                    InputHash=MusicScoreVersion.Bind(work.Style,work.Input.Lyrics,work.Input.Expert.Cot,work.Loras),Cot=work.Input.Expert.Cot,
                    WorkId=work.Id,WorkIndex=index,Seed=candidate.Seed,Error=error[..Math.Min(error.Length,4096)]});
                if(_shownErrors.Add(errorId))_view.Status.AppendLog(_l("Music.Score.PlanFailed")+" "+(error.StartsWith("Music.")?_l(error):error));
            }
        }
        var done=work.Candidates.All(c=>c.Version is not null||c.Error is not null);
        // Persist while our own operation holds the project busy. The project ID is checked above.
        _view.Generation.Scores=current with {Versions=versions.ToArray(),PendingWorkId=done?null:work.Id};
        _view.Projects.SaveScores(work.ProjectId);Changed?.Invoke();
    }
    public async Task StartSongsAsync() {
        if(Running) {
            if(MessageBox.Show(Window.GetWindow(_view),_l("Music.Score.StopThenSongs"),_l("Music.Score.Plans"),MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            _stopAfterCurrent=true;await _run!;
        }
        if(ApplicationBackgroundOperations.Current is {BlocksNewWork:true} blocker){blocker.ReportBlocked();throw new InvalidOperationException("Music.Score.WaitPlans");}
        var state=State with {Enabled=true};
        if(!EnsureMode(state))return;
        var options=_view.Generation.Options;
        MusicScorePipeline.Validate(state,_view.Generation.Variation,SongSettings(state),options.AudioTask,options.Melody,Lyrics);
        var count=state.Selected.Length*options.Variants;
        if(count>8)throw new InvalidDataException("Music.Score.TooManySongs");
        if(MessageBox.Show(Window.GetWindow(_view),string.Format(_l("Music.Score.ConfirmSongs"),count),_l("Music.Score.Plans"),MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return;
        Update(state);_window?.Close();var projectId=_view.Projects.Current.Id;
        var variation=_view.Generation.Variation;
        await _view.Session.EnsureRuntimeReadyAsync();
        if(_view.Projects.Current.Id!=projectId||_view.Generation.Variation!=variation)throw new InvalidDataException("Music.Score.InputChanged");
        if(_view.Generation.StartPause is {} start)await start();
    }
    public bool ApplySelected() {
        var state=State with {Enabled=true};if(!EnsureMode(state))return false;
        var options=_view.Generation.Options;
        MusicScorePipeline.Validate(state,_view.Generation.Variation,SongSettings(state),options.AudioTask,options.Melody,Lyrics);
        Update(state);return true;
    }
    private bool EnsureMode(MusicScoreWorkspace state) {
        if(!MusicScorePipeline.Supported(_view.Generation.Variation))throw new InvalidDataException("Music.Score.Unsupported");
        if(state.Selected.Length==0)throw new InvalidDataException("Music.Score.NeedSelection");
        var modes=state.Selected.Select(id=>state.Versions.Single(v=>v.Id==id).Cot).Distinct().ToArray();
        if(modes.Length!=1||IsFlash&&modes[0]!="full")throw new InvalidDataException("Music.Score.CotMismatch");
        if(IsFlash||Expert.Cot==modes[0])return true;
        if(MessageBox.Show(Window.GetWindow(_view),string.Format(_l("Music.Score.ChangeMode"),_l("Music.Score."+(modes[0]=="full"?"Full":"Melody"))),
            _l("Music.Score.Plans"),MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return false;
        var expert=Expert;
        expert.Values["cot"]=modes[0]=="full"?0:1;
        _view.Generation.SetExpertSettings(expert);return true;
    }
    public void Error(Exception error)=>MessageBox.Show(Window.GetWindow(_view),error.Message.StartsWith("Music.")?_l(error.Message):_l("Music.Score.Invalid")+"\n\n"+error.Message,
        _l("Music.Score.Plans"),MessageBoxButton.OK,MessageBoxImage.Warning);
    public void Dispose(){_disposed=true;_window?.Close();}
}
