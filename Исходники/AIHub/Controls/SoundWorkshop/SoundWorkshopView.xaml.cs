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

public partial class SoundWorkshopView : System.Windows.Controls.UserControl, IDisposable
{
    readonly Func<string,string> _text;
    readonly Action _back;
    readonly Action<string> _clip;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(32) };
    SoundTake? _take;
    WorkshopPlayer? _player;
    SoundProject? _project;
    SoundPlan _plan = SoundPlan.Empty;
    SoundTool _tool = SoundTool.All[0];
    CancellationTokenSource? _work, _render;
    bool _disposed, _local, _unsaved;
    readonly Stack<SoundPlan> _undo = new(), _redo = new();
    readonly Dictionary<SoundMonitor,Button> _monitors = [];
    readonly TextBlock _time = Label("",14), _target = Label("",14);
    Button _play, _loop, _before, _after, _match, _backStep, _forwardStep, _save, _export,
        _all, _selection, _copy, _paste, _cues, _files, _listen, _full;
    SoundRegion[]? _copied;
    (int Start,int End)? Scope => _local ? Wave.Range : null;
    int Position => _player?.Position ?? 0;
    string T(string key) => _text("SoundWorkshop."+key);
    static TextBlock Label(string title, double font = 14) => new()
    {
        Text = title, FontSize = font, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7,0,7,0)
    };

    static void Highlight(Button b, bool active)
    {
        b.SetResourceReference(BackgroundProperty, active ? "AccentBrush" : "SecondaryButtonBackgroundBrush");
        if (active) b.Foreground = Brushes.White;
        else b.SetResourceReference(ForegroundProperty,"TextPrimaryBrush");
    }

    Button Add(Panel parent, string key, Action action, string? face = null)
    {
        var b = new Button { Content = face ?? T(key), ToolTip = T(key), VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(b,T(key));
        System.Windows.Automation.AutomationProperties.SetAutomationId(b,"SoundWorkshop."+key);
        b.Click += (_,_) => Run(action);
        parent.Children.Add(b);
        return b;
    }

    void Run(Action action)
    {
        if (_disposed || _work != null) return;
        try { action(); } catch (Exception ex) { Error(ex); }
    }

    internal SoundWorkshopView(Func<string,string> text, SoundWorkshopSource? source, Action back, Action<string> clip)
    {
        _text = text; _back = back; _clip = clip;
        InitializeComponent();
        Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source=new Uri("/AIHub;component/Controls/SpeechAssets/SpeechAssetsResources.xaml",UriKind.Relative) });
        Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source=new Uri("/AIHub;component/Controls/ThemedScrollBars.xaml",UriKind.Relative) });
        Heading.Text = T("Title"); All.Text = T("All"); Active.Text = T("Active");
        Back.ToolTip = T("Back"); Back.Click += (_,_) => Run(Leave);
        Empty.Content = T("Drop"); Empty.Click += (_,_) => Run(Browse);
        Add(Files,"Open",Browse,"＋ "+T("Open"));
        _files = Add(Files,"Tracks",Tracks);
        Add(Files,"Projects",Projects,"▤  "+T("Projects"));
        Cancel.Content = T("Cancel"); Cancel.Click += (_,_) => _work?.Cancel();
        StopRender.ToolTip = T("Cancel"); StopRender.Click += (_,_) => _render?.Cancel();
        Add(Transport,"Rewind",()=>Seek(Position-5*Rate),"−5");
        _play = Add(Transport,"Play",()=>_player?.Toggle(),"▶"); _play.FontSize = 17;
        Highlight(_play,true);
        Add(Transport,"Forward",()=>Seek(Position+5*Rate),"+5");
        _loop = Add(Transport,"Loop",ToggleLoop,"↻");
        _loop.FontSize=17;
        Transport.Children.Add(_time);
        foreach (var m in Enum.GetValues<SoundMonitor>()) _monitors[m] = Add(Transport,m.ToString(),()=>Monitor(m));
        _before = Add(Transport,"Before",()=>Compare(true));
        _after = Add(Transport,"After",()=>Compare(false));
        _match = Add(Transport,"Match",()=>{ if (_player!=null) _player.Match=!_player.Match; RefreshBar(); },"≈");
        _backStep = Add(Transport,"Undo",()=>History(_undo,_redo),"↶"); _backStep.FontSize=18;
        _forwardStep = Add(Transport,"Redo",()=>History(_redo,_undo),"↷"); _forwardStep.FontSize=18;
        _save = Add(Transport,"Save",()=>Save(false));
        _export = Add(Transport,"Export",ExportMenu,"⇧  "+T("Export")); Highlight(_export,true);
        _selection = Add(Regions,"Selection",()=>ScopeChanged(true));
        _all = Add(Regions,"Whole",()=>ScopeChanged(false));
        Regions.Children.Add(_target);
        _copy = Add(Regions,"Copy",Copy);
        _paste = Add(Regions,"Paste",Paste);
        _cues = Add(Regions,"Lyrics",Lyrics);
        _listen = Add(Regions,"Listen",()=>Prepare(false,true));
        _full = Add(Regions,"Full",()=>Prepare(true));
        Add(Looks,"Presets",Presets);
        Add(Looks,"Voices",Voices);
        Add(Looks,"Lucky",Lucky,"⚄  "+T("Lucky"));
        Wave.Translate = T;
        CreateMixer();
        Wave.Seek = Seek;
        Wave.Changed = loop =>
        {
            if (_player == null) return;
            if (loop) _player.Loop = Wave.Loop;
            else { _local = true; if (!_player.Playing && Wave.Range is { } s) Seek(s.Start+Math.Min(Rate/100,(s.End-s.Start)/2)); }
            RefreshBar(); Save(true);
        };
        SearchHint.Text = T("Search");
        Search.TextChanged += (_,_) => { SearchHint.Visibility = Show(Search.Text.Length==0); Filter(); };
        Clear.Click += (_,_) => Search.Clear();
        Search.ToolTip = T("Search");
        Shelf.SizeChanged += (_,_) => Catalog.Columns = Math.Clamp((int)(Shelf.ActualWidth/250),1,4);
        // Keep the transport in view when the catalogue is taller than the window.
        // The outer viewer remains available when controls wrap on narrow screens.
        SizeChanged += (_,_) => FitShelf();
        Body.SizeChanged += (_,_) => FitShelf();
        Chains.PreviewMouseWheel += (_,e) => { Chains.ScrollToHorizontalOffset(Chains.HorizontalOffset-e.Delta); e.Handled=true; };
        PreviewKeyDown += Shortcuts;
        Drop += (_,e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) Run(()=>Import(paths)); };
        _tick.Tick += (_,_) => Tick();
        IsVisibleChanged += (_,_) => { if (!IsVisible) _player?.Pause(); };
        Loaded += Start;
        void Start(object sender, RoutedEventArgs e)
        {
            Loaded -= Start;
            CreateCatalog(); Select(_tool); RefreshBar(); Tick(); _tick.Start();
            Run(MusicWorkshopBridge.RetryPending);
            if (source != null) Run(()=>Open(source,true));
        }
    }

    static Visibility Show(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    void FitShelf()
    {
        double top=Shelf.TranslatePoint(new System.Windows.Point(),Body).Y;
        if (top<=0) return;
        double space=ActualHeight-top;
        Shelf.MaxHeight=space>=Body.RowDefinitions[^1].MinHeight ? space : double.PositiveInfinity;
    }

    void Shortcuts(object sender,KeyEventArgs e)
    {
        if (_work != null) { if (e.Key==Key.Escape) _work.Cancel(); return; }
        if (e.OriginalSource is TextBox) return;
        if (e.Key==Key.Escape && Wave.FadeBus!=null)
        {
            e.Handled=true;
            EditFade(null);
            return;
        }
        if (Keyboard.FocusedElement is Slider or ComboBox && Keyboard.Modifiers==ModifierKeys.None) return;
        Action? action = (Keyboard.Modifiers,e.Key) switch
        {
            (ModifierKeys.Control,Key.Z) => ()=>History(_undo,_redo),
            (ModifierKeys.Control,Key.Y) => ()=>History(_redo,_undo),
            (ModifierKeys.Control,Key.S) => ()=>Save(false),
            (ModifierKeys.Control,Key.O) => Browse,
            (ModifierKeys.Control,Key.C) => Copy,
            (ModifierKeys.Control,Key.V) => Paste,
            (ModifierKeys.None,Key.Space) when e.OriginalSource is not Button => ()=>_player?.Toggle(),
            (ModifierKeys.None,Key.Left) => ()=>Seek(Position-5*Rate),
            (ModifierKeys.None,Key.Right) => ()=>Seek(Position+5*Rate),
            (ModifierKeys.None,Key.Escape) => Leave,
            _ => null
        };
        if (action!=null) { e.Handled=true; Run(action); }
    }

    void Leave()
    {
        if (!_unsaved || Save(true) || Ask(T("Discard"))) _back();
    }

    void ScopeChanged(bool local)
    {
        _local = local && Wave.Range!=null;
        RefreshBar();
        Follow(Position);
        if (Wave.Range!=null) Save(true);
    }

    void Seek(int frame)
    {
        if (_player == null) return;
        _player.Position=frame;
        Tick();
    }

    void ToggleLoop()
    {
        if (_player == null || _take==null) return;
        Wave.Loop = Wave.Loop!=null ? null : Wave.Range ?? (_take.Start(_plan.Offset),_take.End(_plan.Offset));
        _player.Loop = Wave.Loop;
        if (Wave.Loop is { } loop) Seek(loop.Start);
        Wave.InvalidateVisual(); RefreshBar(); Save(true);
    }

    void Monitor(SoundMonitor m)
    {
        if (_player==null) return;
        _player.Monitor=m; RefreshBar();
    }
    void Compare(bool before)
    {
        if (_player==null) return;
        _player.Before=before; RefreshBar();
    }

    void RefreshBar()
    {
        bool loaded = _take!=null;
        Title.Text = _project?.Source.Title ?? T("Description");
        Title.ToolTip = _project?.Source.VoicePath ?? Title.Text;
        Empty.Visibility=Show(!loaded);
        Transport.IsEnabled = Regions.IsEnabled = Editor.IsEnabled = Looks.IsEnabled = _files.IsEnabled = loaded;
        _backStep.IsEnabled = _undo.Count>0;
        _forwardStep.IsEnabled = _redo.Count>0;
        _cues.Visibility = Show(_project?.Source.Cues?.Length>0);
        _copy.IsEnabled = _selection.IsEnabled = Wave.Range!=null;
        _paste.IsEnabled = Wave.Range!=null && _copied!=null;
        _target.Text = Scope is { } s ? SoundWave.Time(s.Start)+" – "+SoundWave.Time(s.End) : "";
        Highlight(_selection,Scope!=null); Highlight(_all,Scope==null);
        Highlight(_loop,Wave.Loop!=null);
        _loop.ToolTip = T("Loop")+(Wave.Loop is { } loop ? " · "+SoundWave.Time(loop.Start)+" – "+SoundWave.Time(loop.End) : "");
        foreach (var (mode,button) in _monitors)
        {
            button.Visibility = Show(mode switch { SoundMonitor.Music or SoundMonitor.Together => _take?.Music.Length>0, SoundMonitor.Source => _take?.Mix!=null, _=>true });
            Highlight(button,_player?.Monitor==mode);
        }
        Highlight(_before,_player?.Before==true); Highlight(_after,_player?.Before==false);
        Highlight(_match,_player?.Match==true);
        _before.IsEnabled = _after.IsEnabled = _player?.Monitor is SoundMonitor.Together or SoundMonitor.Voice or SoundMonitor.Music;
        _match.IsEnabled = _player?.Monitor is SoundMonitor.Together or SoundMonitor.Voice;
        RefreshMixer();
    }

    void Tick()
    {
        int f = Position;
        Wave.Position(f);
        _time.Text = SoundWave.Time(f)+" / "+SoundWave.Time(_take?.End(_plan.Offset)??0);
        string play = _player?.Playing==true ? "Ⅱ" : "▶";
        if (!Equals(_play.Content,play)) _play.Content=play;
        if (!_dragging) Follow(f);
        FollowMixer(f);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed=true; _tick.Stop();
        _render?.Cancel(); _work?.Cancel(); _player?.Dispose();
    }
}
