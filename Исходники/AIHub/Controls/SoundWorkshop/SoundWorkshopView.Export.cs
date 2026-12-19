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
using Output = AIHub.Services.SoundOutput;
using static AIHub.Services.SoundWorkshopAudio;

namespace AIHub.Controls;

public partial class SoundWorkshopView
{
    void ExportMenu()
    {
        if(_take==null) return;
        var actions=new List<(string,Action)>();
        if(_take.Music.Length>0) actions.Add((T("Mix"),()=>Export(Output.Mix)));
        actions.Add((T("VoiceOnly"),()=>Export(Output.Voice)));
        if(_take.Music.Length>0) actions.Add((T("Pair"),()=>Export(Output.Pair)));
        actions.Add((T("Clip"),()=>Export(Output.Clip)));
        Menu(T("Export"),actions);
    }

    void Export(Output output)
    {
        if(_project==null || _take==null) return;
        var source=_project.Source; var take=_take; var plan=_plan;
        string stem=Path.GetFileNameWithoutExtension(source.VoicePath!)+" — "+T("Edited");
        var save=new Microsoft.Win32.SaveFileDialog{
            Title=T("Export"), InitialDirectory=Path.GetDirectoryName(source.VoicePath!), FileName=stem,
            DefaultExt=".wav", Filter="WAV|*.wav|FLAC|*.flac|MP3|*.mp3|Opus|*.opus",OverwritePrompt=false
        };
        if(save.ShowDialog(Owner)!=true) return;
        string path=save.FileName;
        string backing=Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path)+" — "+T("Music")+Path.GetExtension(path));
        if(File.Exists(path) || (output==Output.Pair && File.Exists(backing))) throw new IOException("SoundWorkshop.Audio.Exists");
        if(_player!=null) { _player.Match=false; _player.Before=false; RefreshBar(); }
        Work(T("Exporting"),async token=>
        {
            var voicePlan=plan.VoicePlan;
            var rendered=_heardPlan==voicePlan && _heard?.Start==0 && _heard.End==take.Voice.Length/2 ? _heard :
                await Task.Run(()=>SoundRenderer.Render(take.Voice,voicePlan,0,take.Voice.Length/2,token),token);
            bool sameFormat=Path.GetExtension(backing).Equals(Path.GetExtension(source.MusicPath),StringComparison.OrdinalIgnoreCase);
            var result=await Task.Run(()=>take.PrepareOutput(rendered.Samples,plan.Levels,plan.Offset,output,sameFormat,token),token);
            var audio=result.Audio;
            bool mix=output is Output.Mix or Output.Clip;
            static string ChainText(SoundEffect[] effects) => string.Join(", ", effects.Where(e=>e.Enabled)
                .Select(e=>FormattableString.Invariant($"{e.Id}={e.Value} speed={e.Speed} key={e.Key}") +
                    (SoundTool.Get(e.Id).Rhythmic ? FormattableString.Invariant($" bpm={e.Bpm} beats={e.Period}") :
                    e.Id=="hum" ? $" mainsHz={e.MainsHz}" : "")));
            string mixInfo=$" · offset={plan.Offset}"+plan.Levels.Describe();
            if(result.Peak>1)
            {
                if(!Ask(T("Reduce")+" "+(20*Math.Log10(result.Peak/.98)).ToString("0.0")+" dB?")) return;
                float scale=.98f/result.Peak;
                await Task.Run(()=>result.Reduce(scale,token),token);
                mixInfo+=FormattableString.Invariant($" · scale={scale:F6}");
            }
            string operations=output+" · "+string.Join(" | ",plan.Sections(0,take.Voice.Length/2)
                .Select(s=>$"{s.Start}-{s.End} {ChainText(s.Chain)}"))+mixInfo;
            if(output==Output.Pair)
            {
                await ExportPairAsync(path,audio,source.VoicePath!,source.Title,operations,
                    backing,result.Music,source.MusicPath!,"Music"+mixInfo,token);
            }
            else await ExportAsync(path,audio,source.VoicePath!,source.Title,operations,token);
            if (_disposed) return;
            _project=_project with { Export=path };
            Save(false);
            if(mix && source.JobId!=null)
            {
                try { MusicWorkshopBridge.AddCopy(source,path,audio.Length/(2d*Rate)); }
                catch(Exception ex){ Note(T("CopyOnly")+" "+path+" · "+TranslateError(ex)); return; }
            }
            Note(T("Saved")+" · "+path);
            if(output==Output.Clip) _clip(path);
        });
    }
}
