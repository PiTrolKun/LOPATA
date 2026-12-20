using AIHub.Services.VideoRepair;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls;

public partial class VideoRepairView
{
    VrpVariant? candidate;
    string viewed="";
    readonly List<(VrpVariant item, Button open, Button remove)> variantButtons=[];

    internal static int ReviewFrame(VrpEdit edit)
    {
        int middle=edit.StartFrame+(edit.EndFrame-edit.StartFrame)/2;
        return edit.Anchors.Where(a=>!a.Invisible && a.Frame>=edit.StartFrame && a.Frame<edit.EndFrame
                && a.Strokes.Any(s=>!s.Protect && !s.Subtract && s.Points.Count>0))
            .MinBy(a=>Math.Abs(a.Frame-middle))?.Frame ?? middle;
    }

    VrpVariant? LatestOption() => Selected is {} l
        ? l.Variants.LastOrDefault(v=>!v.Rejected && v.Id!=l.AcceptedId) : null;

    bool CanChangeOption(VrpLayer l,VrpVariant option) =>
        !disposed && extra==null && !cropping && l==Selected && l.Variants.Contains(option)
        && l.Id!=P.Job?.LayerId && P.Job?.IncludedIds.Contains(option.Id)!=true;

    void RefreshVariantActions()
    {
        var l=Selected;
        bool open=Ready && extra==null && !cropping;
        var latest=LatestOption();
        OpenLatest.Visibility=Show(candidate==null && latest!=null && !cropping);
        if (latest!=null && l!=null)
        {
            string label=F("OpenLatest",l.Variants.IndexOf(latest)+1);
            OpenLatest.Content="▶  "+label;
            OpenLatest.ToolTip=T("OptionHelp");
            AutomationProperties.SetName(OpenLatest,label);
        }
        OpenLatest.IsEnabled=ReturnPreview.IsEnabled=open;
        foreach (var (item,button,remove) in variantButtons)
        {
            button.IsEnabled=open;
            bool accepted=l?.AcceptedId==item.Id;
            remove.IsEnabled=!accepted && l!=null && CanChangeOption(l,item);
            remove.ToolTip=accepted ? T("AcceptedHelp") : remove.IsEnabled
                ? AutomationProperties.GetName(remove) : T("OptionInUse");
        }
        bool chosen=candidate!=null && l!=null && CanChangeOption(l,candidate);
        bool applied=candidate!=null && candidate.Id==l?.AcceptedId;
        VariantActions.Visibility=ReturnPreview.Visibility=Show(candidate!=null);
        Accept.Visibility=Reject.Visibility=Delete.Visibility=Show(!applied);
        Unaccept.Visibility=Show(applied);
        Unaccept.IsEnabled=chosen && applied;
        Reject.IsEnabled=Delete.IsEnabled=chosen && !applied;
        Accept.IsEnabled=Reject.IsEnabled && candidate?.Id==viewed && refreshing==null;
        AB.ToolTip=T(candidate==null?"AB":"LeaveForCompare");
    }

    void RenderVariants()
    {
        Variants.Children.Clear();
        variantButtons.Clear();
        var layer=Selected;
        if (layer==null) return;
        VariantsHeading.Text=T("Variants")+"  ·  "+layer.Variants.Count;
        int n=0;
        foreach (var v in layer.Variants)
        {
            n++;
            var icon=new Image {Stretch=Stretch.Uniform,Width=50,Height=42,Margin=new Thickness(0,0,6,0)};
            string model=v.Edit.Method=="surface"?T("Surface"):v.Model+(v.Edit.ControlNet?" + C":"");
            string label=F("OpenOption",n);
            var text=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
            text.Children.Add(new TextBlock {Text="▶  "+label,FontWeight=FontWeights.SemiBold,FontSize=12});
            text.Children.Add(new TextBlock {Text=(v.Id==layer.AcceptedId?"✓ ":v.Rejected?"× ":"")+model,
                FontSize=11,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=83});
            var panel=new DockPanel();
            panel.Children.Add(icon);
            panel.Children.Add(text);
            var tile=new Button {Content=panel,Padding=new Thickness(4),ToolTip=T("OptionHelp")+"\n"+model+
                "\n"+v.Edit.Prompt+"\n"+Stamp(v.Edit.StartFrame)+" – "+Stamp(v.Edit.EndFrame)};
            AutomationProperties.SetAutomationId(tile,"VideoRepair.Variant."+n);
            AutomationProperties.SetName(tile,label+" · "+model);
            Highlight(tile,v==candidate);
            if (v.Rejected && v!=candidate) tile.Opacity=.65;
            tile.Click+=(_,_)=>ViewVariant(v);
            var row=new DockPanel();
            var remove=new Button {Content="×",Width=30,Padding=new Thickness(0),FontSize=19};
            AutomationProperties.SetAutomationId(remove,"VideoRepair.DeleteVariant."+n);
            AutomationProperties.SetName(remove,F("DeleteVariant",n));
            ToolTipService.SetShowOnDisabled(remove,true);
            remove.Click+=async (_,_)=>await AskDeleteAsync(v);
            DockPanel.SetDock(remove,Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(tile);
            Variants.Children.Add(row);
            variantButtons.Add((v,tile,remove));
            _=LoadThumbAsync(v,icon);
        }
    }

    readonly Dictionary<string,BitmapImage> icons=[];
    async Task LoadThumbAsync(VrpVariant v,System.Windows.Controls.Image icon)
    {
        try
        {
            if (icons.TryGetValue(v.Id,out var saved)) { icon.Source=saved;return; }
            var ct=lifetime.Token;
            var path=await session.GetAsync(v.VideoId,ct);
            if (disposed || icons.ContainsKey(v.Id)) { if (!disposed) icon.Source=icons[v.Id]; return; }
            var player=new MediaPlayer {IsMuted=true,ScrubbingEnabled=true};
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaOpened+=(_,_)=>ready.TrySetResult(true);
            player.MediaFailed+=(_,_)=>ready.TrySetResult(false);
            try
            {
                player.Open(new Uri(path));
                if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(6),ct)) return;
                player.Play(); player.Pause();
                player.Position=TimeSpan.FromSeconds(P.Times[ReviewFrame(v.Edit)]-P.Times[v.Edit.StartFrame]);
                await Task.Delay(180,ct);
                if (disposed || !P.Layers.Any(l=>l.Variants.Contains(v))) return;
                int w=128,h=(int)Math.Clamp(128d*P.Height/P.Width,32,220);
                var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                var visual=new DrawingVisual();
                using (var d=visual.RenderOpen()) d.DrawVideo(player,new Rect(0,0,w,h));
                target.Render(visual);
                var enc=new JpegBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(target));
                using var buffer=new MemoryStream(); enc.Save(buffer); buffer.Position=0;
                icon.Source=icons[v.Id]=Decode(buffer,0);
            }
            finally { player.Close(); }
        }
        catch (Exception ex) { if (!disposed) Log(ex.Message); }
    }

    void ViewVariant(VrpVariant v)
    {
        if (disposed || !Ready || extra!=null || cropping || Selected==null || !Selected.Variants.Contains(v)) return;
        if (stroke!=null) { Say(T("FinishStroke")); return; }
        PauseVideo();
        // Keep the frame when comparing two takes of the same interval.
        int frame=candidate!=null && candidate!=v && position>=v.Edit.StartFrame && position<v.Edit.EndFrame
            ? position : ReviewFrame(v.Edit);
        if (candidate==v && previewFile!=null) { Seek(frame); return; }
        candidate=v;
        updating=true; Prompt.Text=v.Edit.Prompt; updating=false;
        ApplyViewSettings(v.Edit);
        ClearTracking(); ShowAnchors(); _=UpdateSampleAsync();
        RenderVariants();
        UpdatePreview();
        Seek(frame); DrawFilm(); Display(true);
    }

    void ExitCandidate()
    {
        if (candidate!=null && Selected!=null)
        {
            PauseVideo();
            SelectLayer(Selected);
        }
    }

    void ApplyChoice(string command)
    {
        if (candidate is not {} v || Selected is not {} l || !CanChangeOption(l,v)) return;
        if (command=="Unaccept")
        {
            if (v.Id!=l.AcceptedId) return;
            l.AcceptedId="";
            l.Enabled=true;
        }
        else
        {
            if (v.Id==l.AcceptedId) return;
            if (command=="Reject") v.Rejected=true;
            else if (command=="Accept")
            {
                if (viewed!=v.Id || refreshing!=null) { Say(T("Wait")); return; }
                l.AcceptedId=v.Id; v.Rejected=false; l.Enabled=true;
                contours=false;
            }
            else return;
        }
        Changed();
        ExitCandidate();
    }

    async Task AskDeleteAsync(VrpVariant v)
    {
        if (Selected is not {} l || !CanChangeOption(l,v) || l.AcceptedId==v.Id) return;
        try
        {
            var size=session.Store.RemovableBytes(v);
            string title=F("DeleteVariant",l.Variants.IndexOf(v)+1);
            if (MessageBox.Show(owner,F("RemoveConfirm",size/1048576d),title,
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                await DeleteConfirmedAsync(l,v);
        }
        catch(Exception ex) { Error(ex); }
    }

    async Task DeleteConfirmedAsync(VrpLayer l,VrpVariant v)
    {
        if (!CanChangeOption(l,v) || l.AcceptedId==v.Id) return;
        bool removed=false;
        await WorkAsync(async ct =>
        {
            await session.Store.DeleteVariantAsync(l,v,ct);
            icons.Remove(v.Id);
            removed=true;
        },"Deleting");
        if (disposed || !removed || l!=Selected) return;
        if (candidate==v) ExitCandidate();
        else { RenderVariants(); RefreshEnabled(); LayoutFrame(); }
        if (refreshing==null) Say(T("OptionDeleted"));
    }
}
