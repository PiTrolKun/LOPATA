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
    readonly LinkedList<(SoundPlan Plan,int Start,int End,SoundPreview Audio)> _cache = new();
    SoundPreview? _heard;
    SoundPlan? _heardPlan;

    void Commit(SoundPlan next)
    {
        if (_take==null || next==_plan) return;
        _undo.Push(_plan); _redo.Clear();
        Changed(next);
    }
    void History(Stack<SoundPlan> from,Stack<SoundPlan> to)
    {
        if(!from.TryPop(out var previous)) return;
        to.Push(_plan); Changed(previous);
    }
    void Changed(SoundPlan next)
    {
        bool render = next.VoicePlan != _plan.VoicePlan;
        bool moved = next.Offset != _plan.Offset;
        _plan=next;
        if (render) _shown=null;
        if(_player!=null && _take!=null)
        {
            _player.Levels=next.Levels;
            if (moved) _player.Offset=next.Offset;
            if (Wave.Range is { } range && (range.Start<_take.Start(next.Offset) || range.End>_take.End(next.Offset)))
            {
                Wave.Range=null;
                _local=false;
            }
            if(Wave.Loop is { } loop && (loop.Start<_take.Start(next.Offset) || loop.End>_take.End(next.Offset)))
                Wave.Loop=_player.Loop=null;
        }
        Wave.Update(_take,_plan,_tool);
        RefreshBar(); Tick();
        Save(true);
        if (render) Prepare(false);
    }

    void Copy()
    {
        if(Wave.Range is not { } s) return;
        _copied=_plan.Copy(s.Start,s.End);
        RefreshBar(); Note(T("Copied"));
    }
    void Paste()
    {
        if(Wave.Range is not { } s || _copied==null) return;
        if(_plan.Regions.Any(r=>r.Start<s.End && r.End>s.Start) && !Ask(T("Replace"))) return;
        _local=true;
        Commit(_plan.Paste(_copied,s.Start,s.End));
    }

    void ApplyPreset(SoundEffect[] effects) => Commit(_plan.Set(effects,Scope,true));
    void Presets()
    {
        Menu(T("Presets"),[
            (T("ClearVoice"),()=>ApplyPreset([new("tune",42,25),new("deess",24),new("compressor",20)])),
            (T("Warm"),()=>ApplyPreset([new("brightness",-12),new("density",34),new("drive",16),new("reverb",10)])),
            (T("Concert"),()=>ApplyPreset([new("double",20),new("width",24),new("reverb",38)])),
            (T("Electronic"),()=>ApplyPreset([new("tune",96,90),new("robot",24),new("echo",19)])),
            (T("Broadcast"),()=>ApplyPreset([new("compressor",30),new("radio",92),new("vinyl",45)])),
            (T("Rock"),()=>ApplyPreset([new("rasp",62),new("amp",24),new("double",16),new("peaks",55)])),
            (T("Floating"),()=>ApplyPreset([new("phaser",64),new("autopan",64),new("pingpong",52)])),
            (T("Clean"),()=>ApplyPreset([]))
        ]);
    }

    void Voices()
    {
        var list=SoundWorkshopStore.List<SoundPreset>(out var errors);
        var actions=new List<(string,Action)>();
        actions.Add((T("SaveVoice"),()=>
        {
            string? name=Input(T("SaveVoice"),_project!.Source.Title);
            if(string.IsNullOrWhiteSpace(name)) return;
            if(list.Any(p=>p.Name==name) && !Ask(T("ReplacePreset"))) return;
            SoundWorkshopStore.SavePreset(new(name,AtTarget()));
            Note(T("Saved"));
        }));
        foreach(var preset in list.Where(p=>p.Version==1 && p.Effects.All(e=>_rows.ContainsKey(e.Id))))
            actions.Add((preset.Name,()=>ApplyPreset(preset.Effects)));
        if(errors>0) Note(T("Damaged"));
        Menu(T("Voices"),actions);
    }

    void Lucky()
    {
        var result=AtTarget().Where(e=>e.Locked).ToList();
        string[][] choices=[["brightness","density","drive","breath"],["double","width","echo","reverb"],["deess","compressor","tune"]];
        foreach(var group in choices)
        {
            var id=Random.Shared.GetItems(group,1)[0];
            if(result.Any(e=>e.Id==id)) continue;
            SoundPlan.InsertSuggested(result,new SoundEffect(id,Random.Shared.Next(10,id=="tune"?56:31)));
        }
        ApplyPreset(result.ToArray());
    }

    void Lyrics()
    {
        if (_project?.Source.Cues is not { } cues || _take==null) return;
        var options=new List<(string,Action)>();
        foreach(var cue in cues)
        {
            int a=Math.Max(0,(int)(cue.Start*Rate)),b=Math.Min(_take.Voice.Length/2,(int)(cue.End*Rate));
            if(b<=a) continue;
            options.Add((SoundWave.Time(a)+"  "+cue.Text,()=>
            {
                Wave.Range=(a,b); Wave.InvalidateVisual(); ScopeChanged(true); Seek(a+Math.Min(Rate/100,(b-a)/2)); Save(true);
            }));
        }
        Menu(T("Lyrics"),options);
    }

    async void Prepare(bool full,bool listen=false)
    {
        if(_take==null || _player==null || _disposed || _work!=null) return;
        var plan=_plan.VoicePlan; var take=_take;
        int n=take.Voice.Length/2;
        int a=0, b=n;
        if (!full)
        {
            var area=Wave.Loop ?? Wave.Range;
            if(area is { } s && (listen || (Position>=s.Start && Position<s.End)))
            {
                a=Math.Clamp(s.Start-Rate/3,0,n);
                b=Math.Clamp(s.End+Rate/3,a,n);
            }
            else
            {
                a=Math.Clamp(Position-Rate,0,Math.Max(0,n-12*Rate)); b=Math.Min(n,a+12*Rate);
            }
            if(!listen && b-a>20*Rate)
            { a=Math.Clamp(Position-Rate,0,Math.Max(0,n-12*Rate)); b=Math.Min(n,a+12*Rate); }
        }
        _render?.Cancel();
        var controller=_render=new CancellationTokenSource();
        var token=controller.Token;
        try
        {
            StopRender.Visibility=Visibility.Visible;
            Note(T("Preparing"));
            var cached=_cache.FirstOrDefault(c=>c.Plan==plan && c.Start<=a && c.End>=b);
            var result=cached.Audio;
            if(result==null)
            {
                if(!full && !listen) await Task.Delay(80,token);
                result=await Task.Run(()=>SoundRenderer.Render(take.Voice,plan,a,b,token),token);
                token.ThrowIfCancellationRequested();
                _cache.AddFirst((plan,a,b,result));
                while(_cache.Count>5 || (_cache.Count>1 && _cache.Sum(c=>(long)c.Audio.Samples.Length)>Rate*2L*200))
                    _cache.RemoveLast();
            }
            if(_disposed || _player==null || plan!=_plan.VoicePlan || take!=_take) return;
            _heard=result; _heardPlan=plan;
            _player.Preview=result;
            if(listen)
            {
                Seek(Wave.Loop?.Start ?? Math.Min(Wave.Range?.Start ?? a,a));
                _player.StopAt=Wave.Loop==null ? Math.Max(Wave.Range?.End ?? b,b) : null;
                if (!_player.Playing) _player.Toggle();
            }
            if(listen || full) Compare(false);
            Note(result.Start==0 && result.End==n ? T("Ready") :
                T("Prepared")+" "+SoundWave.Time(result.Start)+" – "+SoundWave.Time(result.End)+" · "+T("Outside"));
        }
        catch(OperationCanceledException) { if(controller==_render) Note(T("Cancelled")); }
        catch(Exception ex) { if(controller==_render) Error(ex); }
        finally
        {
            if(controller==_render) { _render=null; StopRender.Visibility=Visibility.Collapsed; }
            controller.Dispose();
        }
    }
}
