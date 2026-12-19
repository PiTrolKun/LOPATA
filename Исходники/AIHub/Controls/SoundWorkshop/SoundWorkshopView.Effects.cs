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
    readonly Dictionary<string,(Grid Row,Button Name,Button Switch)> _rows = [];
    readonly Dictionary<string,TextBlock> _values = [];
    readonly Slider _amount = new(){ Width=164, IsSnapToTickEnabled=true, IsMoveToPointEnabled=true, VerticalAlignment=VerticalAlignment.Center };
    readonly Slider _speed = new(){ Width=118, Minimum=0, Maximum=100, IsSnapToTickEnabled=true, IsMoveToPointEnabled=true, VerticalAlignment=VerticalAlignment.Center };
    readonly ComboBox _key = new(){ MinWidth=110, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(4) };
    readonly SoundValueBox _number = new(), _speedNumber = new();
    Button _lock = null!, _enable = null!;
    bool _dragging, _following, _speedGesture;
    SoundEffect? _gesture;
    (int Start,int End)? _area;
    SoundEffect[]? _shown;
    readonly List<Border> _groups = [];

    void CreateCatalog()
    {
        for(int i=0;i<4;i++)
        {
            var stack = new StackPanel();
            var border = new Border { Child=stack, Style=(Style)FindResource("Shell"), Margin=new Thickness(4,2,4,0) };
            _groups.Add(border); Catalog.Children.Add(border);
            var heading = Label(T("Group"+i)+"  ·  "+SoundTool.All.Count(t=>t.Group==i),16);
            heading.FontWeight=FontWeights.SemiBold; heading.Margin=new Thickness(9,4,2,8);
            stack.Children.Add(heading);
            foreach(var tool in SoundTool.All.Where(t=>t.Group==i))
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                var name=Add(row,tool.Id,()=>Select(tool));
                name.ToolTip=T(tool.Id+".Help");
                var caption = new StackPanel{ Orientation=Orientation.Horizontal };
                var icon=Label(tool.Icon,17); icon.Width=24; icon.Foreground=SoundWave.Tint(tool);
                caption.Children.Add(icon); caption.Children.Add(Label(T(tool.Id)));
                name.Content=caption; name.HorizontalContentAlignment=HorizontalAlignment.Left;
                name.Padding=new Thickness(2,0,2,0); name.Margin=new Thickness(0,1,1,1);
                var toggle = Add(row,tool.Id,()=>ToggleMembership(tool),"");
                name.MinHeight=toggle.MinHeight=28;
                System.Windows.Automation.AutomationProperties.SetAutomationId(toggle,"SoundWorkshop.Switch."+tool.Id);
                toggle.Padding=new Thickness(1); toggle.Margin=new Thickness(2,1,2,1);
                toggle.Background=Brushes.Transparent; toggle.BorderBrush=Brushes.Transparent;
                Grid.SetColumn(toggle,1);
                _rows[tool.Id]=(row,name,toggle);
                stack.Children.Add(row);
            }
        }
        foreach(var slider in new[]{_amount,_speed})
        {
            var box=slider==_amount ? _number : _speedNumber;
            box.Attach(slider,()=>
            {
                var tool=_tool;
                var source=Current(tool);
                var area=Scope;
                return number=>
                {
                    if (tool==_tool && _take!=null)
                        Run(()=>Adjust(source,area,slider==_speed,number));
                };
            });
            slider.AddHandler(Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler((_,e)=>
            {
                if(e.ChangedButton!=MouseButton.Left) return;
                _dragging=true; _speedGesture=slider==_speed; _gesture=Current(_tool); _area=Scope;
            }),true);
            slider.AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((_,_)=>FinishGesture()),true);
            slider.LostMouseCapture += (_,_)=>FinishGesture();
            slider.ValueChanged += (_,_) =>
            {
                if (_following) return;
                Numbers();
                if (!_dragging && _take!=null) Run(()=>Adjust(Current(_tool),Scope,slider==_speed));
            };
        }
        CreateExtraControls();
        Filter();
    }

    void FinishGesture()
    {
        if (!_dragging || _gesture==null) return;
        _dragging=false;
        var effect = _gesture; _gesture=null;
        Run(()=>Adjust(effect,_area,_speedGesture));
        Tick();
    }

    void Adjust(SoundEffect source,(int Start,int End)? range,bool speed,double? typed=null)
    {
        double number=typed ?? SoundRange.Round(speed ? _speed.Value : _amount.Value);
        var value = !speed ? source with { Value=number, Enabled=true }
            : _tool.Rhythmic ? source with { Bpm=number, Enabled=true }
            : source with { Speed=number, Enabled=true };
        if (value!=source || !AtTarget().Any(t=>t.Id==value.Id)) Commit(_plan.Set([value],range,false));
    }
    void Numbers()
    {
        _number.Follow();
        _speedNumber.Follow();
    }
    void Select(SoundTool tool,bool jump=false)
    {
        _tool=tool; _shown=null;
        _following=true;
        Editor.Children.Clear();
        var title=Label(tool.Icon+"   "+T(tool.Id),16);
        title.ToolTip=T(tool.Id+".Help");
        title.FontWeight=FontWeights.SemiBold;
        Editor.Children.Add(title);
        _enable=Add(Editor,"Power",()=>TogglePower(tool),"⏻");
        var caption=T(tool.Id=="gain"?"Level":tool.Id=="pitch"?"Semitones":"Amount");
        Editor.Children.Add(Label(caption));
        _number.Configure(tool.Range,tool.Unit,caption,"Amount",T);
        Editor.Children.Add(_amount); Editor.Children.Add(_number);
        AddExtraControls(tool);
        _lock=Add(Editor,"Lock",()=>
        {
            var old=AtTarget().FirstOrDefault(e=>e.Id==tool.Id);
            Change((old??tool.Create()) with { Locked=old?.Locked!=true,Enabled=old?.Enabled==true });
        },"◇");
        Add(Editor,"Reset",()=>Change(tool.Create() with { Locked=Current(tool).Locked }),"⟲");
        Add(Editor,"Remove",()=>ToggleMembership(tool,removeOnly:true),"×");
        _following=false;
        Wave.Update(_take,_plan,tool); Follow(Position);
        if (jump)
        {
            Search.Clear();
            Dispatcher.InvokeAsync(()=>_rows[tool.Id].Row.BringIntoView(),DispatcherPriority.Loaded);
        }
    }

    void Filter()
    {
        var query=Search.Text.Trim();
        int count=0;
        foreach(var tool in SoundTool.All)
        {
            bool visible=T(tool.Id).Contains(query,StringComparison.CurrentCultureIgnoreCase);
            _rows[tool.Id].Row.Visibility = Show(visible);
            if(visible) count++;
        }
        All.Text = T("All")+"  ·  "+(query.Length==0 ? count.ToString() : $"{count}/{SoundTool.All.Length}");
        Shelf.ScrollToTop();
        for (int i=0;i<_groups.Count;i++)
            _groups[i].Visibility=Show(SoundTool.All.Any(t=>t.Group==i && _rows[t.Id].Row.Visibility==Visibility.Visible));
    }

    SoundEffect[] AtTarget() => AtTarget(Position);
    SoundEffect[] AtTarget(int frame,SoundEffect[]? playback=null)
    {
        if (Scope is not { } s) return _plan.Global;
        if (frame<s.Start || frame>=s.End) return _plan.At(s.Start+(s.End-s.Start)/2);
        return playback ?? _plan.At(frame);
    }
    SoundEffect Current(SoundTool tool) => AtTarget().FirstOrDefault(t=>t.Id==tool.Id) ?? tool.Create();
    void Change(SoundEffect value) => Commit(_plan.Set([value],Scope,false));
    void TogglePower(SoundTool tool)
    {
        if (_take==null) { Browse(); return; }
        var effect=AtTarget().FirstOrDefault(e=>e.Id==tool.Id);
        if (_tool!=tool) Select(tool);
        if (effect==null) Change(tool.Create());
        else Commit(_plan.SetState(tool.Id,effect.Enabled ? SoundEffectState.Bypassed : SoundEffectState.Enabled,Scope));
    }
    void ToggleMembership(SoundTool tool,bool removeOnly=false)
    {
        if (_take==null) return;
        if (AtTarget().Any(e=>e.Id==tool.Id)) Commit(_plan.SetState(tool.Id,SoundEffectState.Removed,Scope));
        else if (!removeOnly)
        {
            if (_tool!=tool) Select(tool);
            Change(tool.Create());
        }
    }

    void Follow(int frame)
    {
        // Both rows operate on the edit target. The sliders still follow playback.
        var playback=_plan.At(frame);
        var chain=AtTarget(frame,playback);
        if (_shown==null || !_shown.SequenceEqual(chain))
        {
            _shown=chain;
            Rebuild(chain);
        }
        _following=true;
        var effect=playback.FirstOrDefault(e=>e.Id==_tool.Id);
        double Value(SoundEffect e) => _plan.DisplayValue(e.Id,frame,Rate);
        _amount.Value=effect==null ? _tool.Initial : Value(effect);
        FollowExtraControls(effect, frame);
        Numbers();
        foreach(var e in chain)
            if (_values.TryGetValue(e.Id,out var label))
            {
                var amount=chain==playback || playback.Any(p=>p.Id==e.Id) ? Value(e) : e.Value;
                label.Text=SoundTool.Get(e.Id).Format(amount)+(e.Locked?"  ◆":"");
            }
        _following=false;
    }

    void Rebuild(SoundEffect[] chain)
    {
        Chain.Children.Clear(); _values.Clear();
        if(chain.Length==0) Chain.Children.Add(Label(T("NoEffects")));
        foreach(var tool in SoundTool.All)
        {
            var row=_rows[tool.Id];
            var effect=chain.FirstOrDefault(e=>e.Id==tool.Id);
            bool included=effect!=null;
            var thumb = new System.Windows.Shapes.Ellipse { Width=15,Height=15,Fill=Brushes.White,
                Margin=new Thickness(3), HorizontalAlignment=included?HorizontalAlignment.Right:HorizontalAlignment.Left };
            var track = new Border { Child=thumb, CornerRadius=new CornerRadius(14),Width=40,Background=Brushes.SlateGray };
            if(included) track.SetResourceReference(BackgroundProperty,"AccentBrush");
            row.Switch.Content=track; row.Switch.IsEnabled=_take!=null;
            row.Switch.ToolTip=T(included?"Remove":"AddEffect")+" · "+T(tool.Id);
            row.Name.Background=Brushes.Transparent;
            row.Name.BorderBrush=tool==_tool ? SoundWave.Tint(tool) : Brushes.Transparent;
            if(tool==_tool){ ShowPower(_enable,tool,effect?.Enabled==true); Highlight(_lock,effect?.Locked==true); _lock.Content=effect?.Locked==true?"◆":"◇"; }
        }
        foreach(var effect in chain)
        {
            var tool=SoundTool.Get(effect.Id);
            var stack=new StackPanel{ Orientation=Orientation.Horizontal, Opacity=effect.Enabled?1:.64 };
            var card=new Border{Child=stack,Margin=new Thickness(4,0,4,0),CornerRadius=new CornerRadius(9),
                BorderThickness=new Thickness(1.5), AllowDrop=true, Padding=new Thickness(3,1,3,1)};
            void Normal() { card.BorderBrush=tool==_tool ? SoundWave.Tint(tool) : (Brush)FindResource("LineBrush"); }
            Normal();
            var grip=Label("⠿",19); grip.Cursor=System.Windows.Input.Cursors.SizeAll; grip.ToolTip=T("Move");
            grip.MouseLeftButtonDown += (_,_) => DragDrop.DoDragDrop(grip,new System.Windows.DataObject("Workshop.Effect",tool.Id),DragDropEffects.Move);
            stack.Children.Add(grip);
            card.DragOver+=(_,e)=>{ if(e.Data.GetDataPresent("Workshop.Effect")) { card.BorderBrush=Brushes.Orange; e.Effects=DragDropEffects.Move; e.Handled=true; } };
            card.DragLeave+=(_,_)=>Normal();
            card.Drop+=(_,e)=>
            {
                Normal();
                if (e.Data.GetData("Workshop.Effect") is not string id || id==tool.Id) return;
                var list=AtTarget().ToList();
                var moving=list.Find(x=>x.Id==id);
                if (moving==null) return;
                list.Remove(moving); int i=list.FindIndex(x=>x.Id==tool.Id);
                if(i<0) return;
                list.Insert(i+(e.GetPosition(card).X>card.ActualWidth/2?1:0),moving);
                Commit(_plan.Set(list.ToArray(),Scope,true)); e.Handled=true;
            };
            var icon=Label(tool.Icon,26); icon.Foreground=SoundWave.Tint(tool); stack.Children.Add(icon);
            var choose=Add(stack,tool.Id,()=>Select(tool,true));
            var words=new StackPanel{ MinWidth=95 };
            var title=Label(T(tool.Id),15); title.FontWeight=FontWeights.SemiBold;
            words.Children.Add(title); var value=Label("",13); _values[tool.Id]=value; words.Children.Add(value);
            choose.Content=words; choose.Padding=new Thickness(0); choose.Background=choose.BorderBrush=Brushes.Transparent;
            ShowPower(Add(stack,"Power",()=>TogglePower(tool),"⏻"),tool,effect.Enabled);
            Chain.Children.Add(card);
        }
    }

    void ShowPower(Button button,SoundTool tool,bool enabled)
    {
        Highlight(button,enabled);
        button.ToolTip=T(enabled?"Bypass":"Enable")+" · "+T(tool.Id);
    }
}
