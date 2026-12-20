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
    readonly Dictionary<string,Button> drawingButtons=[];
    readonly Dictionary<string,List<VrpEdit>> undoHistory=[];
    List<VrpEdit> UndoList(bool redo)
    {
        string key=P.SelectedLayerId+(redo?".redo":"");
        if (!undoHistory.TryGetValue(key,out var list)) undoHistory[key]=list=[];
        return list;
    }
    void Remember()
    {
        var list=UndoList(false);
        if (list.Count>=60) list.RemoveAt(0);
        list.Add(Edit.Clone()); UndoList(true).Clear();
    }
    void RestoreDrawing(bool redo)
    {
        var src=UndoList(redo);
        if (!Writable || cropping || src.Count==0 || stroke!=null) return;
        UndoList(!redo).Add(Edit.Clone());
        var previous=src[^1]; src.RemoveAt(src.Count-1);
        Edit.Anchors=previous.Anchors;
        Edit.StartFrame=previous.StartFrame; Edit.EndFrame=previous.EndFrame;
        FinishDrawing();
    }

    bool subtract,protect,contours=true,cropping;
    int returnFrame;
    string tool="brush";
    VrpStroke? stroke;
    void SetupDrawing()
    {
        void Choice(Panel panel,string key,Action set)
        {
            var b=new Button();
            SetToolIcon(b,key);
            AutomationProperties.SetAutomationId(b,"VideoRepair."+key);
            b.Click+=(_,_)=>{stroke=null; set(); MarkButtons(); PaintInk();};
            panel.Children.Add(b); drawingButtons.Add(key,b);
        }
        Choice(Modes,"Add",()=>subtract=false); Choice(Modes,"Subtract",()=>subtract=true);
        foreach (var id in new[]{"point","rect","brush","lasso","polygon","pan"})
            Choice(Tools,id,()=>tool=id);
        Choice(Roles,"Target",()=>protect=false); Choice(Roles,"Protect",()=>protect=true);
        foreach (var b in new[] { NewLayer, Undo, Redo, Invisible, ClearAnchor, Contour, Track })
            SetToolIcon(b,b.Name);
        Undo.Click+=(_,_)=>RestoreDrawing(false);
        Redo.Click+=(_,_)=>RestoreDrawing(true);
        Invisible.Click+=(_,_)=>ChangeAnchor(true);
        ClearAnchor.Click+=(_,_)=>ChangeAnchor(false);
        Contour.Click+=(_,_)=>{ if(comparing) { comparing=false; LayoutFrame(); contours=true; } else contours=!contours; MarkButtons(); Display(true); };
        Track.Click+=async (_,_)=>await TrackAsync();
        PickSample.Click+=async (_,_)=>await PickSampleAsync();
        NoSample.Click+=(_,_)=>{ if (Writable) { Edit.SampleId=""; Sample.Source=null; SampleRow.Visibility=Visibility.Collapsed; Changed(); } };
        FrameSample.Click+=(_,_)=>StartCrop();
        CancelCrop.Click+=(_,_)=>EndCrop();
        Ink.MouseLeftButtonDown+=BeginStroke;
        Ink.MouseMove+=MoveStroke;
        Ink.MouseLeftButtonUp+=(_,_)=>ReleaseStroke();
        UseCrop.Click+=async (_,_)=>await ConfirmCropAsync();
        Ink.MouseRightButtonDown+=(_,_)=> { if (stroke?.Tool=="polygon") ApplyStroke(); };
        Ink.LostMouseCapture+=(_,_)=>{ if (!cropping && stroke?.Tool!="polygon") {stroke=null; PaintInk();} };
        MarkButtons();
    }
    void MarkButtons()
    {
        foreach (var (key,b) in drawingButtons)
            Highlight(b,key==tool || key==(subtract?"Subtract":"Add") || key==(protect?"Protect":"Target"));
        Highlight(Contour,contours && !comparing);
        Highlight(MoveFrame,tool=="pan");
        Ink.Cursor=!cropping && (tool=="pan" || scale>1 && (comparing || Locked)) ? Cursors.Hand : Cursors.Cross;
    }
    void StartCrop()
    {
        if (!Writable) return;
        PauseVideo(); returnFrame=position; cropping=true; stroke=null;
        CropBar.Visibility=Visibility.Visible; UseCrop.IsEnabled=false;
        AB.IsEnabled=Left.IsEnabled=Right.IsEnabled=false;
        InHere.IsEnabled=OutHere.IsEnabled=Begin.IsEnabled=End.IsEnabled=Export.IsEnabled=false;
        LayoutFrame(); Display(true);
    }
    void EndCrop()
    {
        cropping=false; stroke=null;
        CropBar.Visibility=Visibility.Collapsed;
        AB.IsEnabled=Left.IsEnabled=Right.IsEnabled=true; RefreshEnabled();
        LayoutFrame(); Seek(returnFrame); Display(true);
    }
    void ChangeAnchor(bool invisible)
    {
        if (!Writable || !Inside()) return;
        PauseVideo(); Remember();
        var a=Edit.Anchors.Find(a=>a.Frame==position);
        if (invisible)
        {
            if (a==null) Edit.Anchors.Add(new VrpAnchor {Frame=position,Invisible=true});
            else a.Invisible=!a.Invisible;
        }
        else Edit.Anchors.RemoveAll(a=>a.Frame==position);
        FinishDrawing();
    }
    bool Inside() => Selected!=null && Edit.StartFrame<=position && position<Edit.EndFrame;
    VrpPoint Coord(MouseEventArgs e)
    {
        var p=e.GetPosition(Ink);
        return new(Math.Clamp(p.X/Math.Max(1,Frame.Width),0,1),Math.Clamp(p.Y/Math.Max(1,Frame.Height),0,1));
    }
    void BeginStroke(object sender,MouseButtonEventArgs e)
    {
        if (!cropping && tool=="pan") return;
        if (!Writable) return;
        if (!cropping && !Inside()) { Say(T("Outside")); return; }
        PauseVideo();
        if (comparing && !cropping) { comparing=false; LayoutFrame(); Display(true); }
        if (cropping) UseCrop.IsEnabled=false;
        if (stroke?.Tool=="polygon")
        {
            if (e.ClickCount>1) ApplyStroke();
            else { stroke.Points.Add(Coord(e)); PaintInk(); }
            return;
        }
        stroke=new VrpStroke{Tool=cropping?"rect":tool, Radius=Radius.Value, Protect=protect, Subtract=subtract, Points=[Coord(e)]};
        if (stroke.Tool!="polygon") Ink.CaptureMouse();
        if (stroke.Tool=="point") ApplyStroke();
        PaintInk();
    }
    void MoveStroke(object sender,MouseEventArgs e)
    {
        if (!Ink.IsMouseCaptured || stroke==null || e.LeftButton!=MouseButtonState.Pressed) return;
        var pt=Coord(e);
        if (stroke.Tool=="rect" && stroke.Points.Count==2) stroke.Points[1]=pt;
        else stroke.Points.Add(pt);
        PaintInk();
    }
    void ReleaseStroke()
    {
        if (stroke==null || stroke.Tool=="polygon") return;
        if (!cropping) { ApplyStroke(); return; }
        var bounds=stroke.Points;
        Ink.ReleaseMouseCapture();
        UseCrop.IsEnabled=Math.Abs(bounds[0].X-bounds[^1].X)*P.Width>=4 &&
            Math.Abs(bounds[0].Y-bounds[^1].Y)*P.Height>=4;
        PaintInk();
    }
    async Task ConfirmCropAsync()
    {
        if (!cropping || stroke==null || !Writable || Ink.IsMouseCaptured) return;
        var a=stroke.Points[0]; var b=stroke.Points[^1]; int frame=position;
        stroke=null; Ink.ReleaseMouseCapture();
        if (Math.Abs(a.X-b.X)*P.Width<4 || Math.Abs(a.Y-b.Y)*P.Height<4) return;
        var edit=Edit;
        EndCrop();
        await WorkAsync(async ct =>
        {
            edit.SampleId=await session.SampleAsync(frame,[Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Max(a.X,b.X),Math.Max(a.Y,b.Y)],ct);
            Changed(); await UpdateSampleAsync();
        },"Importing");
    }
    void ApplyStroke()
    {
        var s=stroke; stroke=null;
        Ink.ReleaseMouseCapture();
        if (s==null || !Writable || !Inside() || (s.Tool=="polygon" || s.Tool=="lasso") && s.Points.Count<3) return;
        Remember();
        var a=Edit.Anchors.Find(a=>a.Frame==position);
        if (a==null) Edit.Anchors.Add(a=new VrpAnchor{Frame=position});
        a.Invisible=false; a.Strokes.Add(s);
        contours=true; MarkButtons(); FinishDrawing();
    }
    void FinishDrawing()
    {
        ClearTracking(); DrawFilm(); PaintInk(); ShowAnchors(); RefreshEnabled(); Changed();
    }
    readonly List<Button> anchorDeletes = [];
    bool CanDeleteAnchor => !disposed && Writable && !cropping;
    void RefreshAnchorActions()
    {
        bool enabled = CanDeleteAnchor;
        foreach (var button in anchorDeletes) button.IsEnabled = enabled;
    }
    void DeleteAnchor(VrpAnchor anchor)
    {
        if (!CanDeleteAnchor || !Edit.Anchors.Contains(anchor)) return;
        if (stroke!=null) { Say(T("FinishStroke")); return; }
        Remember();
        Edit.Anchors.Remove(anchor);
        FinishDrawing();
        Say(F("AnchorDeleted",anchor.Frame+1));
    }
    void ShowAnchors()
    {
        Anchors.Children.Clear();
        anchorDeletes.Clear();
        var items=(candidate?.Edit ?? Selected?.Edit)?.Anchors.OrderBy(a=>a.Frame).ToList() ?? [];
        AnchorCount.Text=F("Anchors",items.Count,uncertain.Length);
        foreach (var a in items)
        {
            int number=a.Frame+1;
            var pair=new StackPanel { Orientation=System.Windows.Controls.Orientation.Horizontal };
            var b=new Button{Content=(a.Invisible?"○ ":"◆ ")+number,ToolTip=Stamp(a.Frame),
                Padding=new Thickness(6,3,6,3),Margin=new Thickness(3,3,1,3)};
            AutomationProperties.SetAutomationId(b,$"VideoRepair.Anchor.{number}");
            b.Click+=(_,_)=> { PauseVideo(); Seek(a.Frame); };
            string label=F("DeleteAnchor",number);
            var remove=new Button { Content="×", Width=27, ToolTip=label,
                Padding=new Thickness(0,3,0,3), Margin=new Thickness(1,3,3,3) };
            AutomationProperties.SetAutomationId(remove,$"VideoRepair.DeleteAnchor.{number}");
            AutomationProperties.SetName(remove,label);
            ToolTipService.SetShowOnDisabled(remove,true);
            remove.Click+=(_,_)=>DeleteAnchor(a);
            anchorDeletes.Add(remove);
            pair.Children.Add(b);
            pair.Children.Add(remove);
            Anchors.Children.Add(pair);
        }
        RefreshAnchorActions();
    }
    void ClearTracking()
    {
        trackedFile?.Dispose(); trackedFile=null; Tracked.Source=null; uncertain=[];
    }
    async Task TrackAsync()
    {
        if (!Writable || Running) return;
        var edit=Edit.Clone();
        if (!edit.Anchors.Any(a=>a.Strokes.Count!=0)) { Say(T("NeedMask")); return; }
        PauseVideo();
        await WorkAsync(async ct =>
        {
            var track=await session.TrackAsync(edit,ct);
            ClearTracking(); trackedFile=new Overlay(track.Path); uncertain=track.Doubt;
            comparing=false; LayoutFrame(); contours=true; MarkButtons(); ShowAnchors(); DrawFilm(); Seek(edit.StartFrame); Display(true);
            Say(uncertain.Length>0?T("Uncertain"):T("Tracked"));
        },"Tracking");
    }
    void PaintInk()
    {
        if (anchorDeletes.Count>0 && anchorDeletes[0].IsEnabled!=CanDeleteAnchor) RefreshAnchorActions();
        Ink.Children.Clear();
        if (!Ready || Selected==null || double.IsNaN(Frame.Width)) return;
        var anchor=Edit.Anchors.Find(a=>a.Frame==position);
        if (contours && !comparing && !cropping && candidate==null && anchor is {Invisible:false})
            foreach(var s in anchor.Strokes) Paint(s);
        if (stroke!=null) Paint(stroke);
    }
    void Paint(VrpStroke s)
    {
        if (s.Points.Count==0) return;
        var w=Frame.Width; var h=Frame.Height;
        var brush=cropping?Brushes.White:s.Subtract?Brushes.Tomato:s.Protect?Brushes.Gold:Brushes.Turquoise;
        var pts=new PointCollection(s.Points.Select(p=>new Point(p.X*w,p.Y*h)));
        if (s.Tool=="rect")
        {
            var bounds=new Rect(pts[0],pts[^1]);
            var r=new Rectangle{Width=bounds.Width,Height=bounds.Height,Stroke=brush,Fill=brush,Opacity=.38,StrokeThickness=3};
            Canvas.SetLeft(r,bounds.X); Canvas.SetTop(r,bounds.Y); Ink.Children.Add(r);
        }
        else if (s.Tool is "polygon" or "lasso")
            Ink.Children.Add(new System.Windows.Shapes.Polygon{Points=pts,Stroke=brush,Fill=brush,StrokeThickness=2,Opacity=.5});
        else
        {
            if (pts.Count==1) pts.Add(new Point(pts[0].X+.01,pts[0].Y));
            Ink.Children.Add(new System.Windows.Shapes.Polyline{Points=pts,Stroke=brush,
                StrokeThickness=Math.Max(2,2*s.Radius*Math.Min(w,h)),StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,Opacity=.48});
        }
    }
}
