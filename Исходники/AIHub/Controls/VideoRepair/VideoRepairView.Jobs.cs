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

public partial class VideoRepairView
{
    BackgroundOperationController? Controller => ApplicationBackgroundOperations.Current;
    BackgroundOperationState? JobState() => Controller?.PendingOperations.FirstOrDefault(x =>
        x.Kind==VideoRepairSession.Kind && string.Equals(x.Project,ProjectPath,StringComparison.OrdinalIgnoreCase));
    void SetupJobs()
    {
        Prompt.TextChanged += (_,_)=> { if (Writable && !updating) { Edit.Prompt=Prompt.Text; Changed(); } };
        LayerName.TextChanged += (_,_)=> { if (Writable && !updating) { Selected!.Name=LayerName.Text; Changed(); } };
        LayerName.LostFocus += (_,_)=>DrawFilm();
        Normal.Click += async (_,_)=>await ProfileAsync(false,Edit.ControlNet);
        Lite.Click += async (_,_)=>await ProfileAsync(true,Edit.ControlNet);
        ControlNet.Click += async (_,_)=>await ProfileAsync(Edit.Lite,Edit.Method=="surface" || !Edit.ControlNet);
        Detail.Click += (_,_)=>Method("detail");
        Expression.Click += async (_,_)=>await ProfileAsync(Edit.Lite,Edit.ControlNet,!Edit.Expression);
        Surface.Click += (_,_)=>Method("surface");
        Examples.Click += (_,_)=>ShowExamples();
        Accept.Click += (_,_)=>ApplyChoice("Accept");
        Reject.Click += (_,_)=>ApplyChoice("Reject");
        Delete.Click += async (_,_)=> { if (candidate is {} option) await AskDeleteAsync(option); };
        Unaccept.Click += (_,_)=>ApplyChoice("Unaccept");
        OpenLatest.Click += (_,_)=> { if (LatestOption() is {} option) ViewVariant(option); };
        ReturnPreview.Click += (_,_)=>ExitCandidate();
        Generate.Click += async (_,_)=>await GenerateAsync();
        PauseJob.Click += async (_,_)=>await PauseOrResumeAsync();
        StopJob.Click += async (_,_)=>await CancelAsync();
        void Method(string name)
        {
            if (!Writable || Running) return;
            Edit.Method=Edit.Method==name?"model":name; Edit.Expression=false; Profile(); Changed();
        }
    }

    async Task GenerateAsync()
    {
        if (Running || !Writable || cropping || stroke!=null || refreshing!=null) return;
        try
        {
            var job=session.NewJob(Selected!);
            var edit=job.Edit;
            if (edit.Method!="surface" &&
                !await OfferDownloadAsync(edit.Lite,edit.ControlNet,edit.Method=="detail" && edit.Expression)) return;
            await RunJobAsync(job,null,lifetime.Token);
        }
        catch(Exception ex) { Error(ex); }
    }

    internal async Task RunJobAsync(VrpJob job,BackgroundOperationState? restored,CancellationToken token)
    {
        if (active!=null || !Ready) throw new InvalidOperationException("VideoRepair.InvalidProject");
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,token);
        active=cts; JobText.Text=T("Preparing"); Bar.IsIndeterminate=true;
        try
        {
            var running=session.RunAsync(job,T("Title")+" · "+P.Title,cts.Token,restored);
            RefreshEnabled(); DrawFilm(); Profile();
            await running;
            Say(T("Finished"));
            if (IsVisible && Selected?.Id==job.LayerId && Controller?.State?.Notice is { } notice
                && notice.Kind==VideoRepairSession.Kind && notice.Project==ProjectPath) Controller.Acknowledge(notice.Id);
        }
        finally
        {
            active=null; Bar.IsIndeterminate=false;
            if (!disposed) { RenderVariants(); RefreshEnabled(); DrawFilm(); }
        }
    }

    void UpdatePause()
    {
        var state=JobState();
        bool paused=state?.Phase==BackgroundOperationPhase.Paused || active==null && P.Job!=null;
        PauseJob.IsEnabled=paused || state?.Phase==BackgroundOperationPhase.Running;
        PauseJob.Content=T(paused?"Resume":"PauseJob");
        if (paused) { Bar.IsIndeterminate=false; JobText.Text=T("Paused"); }
        else if (JobText.Text==T("Paused") && P.Job is {} job)
        { JobText.Text=T(job.Stage); Bar.IsIndeterminate=true; }
        if (fullscreen && Running) Say(JobText.Text);
    }
    async Task PauseOrResumeAsync()
    {
        try
        {
            if (Controller is {} c && JobState() is {} state)
            {
                if (active==null || state.Phase==BackgroundOperationPhase.Paused) await c.ResumeAsync(state.Id,lifetime.Token);
                else await c.PauseAsync(state.Id);
            }
            else if (active==null && P.Job!=null) await RunJobAsync(P.Job,null,lifetime.Token);
        }
        catch(Exception ex) { Error(ex); }
    }
    async Task CancelAsync()
    {
        try
        {
            if (active!=null) { active.Cancel(); return; }
            if (JobState() is {} state) Controller?.DiscardPending(state.Id);
            P.Job=null; await session.Store.SaveAsync(); RefreshEnabled(); DrawFilm();
        }
        catch(Exception ex) { Error(ex); }
    }

    void Shortcuts(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.Escape)
        {
            if (cropping) EndCrop();
            else if (fullscreen) FullView();
            else if (stroke!=null) { stroke=null; Ink.ReleaseMouseCapture(); PaintInk(); }
            else if (candidate!=null) ExitCandidate();
            e.Handled=true; return;
        }
        if (!Ready || e.OriginalSource is TextBox) return;
        switch ((Keyboard.Modifiers,e.Key))
        {
            case (ModifierKeys.Control,Key.Z): RestoreDrawing(false); break;
            case (ModifierKeys.Control,Key.Y): RestoreDrawing(true); break;
            case (ModifierKeys.Control,Key.S): _=SaveNowAsync(); break;
            case (ModifierKeys.None,Key.Space) when e.OriginalSource is not Button: if(!e.IsRepeat) TogglePlay();break;
            case (ModifierKeys.None,Key.Left): PauseVideo();Seek(position-1);break;
            case (ModifierKeys.None,Key.Right): PauseVideo();Seek(position+1);break;
            case (ModifierKeys.None,Key.Enter) when stroke?.Tool=="polygon": ApplyStroke();break;
            case (ModifierKeys.None,Key.F11): FullView();break;
            default:return;
        }
        e.Handled=true;
    }

    void ShowExamples()
    {
        var cards=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
        var dialog=new Window {Owner=owner,Title=T("Examples"),Width=Math.Min(910,owner.ActualWidth*.9),
            Height=Math.Min(600,owner.ActualHeight*.92),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Background,Foreground=Foreground,Content=new ScrollViewer {Content=cards,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        try
        {
            foreach(var (key,name) in new[]{("mTA","H3"),("mLiteR","H3 Lite"),("coatCtrl","H3 + ControlNet"),("swLiteR","H3 Lite"),("remRef","H3")})
            {
                var group=new StackPanel {Width=240,Margin=new Thickness(16)};
                group.Children.Add(new TextBlock{Text=name,FontSize=17,FontWeight=FontWeights.SemiBold});
                group.Children.Add(new System.Windows.Controls.Image{Source=LoadBitmap(Path.Combine(AppContext.BaseDirectory,"Assets","VideoRepair",key+".png"),360),Height=310,Margin=new Thickness(0,8,0,8)});
                group.Children.Add(new TextBlock{Text=T(key),TextWrapping=TextWrapping.Wrap});
                cards.Children.Add(group);
            }
            cards.Children.Add(new TextBlock{Text=T("ExamplesHint"),Width=240,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(16)});
            dialog.ShowDialog();
        }
        catch(Exception ex) { Error(ex); }
    }
}
