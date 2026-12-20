using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoRepair;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Panel = System.Windows.Controls.Panel;
using Cursors = System.Windows.Input.Cursors;
using Rectangle = System.Windows.Shapes.Rectangle;
using Path = System.IO.Path;

namespace AIHub.Controls;

public partial class VideoRepairView : System.Windows.Controls.UserControl, IDisposable
{
    readonly Window owner;
    readonly Func<string,string> translate;
    readonly VideoRepairSession session;
    readonly VideoRepairComponents components;
    readonly Action<bool> leave;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(20) };
    readonly CancellationTokenSource lifetime = new();
    readonly Queue<string> messages = new();
    CancellationTokenSource? active, extra;
    VrpProject P => session.Project;
    VrpLayer? Selected => P.Layers.Find(l => l.Id == P.SelectedLayerId);
    VrpEdit Edit => candidate?.Edit ?? Selected!.Edit;
    internal VrpJob? CurrentJob => P.Job;
    bool updating, disposed, dirty, saving, pending;
    internal bool Busy => active != null || extra != null || saving;
    bool Ready => session.Source.Length != 0;
    bool Locked => Selected == null || Selected.Id == P.Job?.LayerId || candidate != null;
    bool Writable => Ready && !Locked && extra == null;
    bool Running => active != null || P.Job != null;
    string T(string key) => translate("VideoRepair." + key);
    string F(string key, params object[] args) => string.Format(T(key),args);
    static Visibility Show(bool v) => v ? Visibility.Visible : Visibility.Collapsed;

    internal VideoRepairView(Window owner, Func<string,string> translate, VideoRepairSession session,
        VideoRepairComponents components, Action<bool> leave)
    {
        this.owner = owner; this.translate = translate; this.session = session;
        this.components = components; this.leave = leave;
        InitializeComponent();
        Localize(this);
        session.Log = msg => Dispatcher.InvokeAsync(() => Log(msg));
        session.Progress = (key,n,count) => Dispatcher.InvokeAsync(() =>
        {
            if (disposed) return;
            var text = T(key) + (count > 0 ? $" · {n}/{count}" : "");
            if (active == null || key=="Exporting" || key=="Tracking") Say(text);
            else { JobText.Text = text; Bar.IsIndeterminate = count <= 0; Bar.Value = 100.0*n/Math.Max(count,1); }
        });
        SetupPlayer(); SetupDrawing(); SetupTimeline(); SetupJobs();
        Back.Click += async (_,_) => await LeaveAsync(false);
        Projects.Click += async (_,_) => await LeaveAsync(true);
        Import.Click += async (_,_) => await PickVideoAsync();
        Save.Click += async (_,_) => await SaveNowAsync();
        Export.Click += (_,_) => ExportMenu();
        NewLayer.Click += (_,_) => AddLayer();
        Help.Click += (_,_) => MessageBox.Show(owner,T("HelpBody"),T("Title"));
        Logs.Click += (_,_) => MessageBox.Show(owner,string.Join(Environment.NewLine,messages.TakeLast(14)),T("Logs"));
        CancelWork.Click += (_,_) => extra?.Cancel();
        PreviewDragOver += (_,e) =>
        {
            e.Effects = !Ready && !Busy && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        Drop += async (_,e) =>
        {
            e.Handled = true;
            if (!Ready && !Busy && e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length:1 } f)
                await ImportAsync(f[0]);
        };
        IsVisibleChanged += (_,_) => { if (!IsVisible) PauseVideo(); };
        PreviewKeyDown += Shortcuts;
        SizeChanged += (_,_) => { if (!fullscreen) Widths(); };
        FileTitle.Text = Path.GetFileName(session.Store.FilePath);
        FileTitle.ToolTip = session.Store.FilePath;
        timer.Tick += (_,_) => Tick();
        timer.Start();
        RefreshEnabled();
    }

    private void Localize(DependencyObject root)
    {
        if (root is FrameworkElement element)
        {
            string key = element.Tag as string ?? element.Name;
            if (element.Tag is string k)
            {
                if (element is Button button) button.Content = new TextBlock
                    { Text=T(k), TextAlignment=TextAlignment.Center, TextWrapping=TextWrapping.Wrap };
                if (element is TextBlock block) block.Text = T(k);
            }
            if (element is Button or TextBox or Slider)
            {
                AutomationProperties.SetAutomationId(element, "VideoRepair." + element.Name);
                AutomationProperties.SetName(element,T(key));
                element.ToolTip = T(key);
            }
        }
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is FrameworkElement nested) Localize(nested);
    }

    void Widths()
    {
        LeftWidth.Width = new GridLength(ActualWidth < 1040 ? 188 : ActualWidth > 1500 ? 264 : 236);
        RightWidth.Width = new GridLength(ActualWidth < 1040 ? 220 : ActualWidth > 1500 ? 332 : 288);
        Film.Height = ActualHeight < 660 ? 84 : 105;
    }
    void Say(string text) => Status.Text = text;
    void Log(string text)
    {
        messages.Enqueue(text.Length>420 ? text[..420] : text);
        while (messages.Count > 100) messages.Dequeue();
    }
    void Error(Exception ex)
    {
        Log(ex.ToString());
        if (!ex.Message.StartsWith("VideoRepair.") && ex is not OperationCanceledException)
            ComponentAuditFailures.Report(ex);
        var localized = ex.Message.Length < 150 && ex.Message.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_')
            ? translate(ex.Message) : ex.Message;
        string message = ex is OperationCanceledException ? T("Canceled") :
            localized!=ex.Message || ex.Message==BackgroundWorkNotice.Key ? localized :
            F("Failure",ex.Message.Split('\n')[0]);
        Say(message);
        Status.ToolTip = message;
    }
    static void Highlight(Button b, bool selected)
    {
        b.SetResourceReference(BackgroundProperty,selected?"AccentBrush":"SecondaryButtonBackgroundBrush");
        if (selected) b.Foreground = Brushes.White;
        else b.SetResourceReference(ForegroundProperty,"TextPrimaryBrush");
    }
    void RefreshEnabled()
    {
        Back.IsEnabled = Projects.IsEnabled = !Busy;
        ImportPanel.Visibility = Show(!Ready);
        Import.IsEnabled = !Busy && P.SourceId=="";
        if (!Ready && P.SourceId!="")
        {
            Import.Visibility=Visibility.Collapsed;
            ImportMessage.Text=extra!=null ? T("Loading") : Status.Text;
        }
        Studio.Visibility = Timeline.Visibility = Show(Ready);
        Export.IsEnabled = Ready && extra == null && !cropping;
        Save.IsEnabled = !saving && extra == null;
        if (dirty && !saving) Save.ToolTip=T("Unsaved");
        CancelWork.Visibility = Show(extra != null);
        NewLayer.IsEnabled = Ready && extra==null;
        LayerName.IsEnabled = DrawingTools.IsEnabled = Begin.IsEnabled = End.IsEnabled =
            InHere.IsEnabled = OutHere.IsEnabled = PickSample.IsEnabled = FrameSample.IsEnabled =
            NoSample.IsEnabled = Writable;
        if (cropping) InHere.IsEnabled=OutHere.IsEnabled=Begin.IsEnabled=End.IsEnabled=false;
        Prompt.IsReadOnly = !Writable;
        Prompt.IsEnabled = Selected != null;
        Undo.IsEnabled = Writable && UndoList(false).Count>0;
        Redo.IsEnabled = Writable && UndoList(true).Count>0;
        Normal.IsEnabled = Lite.IsEnabled = Detail.IsEnabled = Surface.IsEnabled =
            ControlNet.IsEnabled = Expression.IsEnabled = Writable && !Running;
        Track.IsEnabled = Writable && !Running;
        Generate.Visibility = Show(!Running);
        Indicator.Visibility = JobActions.Visibility = Show(Running);
        Track.ToolTip=T("Track")+"\n"+T(Running ? "TrackingBusy" : "TrackHelp");
        ToolTipService.SetShowOnDisabled(Track,true);
        Generate.IsEnabled = Writable && !Running && refreshing==null;
        LayerState.Text = Selected is {} l ? StateText(l) : T("NewLayer");
        RefreshAnchorActions();
        RefreshVariantActions();
        UpdatePause();
    }

    async Task WorkAsync(Func<CancellationToken,Task> run,string status)
    {
        if (extra != null || disposed) return;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        extra = cts; RefreshEnabled(); Say(T(status));
        try { await run(cts.Token); if (Status.Text == T(status)) Say(T("Ready")); }
        catch (Exception ex) { Error(ex); }
        finally { extra = null; RefreshEnabled(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; timer.Stop(); lifetime.Cancel(); Original.Close();
        previewFile?.Dispose(); trackedFile?.Dispose();
        lifetime.Dispose(); session.Dispose();
    }
}
