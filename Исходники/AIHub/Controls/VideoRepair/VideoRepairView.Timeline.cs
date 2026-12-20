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
    BitmapImage? thumbnails;
    double from, span;
    bool syncingScroll, browsingFilm;
    Rectangle? playhead;
    int grip;
    int[] uncertain = [];
    string Stamp(int i) => TimeSpan.FromSeconds(P.Times[Math.Clamp(i,0,P.FrameCount)]).ToString(P.Times[^1] >= 3600 ? @"hh\:mm\:ss\.fff" : @"mm\:ss\.fff");
    double X(int i) => (P.Times[i]-from)/span*Film.ActualWidth;
    int At(double x) => session.Index(from+Math.Clamp(x/Math.Max(1,Film.ActualWidth),0,1)*span);

    void SetupTimeline()
    {
        AutomationProperties.SetName(FilmScroll,T("FilmScroll"));
        FilmScroll.ToolTip=T("FilmScroll");
        FilmScroll.ValueChanged += (_,e) =>
        {
            if (syncingScroll || !Ready || span<=0) return;
            from=e.NewValue;
            browsingFilm=playing && (P.Times[position]<from || P.Times[position]>=from+span);
            DrawFilm();
        };
        Film.SizeChanged += (_,_) => DrawFilm();
        Film.MouseLeftButtonDown += (_,e) =>
        {
            if (!Ready) return;
            var at=e.GetPosition(Film);
            PauseVideo();
            var left=Math.Abs(at.X-X(Edit.StartFrame)); var right=Math.Abs(at.X-X(Edit.EndFrame));
            grip = Writable && !cropping && at.Y>=41 && Math.Min(left,right)<11 ? left<=right ? -1 : 1 : 2;
            if (grip!=2) Remember();
            Film.CaptureMouse(); DragRange(at.X); e.Handled=true;
        };
        Film.MouseMove += (_,e) =>
        {
            if (grip!=0 && Film.IsMouseCaptured) DragRange(e.GetPosition(Film).X);
        };
        Film.LostMouseCapture += (_,_) => { if (grip is 1 or -1) Changed(); grip=0; };
        Film.MouseLeftButtonUp += (_,_) => Film.ReleaseMouseCapture();
        Film.MouseWheel += (_,e) =>
        {
            if (!Ready) return;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                FilmScroll.Value=Math.Clamp(from - Math.Sign(e.Delta)*span*.18,0,FilmScroll.Maximum);
            }
            else TimelineZoom.Value+=Math.Sign(e.Delta)*.085;
            e.Handled=true;
        };
        More.Click += (_,_) => TimelineZoom.Value+=.1;
        Less.Click += (_,_) => TimelineZoom.Value-=.1;
        TimelineZoom.ValueChanged += (_,_) => { if (Ready) DrawFilm(); };
        InHere.Click += (_,_) => SetRange(true,position);
        OutHere.Click += (_,_) => SetRange(false,position+1);
        foreach (var box in new[]{Begin,End})
        {
            box.LostKeyboardFocus += (_,_) => Parse(box);
            box.KeyDown += (_,e) => { if (e.Key==Key.Enter) { Parse(box); Film.Focus(); e.Handled=true; } };
        }
    }

    void Parse(TextBox box)
    {
        if (!Writable || updating || cropping) return;
        var val=box.Text.Trim().Replace(',','.');
        if (val.Count(c=>c==':')==1) val="00:"+val;
        if (TimeSpan.TryParse(val,System.Globalization.CultureInfo.InvariantCulture,out var t))
        {
            int idx=Array.BinarySearch(P.Times,t.TotalSeconds);
            if (idx<0) { idx=~idx; if (idx>0 && (idx>=P.Times.Length || t.TotalSeconds-P.Times[idx-1]<P.Times[idx]-t.TotalSeconds)) idx--; }
            SetRange(box==Begin,idx);
        }
        DrawFilm();
    }

    void SetRange(bool start,int frame)
    {
        if (!Writable || cropping) return;
        frame=start?Math.Clamp(frame,0,Edit.EndFrame-1):Math.Clamp(frame,Edit.StartFrame+1,P.FrameCount);
        if (frame==(start?Edit.StartFrame:Edit.EndFrame)) return;
        if (grip==0) Remember();
        if (start) Edit.StartFrame=frame; else Edit.EndFrame=frame;
        ClearTracking(); DrawFilm(); PaintInk();
        if (grip==0) Changed();
    }
    void DragRange(double x)
    {
        var i=At(x);
        if (grip==2) Seek(i);
        else SetRange(grip<0,i+(grip>0?1:0));
    }

    void CursorAtFrame()
    {
        if (span<=0 || playhead==null) return;
        double x=X(position);
        if (x>=0 && x<Film.ActualWidth || !playing) browsingFilm=false;
        if ((x<0 || x>=Film.ActualWidth) && grip==0 && playing && !browsingFilm && !FilmScroll.IsMouseCaptureWithin)
        {
            from=Math.Max(0,Math.Min(P.Times[^1]-span,P.Times[position]-span*.12));
            DrawFilm(); return;
        }
        Canvas.SetLeft(playhead,x);
    }

    void DrawFilm()
    {
        if (!Ready || Film.ActualWidth<10) return;
        Film.Children.Clear();
        var width=Film.ActualWidth; var h=Film.Height;
        var dur=P.Times[^1];
        var nextSpan=dur/Math.Pow(Math.Max(1,dur/.4),TimelineZoom.Value);
        if (span!=nextSpan)
        {
            var center=P.Times[position];
            if (span>0 && (center<from || center>=from+span)) center=from+span/2;
            span=nextSpan;
            from=Math.Clamp(center-span/2,0,Math.Max(0,dur-span));
        }
        // Changing Maximum can coerce Value. A layout update must not act like a user drag.
        syncingScroll=true;
        try
        {
            FilmScroll.Maximum=Math.Max(0,dur-span);
            FilmScroll.ViewportSize=span;
            FilmScroll.SmallChange=span*.08;
            FilmScroll.LargeChange=span*.9;
            FilmScroll.Value=from;
            FilmScroll.Visibility=Show(span<dur);
        }
        finally { syncingScroll=false; }
        void Place(FrameworkElement el,double x,double y)
        {
            Canvas.SetLeft(el,x); Canvas.SetTop(el,y); Film.Children.Add(el);
        }
        Rectangle BarAt(double x,double y,double w,double height,Brush color)
        {
            var bar=new Rectangle { Width=Math.Max(1,w),Height=height,Fill=color,IsHitTestVisible=false };
            Place(bar,x,y); return bar;
        }
        int slots=Math.Max(2,(int)((width-83)/105));
        for (int j=0;j<=slots;j++)
        {
            var x=(width-82)*j/slots;
            Place(new TextBlock{Text=Stamp(j==slots && from+span>=dur-.00001 ? P.FrameCount : At(j==slots?width:x)),FontSize=11,IsHitTestVisible=false},Math.Min(x,width-77),0);
        }
        var c=Brushes.Turquoise;
        if (thumbnails!=null)
        {
            var strip=new ImageBrush(thumbnails){Stretch=Stretch.Fill,Viewbox=new Rect(from/dur,0,span/dur,1)};
            BarAt(0,44,width,h-55,strip);
        }
        if (Selected!=null)
        {
            var a=X(Edit.StartFrame); var b=X(Edit.EndFrame);
            BarAt(a,42,b-a,2,c); BarAt(a,h-12,b-a,2,c);
            foreach (double x in new[]{a,b})
                if (x>=0 && x<=width) BarAt(Math.Clamp(x-3,0,width-7),43,7,h-53,c);
            foreach (var anchor in Edit.Anchors)
                BarAt(X(anchor.Frame)-2,h-7,5,5,anchor.Invisible?Brushes.Gray:c).RenderTransform=new RotateTransform(45,2,2);
            foreach (var i in uncertain) BarAt(X(i),h-3,2,3,Brushes.Orange);
            if (!Begin.IsKeyboardFocused || grip!=0) Begin.Text=Stamp(Edit.StartFrame);
            if (!End.IsKeyboardFocused || grip!=0) End.Text=Stamp(Edit.EndFrame);
            DurationLabel.Text=F("RangeInfo",Edit.StartFrame+1,Edit.EndFrame,P.Times[Edit.EndFrame]-P.Times[Edit.StartFrame]);
        }
        if (P.Job is { } task)
        {
            var start=X(task.Edit.StartFrame);
            var activeBar=BarAt(start,38,X(task.Edit.EndFrame)-start,4,Brushes.Orange);
            AutomationProperties.SetName(activeBar,T("InProgress"));
        }
        var bounds=P.Layers.SelectMany(l=>new[]{l.Edit.StartFrame,l.Edit.EndFrame}).Distinct().Order().ToArray();
        for (int j=1;j<bounds.Length;j++)
        {
            int lo=bounds[j-1],hi=bounds[j];
            double x=Math.Max(0,X(lo)), right=Math.Min(width,X(hi));
            if (x>=right) continue;
            var items=P.Layers.Where(l=> l.Edit.StartFrame<=lo && l.Edit.EndFrame>=hi).ToArray();
            if (items.Length==0) continue;
            Brush line=items.Contains(Selected)?c:Brushes.SlateGray;
            BarAt(x,35,right-x,2,line);
            var b=new Button{ Content="×"+items.Length,Height=20,Padding=new Thickness(5,0,5,0),
                FontSize=12, Margin=new Thickness(), BorderBrush=line,ToolTip=string.Join("\n",items.Select(Describe)) };
            b.Click+=(_,_)=> { if (items.Length==1) SelectLayer(items[0]); else LayerMenu(b,items,false); };
            b.PreviewMouseRightButtonUp+=(_,e)=> { e.Handled=true; LayerMenu(b,items,true); };
            Place(b,Math.Clamp((right+x)/2-15,0,Math.Max(0,width-32)),16);
        }
        playhead=BarAt(X(position),38,2,h-38,Brushes.White);
    }
    void LayerMenu(Button b,VrpLayer[] items,bool toggle)
    {
        var menu=new ContextMenu{PlacementTarget=b};
        for(int i=0;i<items.Length;i++)
        {
            var layer=items[i];
            var row=new System.Windows.Controls.MenuItem { Header=$"×{i+1}   {Describe(layer)}" };
            var action=new System.Windows.Controls.MenuItem {Header=T(layer.Enabled?"Disable":"Enable"),
                IsEnabled=CanToggle(layer)};
            action.Click+=(_,_)=>ToggleLayer(layer);
            if (toggle)
            {
                action.Header=row.Header+"    ·    "+action.Header;
                menu.Items.Add(action);
            }
            else
            {
                row.Click+=(_,_)=>SelectLayer(layer);
                row.ContextMenu=new ContextMenu(); row.ContextMenu.Items.Add(action);
                menu.Items.Add(row);
            }
        }
        menu.IsOpen=true;
    }
    bool CanToggle(VrpLayer l) => l.Id!=P.Job?.LayerId && l.AcceptedId!="" && extra==null && !cropping;
    void ToggleLayer(VrpLayer layer)
    {
        if (!CanToggle(layer)) return;
        layer.Enabled=!layer.Enabled;
        Changed(); ClearTracking(); DrawFilm(); UpdatePreview(); RefreshEnabled();
    }
}
