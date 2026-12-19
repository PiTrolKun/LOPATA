using AIHub.Services;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls;

public partial class SoundWorkshopView
{
    readonly ComboBox _beats = new() { MinWidth=68, VerticalAlignment=VerticalAlignment.Center };
    readonly ComboBox _mains = new() { MinWidth=96, VerticalAlignment=VerticalAlignment.Center };
    readonly ComboBoxItem _manual = new() { IsEnabled=false };
    string[] _noteNames = [];

    void CreateExtraControls()
    {
        _noteNames=T("NoteNames").Split(' ');
        _key.Items.Add(T("Chromatic"));
        for(int i=0;i<24;i++) _key.Items.Add(_noteNames[i%12]+" "+T(i<12?"Major":"Minor"));
        _manual.Content=T("CustomScale");
        _key.Items.Add(_manual);
        _key.SelectionChanged += (_,_) =>
        {
            if (!_following && _take!=null && _key.SelectedIndex is >=0 and <=24)
                Run(()=>Change(Current(_tool) with { Key=_key.SelectedIndex-1,Enabled=true }));
        };
        _beats.SelectionChanged += (_,_) =>
        {
            if (!_following && _take!=null && _beats.SelectedIndex>=0)
                Run(()=>Change(Current(_tool) with { Beats=SoundTool.Divisions[_beats.SelectedIndex],Enabled=true }));
        };
        _mains.Items.Add("50 "+T("Hz"));
        _mains.Items.Add("60 "+T("Hz"));
        _mains.SelectionChanged += (_,_) =>
        {
            if (!_following && _take!=null && _mains.SelectedIndex>=0)
                Run(()=>Change(Current(_tool) with { MainsHz=_mains.SelectedIndex==0 ? 50 : 60,Enabled=true }));
        };
        foreach(var (box, id) in new[]{(_key,"Scale"),(_beats,"Beats"),(_mains,"Frequency")})
        {
            AutomationProperties.SetName(box,T(id));
            AutomationProperties.SetAutomationId(box,"SoundWorkshop."+id);
        }
    }

    void AddExtraControls(SoundTool tool)
    {
        if(tool.Rhythmic || tool.Id is "tune" or "vibrato")
        {
            var caption=T(tool.Rhythmic ? "Tempo" : "Speed");
            _speedNumber.Configure(tool.SpeedRange,tool.Rhythmic ? "BPM" : "%",caption,tool.Rhythmic ? "Tempo" : "Speed",T);
            Editor.Children.Add(Label(caption));
            Editor.Children.Add(_speed);
            Editor.Children.Add(_speedNumber);
        }
        if(tool.Rhythmic)
        {
            _beats.Items.Clear();
            foreach(double value in tool.Periods)
                _beats.Items.Add(value switch { .25=>"¼", .5=>"½", _=>value.ToString("0") });
            Editor.Children.Add(Label(T("Beats")));
            Editor.Children.Add(_beats);
        }
        else if(tool.Id=="hum")
        {
            Editor.Children.Add(Label(T("Frequency")));
            Editor.Children.Add(_mains);
        }
        else if(tool.Id is "tune" or "harmony")
        {
            Editor.Children.Add(Label(T("Scale")));
            Editor.Children.Add(_key);
            Add(Editor,"DetectKey",SuggestKey).ToolTip=T("DetectHelp");
            Add(Editor,"Notes",ChooseNotes).ToolTip=T("NotesHelp");
        }
    }

    void FollowExtraControls(SoundEffect? effect,int frame)
    {
        if (_tool.Rhythmic)
        {
            var current=effect ?? _tool.Create();
            _speed.Value=current.Bpm;
            _beats.SelectedIndex=Array.IndexOf(SoundTool.Divisions,current.Period);
        }
        else if (_tool.Id=="hum") _mains.SelectedIndex=effect?.MainsHz==60 ? 1 : 0;
        else
        {
            if (_tool.Id is "tune" or "vibrato")
                _speed.Value=effect==null ? 35 : _plan.DisplayValue(effect.Id,frame,SoundWorkshopAudio.Rate,true);
            if (_tool.Id is "tune" or "harmony")
            {
                int key=effect?.Key ?? -1;
                _manual.Visibility=Show(SoundDsp.IsManualKey(key));
                _key.SelectedIndex=SoundDsp.IsManualKey(key) ? 25 : key+1;
            }
        }
    }

    void SuggestKey()
    {
        if (_take is not { } take) return;
        int? key=null;
        Work(T("Detecting"),async token=>
        {
            var scope=Scope;
            int start = Math.Max(0,scope?.Start ?? 0);
            int end = Math.Min(take.Voice.Length/2,scope?.End ?? take.Voice.Length/2);
            if (start < end)
                key=await Task.Run(()=>SoundKeyDetector.Detect(take.Voice.AsSpan(2*start,2*(end-start)),
                    SoundWorkshopAudio.Rate,token),token);
            token.ThrowIfCancellationRequested();
        },()=>
        {
            if (key is not int k)
            {
                MessageBox.Show(Owner,T("Uncertain"),T("Scale"),MessageBoxButton.OK,MessageBoxImage.Information);
            }
            else if (Ask(string.Format(T("Suggest"),_key.Items[k+1])))
            {
                Change(Current(_tool) with {Key=k,Enabled=true});
                return;
            }
            if (_heardPlan!=_plan.VoicePlan) Prepare(false);
        });
    }

    void ChooseNotes()
    {
        if (_take==null) return;
        _player?.Pause();
        var effect=Current(_tool);
        var dialog=new Window {Owner=Owner,Title=T("Notes"),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=442,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,
            Background=(System.Windows.Media.Brush)FindResource("PanelBrush"),Foreground=Foreground};
        var panel=new StackPanel{Margin=new Thickness(16)};
        panel.Children.Add(new TextBlock{Text=T("NotesHelp"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,12)});
        var keyboard=new UniformGrid{Columns=4,Rows=3};
        panel.Children.Add(keyboard);
        var actions=new StackPanel{Orientation=System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};
        panel.Children.Add(actions);
        Button MakeButton(Panel parent,string title)
        {
            var button=new Button{Content=title,Style=(Style)FindResource(typeof(Button)),Padding=new Thickness(8,6,8,6)};
            parent.Children.Add(button);
            return button;
        }
        var cancel=MakeButton(actions,T("Cancel"));
        cancel.IsCancel=true;
        var apply=MakeButton(actions,T("Apply"));
        apply.IsDefault=true;
        apply.Click+=(_,_)=>dialog.DialogResult=true;
        int mask=0;
        for(int i=0;i<12;i++)
        {
            int bit=1<<i;
            string note=_noteNames[i];
            var button=MakeButton(keyboard,note);
            void Paint()
            {
                bool on=(mask&bit)!=0;
                Highlight(button,on);
                button.Content=(on ? "✓ " : "")+note;
            }
            if(SoundDsp.InScale(i,effect.Key)) mask|=bit;
            Paint();
            button.Click+=(_,_)=>{mask^=bit; Paint(); apply.IsEnabled=mask!=0;};
        }
        dialog.Content=panel;
        if(dialog.ShowDialog()==true)
            Change(effect with {Key=4096|mask,Enabled=true});
    }
}
