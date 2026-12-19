using AIHub.Services;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Panel = System.Windows.Controls.Panel;
using MessageBox = System.Windows.MessageBox;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using DataFormats = System.Windows.DataFormats;
using static AIHub.Services.SoundWorkshopAudio;

namespace AIHub.Controls;

public partial class SoundWorkshopView
{
    Window Owner => Window.GetWindow(this);
    void Note(string message)
    {
        if (_disposed) return;
        Status.Text = (_unsaved ? T("Unsaved")+" · " : "")+message;
        Status.ToolTip=Status.Text;
    }

    bool Ask(string text) => MessageBox.Show(Owner,text,T("Title"),MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;

    string TranslateError(Exception error)
    {
        string msg=error.Message;
        if(msg.StartsWith("SoundWorkshop.") || msg.StartsWith("Music.") || msg.StartsWith("Background.")) msg=_text(msg);
        if(error is MissingSeparatorException missing) msg+=$" ({missing.MissingBytes/1048576d:N1} MB)";
        return msg;
    }

    void Error(Exception error)
    {
        if(_disposed) return;
        string message=TranslateError(error);
        Note(message);
        MessageBox.Show(Owner,message,T("Title"),MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    void Menu(string title,IEnumerable<(string Name,Action Action)> options)
    {
        var menu=new ContextMenu{ Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            PlacementTarget=this, MaxHeight=Math.Min(520,SystemParameters.WorkArea.Height*.8), MaxWidth=650 };
        System.Windows.Automation.AutomationProperties.SetName(menu,title);
        foreach(var (name,action) in options)
        {
            var item=new MenuItem{Header=new TextBlock{Text=name,TextTrimming=TextTrimming.CharacterEllipsis},Padding=new Thickness(9,7,9,7)};
            item.Click+=(_,_)=>Run(action); menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }

    string? Input(string title,string current)
    {
        var dialog=new Window{Owner=Owner,Title=title,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=420,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,
            Background=(Brush)FindResource("PanelBrush"),Foreground=Foreground};
        var stack=new StackPanel{Margin=new Thickness(18)};
        var box=new TextBox{Text=current,Padding=new Thickness(8),Margin=new Thickness(0,0,0,12),MaxLength=110};
        stack.Children.Add(box);
        var ok=new Button{Content=T("Apply"),IsDefault=true,Padding=new Thickness(12,5,12,5)};
        ok.Click+=(_,_)=>dialog.DialogResult=true;
        stack.Children.Add(ok); dialog.Content=stack;
        dialog.Loaded+=(_,_)=>{box.Focus(); box.SelectAll();};
        return dialog.ShowDialog()==true ? box.Text.Trim() : null;
    }

    async void Work(string reason,Func<CancellationToken,Task> run,Action? finished=null)
    {
        if(_disposed || _work!=null) return;
        _player?.Pause(); _render?.Cancel();
        var cts=_work=new CancellationTokenSource();
        Reason.Text=reason; WaitPane.Visibility=Visibility.Visible; Body.IsEnabled=false;
        try { using var audit=ComponentAudit.CaptureOperation(); await run(cts.Token); }
        catch(OperationCanceledException) { Note(T("Cancelled")); return; }
        catch(Exception ex) { Error(ex); return; }
        finally
        {
            _work=null; cts.Dispose();
            WaitPane.Visibility=Visibility.Collapsed; Body.IsEnabled=true;
        }
        if(finished!=null) Run(finished);
    }

    string[] Pick(bool many)
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Title=T(many?"Open":"AddMusic"),Multiselect=many,
            Filter="WAV, FLAC, MP3, Opus|*.wav;*.flac;*.mp3;*.opus"};
        return dialog.ShowDialog(Owner)==true ? dialog.FileNames : [];
    }
    void Browse() => Import(Pick(true));
    void Import(string[] paths)
    {
        if(paths.Length==0) return;
        if(paths.Length>2){ Note(T("MaxTwo")); return; }
        string voice=paths[0];
        string? music=paths.ElementAtOrDefault(1);
        if(music==null)
        {
            Menu(T("Open"),[
                (T("VoiceOnly"),()=>New(voice,null,false)),
                (T("Separate"),()=>New(voice,null,true)),
                (T("AddMusic"),()=>{ if(Pick(false).FirstOrDefault() is { } path) New(voice,path,false); })
            ]);
        }
        else Menu(T("Voice"),[
            (T("Voice")+" · "+Path.GetFileName(voice),()=>New(voice,music,false)),
            (T("Voice")+" · "+Path.GetFileName(music),()=>New(music,voice,false))
        ]);
    }

    void New(string voice,string? music,bool separate)
    {
        if(string.Equals(voice,music,StringComparison.OrdinalIgnoreCase)) { Note(T("Different")); return; }
        var source=new SoundWorkshopSource(Guid.NewGuid().ToString("N"),Path.GetFileNameWithoutExtension(voice),
            separate?voice:"",separate?null:voice,music);
        Open(source,false,separate);
    }

    void Tracks()
    {
        if(_project?.Source is not { VoicePath: { } path } s) return;
        var options=new List<(string,Action)>
        {
            (T("Voice")+" · "+Path.GetFileName(path),()=>Monitor(SoundMonitor.Voice)),
            (T("AddMusic"),()=>{ if(Pick(false).FirstOrDefault() is { } song) New(path,song,false); })
        };
        if(s.MusicPath is { } music)
        {
            options.Add((T("Music")+" · "+Path.GetFileName(music),()=>Monitor(SoundMonitor.Music)));
            options.Add((T("Swap"),()=>New(music,path,false)));
            options.Add((T("Offset")+" · "+Math.Round(1000d*_plan.Offset/Rate)+" ms",()=>
            {
                string? value=Input(T("Offset"),Math.Round(1000d*_plan.Offset/Rate).ToString());
                if (value==null) return;
                if(!int.TryParse(value,out int ms) || ms < -600000 || ms>600000){ Note(T("OffsetHelp")); return; }
                Commit(_plan with { Offset=(int)Math.Round(ms*(double)Rate/1000) });
            }));
        }
        Menu(T("Tracks"),options);
    }

    void Projects()
    {
        MusicWorkshopBridge.RetryPending();
        var list=SoundWorkshopStore.List<SoundProject>(out int errors);
        if(errors>0) Note(T("Damaged"));
        if(list.Count==0) { if(errors==0) Note(T("Empty")); return; }
        var options=new List<(string,Action)>();
        foreach(var p in list.OrderByDescending(x=>x.Saved))
        {
            var source=p.Source;
            string name=$"{source.Artist}  {source.Title}  ·  {p.Saved.LocalDateTime:g}  ·  {source.Id[..Math.Min(6,source.Id.Length)]}";
            options.Add((name.Trim(),()=>Open(source)));
        }
        Menu(T("Projects"),options);
    }

    internal bool TryShowResult(SoundWorkshopSource source)
    {
        if(_project?.Source.Id==source.Id) return true;
        if(_work!=null || (_unsaved && !Save(true))) return false;
        Run(()=>Open(source));
        return true;
    }

    void Open(SoundWorkshopSource source,bool fromPlayer=false,bool requested=false)
    {
        if(_unsaved && !Save(true) && !Ask(T("Discard"))) return;
        var saved=SoundWorkshopStore.Get(source.Id);
        var state=saved;
        SoundProject? draft;
        try { draft=SoundWorkshopStore.Get(source.Id,true); }
        catch(System.Text.Json.JsonException) { if(saved==null || !Ask(T("SkipDraft"))) return; draft=null; }
        if (draft!=null && (saved==null || draft.Saved>saved.Saved) && Ask(T("Restore")+" "+draft.Saved.LocalDateTime.ToString("g")+"?"))
            state=draft;
        double position=source.PositionSeconds;
        source=state?.Source ?? source;
        bool separate=source.VoicePath==null;
        if (separate && !requested && !Ask(T("Offer"))) return;
        string? reopen=null;
        Work(T(separate?"Separating":"Loading"),async token=>
        {
            if(separate)
            {
                var files=await SeparateAsync(source.MixPath,token,title:T("Separating"),project:source);
                source=source with {VoicePath=files.VoicePath,MusicPath=files.MusicPath};
            }
            if(!File.Exists(source.VoicePath) || (source.MusicPath!=null && !File.Exists(source.MusicPath)))
            {
                if (state?.Export is { } audio && File.Exists(audio) && Ask(T("UseCopy")))
                {
                    reopen=audio;
                    return;
                }
                throw new FileNotFoundException(T("Missing"));
            }
            var voice=await LoadAsync(source.VoicePath!,token);
            var music=source.MusicPath==null ? Array.Empty<float>() : await LoadAsync(source.MusicPath,token);
            float[]? mix=null;
            if(File.Exists(source.MixPath))
            {
                try { mix=await LoadAsync(source.MixPath,token); }
                catch(Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { mix=null; }
            }
            token.ThrowIfCancellationRequested();
            var plan=state?.Plan??SoundPlan.Empty;
            if(state?.Version>1 || !plan.Levels.IsValid ||
                plan.Global.Concat(plan.Regions.SelectMany(r=>r.Effects)).Any(e=>!_rows.ContainsKey(e.Id)))
                throw new InvalidDataException(T("Damaged"));
            SoundWorkshopStore.Register(source);
            _project=state ?? SoundWorkshopStore.Get(source.Id)!;
            _take=new(voice,music,mix); _plan=plan; _player?.Dispose();
            Wave.FadeBus=null;
            _player=new WorkshopPlayer(_take){Offset=plan.Offset,Levels=plan.Levels,Monitor=music.Length==0 ? SoundMonitor.Voice : SoundMonitor.Together};
            _player.Position=fromPlayer ? (int)(position*Rate) : _project.Position;
            _undo.Clear(); _redo.Clear(); _cache.Clear(); _heard=null; _heardPlan=null; _unsaved=false;
            bool Valid(int start,int end) => start<end && start>=_take.Start(plan.Offset) && end<=_take.End(plan.Offset);
            Wave.Range=Valid(_project.Start,_project.End) ? (_project.Start,_project.End) : null;
            Wave.Loop=Valid(_project.LoopStart,_project.LoopEnd) ? (_project.LoopStart,_project.LoopEnd) : null;
            _player.Loop=Wave.Loop;
            _local=Wave.Range!=null && !_project.WholeSong; _shown=null;
            Wave.Update(_take,plan,_tool); RefreshBar(); Tick();
            string hint=separate ? T("Separated") : T("WaveHelp");
            if(music.Length>0 && Math.Abs(voice.Length-music.Length)>Rate/10)
                hint=T("Voice")+" "+SoundWave.Time(voice.Length/2)+" · "+T("Music")+" "+SoundWave.Time(music.Length/2)+" · "+T("Unequal");
            Note(hint);
        },()=>
        {
            if(reopen!=null) Import([reopen]);
            else if(_plan.Global.Length>0 || _plan.Regions.Length>0) Prepare(false);
        });
    }

    bool Save(bool draft)
    {
        if (_project==null) return true;
        var s=Wave.Range??(0,0); var loop=Wave.Loop??(0,0);
        _project=_project with { Plan=_plan, Position=Position, Saved=DateTimeOffset.Now,
            Start=s.Item1,End=s.Item2,LoopStart=loop.Item1,LoopEnd=loop.Item2,WholeSong=Scope==null };
        try
        {
            SoundWorkshopStore.Save(_project,draft);
            _unsaved=false;
            if(!draft) Note(T("Saved"));
            return true;
        }
        catch(Exception error)
        {
            _unsaved=true; Note(TranslateError(error)); return false;
        }
    }
}
