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
    // One media clock and one audio path. Render only the frames changed by active edits.
    sealed class Overlay : IDisposable
    {
        readonly BinaryReader reader;
        readonly string file;
        readonly Dictionary<int,(long pos,int length)> offsets = [];
        internal Overlay(string path)
        {
            file = path;
            reader = new BinaryReader(File.OpenRead(path));
            var stream = reader.BaseStream;
            try
            {
                while (stream.Position < stream.Length)
                {
                    var i=reader.ReadInt32(); var length=reader.ReadInt32();
                    if (length is <1 or >64000000 || length>stream.Length-stream.Position)
                        throw new InvalidDataException("VideoRepair.InvalidProject");
                    offsets[i]=(stream.Position,length);
                    stream.Seek(length,SeekOrigin.Current);
                }
            }
            catch { reader.Dispose(); throw; }
        }
        internal bool Covers(VrpEdit edit)
        {
            for (int i=edit.StartFrame;i<edit.EndFrame;i++)
                if (!offsets.ContainsKey(i)) return false;
            return true;
        }
        internal BitmapImage? Get(int index,int width=0)
        {
            if (!offsets.TryGetValue(index,out var entry)) return null;
            reader.BaseStream.Position=entry.pos;
            using var s=new MemoryStream(reader.ReadBytes(entry.length));
            return Decode(s,width);
        }
        public void Dispose()
        {
            reader.Dispose();
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    static BitmapImage LoadBitmap(string path,int width=0)
    {
        using var s=File.OpenRead(path);
        return Decode(s,width);
    }
    static BitmapImage Decode(Stream stream,int width)
    {
        var image=new BitmapImage();
        image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=stream; image.DecodePixelWidth=width; image.EndInit(); image.Freeze();
        return image;
    }
    Overlay? previewFile, trackedFile;
    CancellationTokenSource? refreshing;
    bool comparing,fullscreen,playing,proxy;
    bool updatingPan;
    string beforePan="brush";
    double split=.5, scale=1, panX,panY;
    int position, displayed=-1;
    Point? dragFrom;
    bool sliding;

    void SetupPlayer()
    {
        Original.MediaOpened += (_,_) => { LayoutFrame(); Seek(position); };
        Original.MediaEnded += (_,_) =>
        {
            if (disposed || !playing) return;
            PauseVideo();
            if (repeat && Selected!=null) { Seek(Edit.StartFrame); TogglePlay(); }
            else Seek(P.FrameCount-1);
        };
        Original.MediaFailed += async (_,e) =>
        {
            if (disposed) return;
            if (proxy) { Error(e.ErrorException); return; }
            proxy=true;
            try
            {
                Say(T("Proxy"));
                var path=await session.ProxyAsync(lifetime.Token);
                if (disposed) return;
                Original.Source=new Uri(path); Original.Play(); Original.Pause(); Say(T("Ready"));
            }
            catch (Exception ex) { Error(ex); }
        };
        Play.Click += (_,_) => TogglePlay();
        Prev.Click += (_,_) => { PauseVideo(); Seek(position-1); };
        Next.Click += (_,_) => { PauseVideo(); Seek(position+1); };
        Loop.Click += (_,_) => ToggleRepeat();
        LoopRange.Click += (_,_) => ToggleRepeat();
        MoveFrame.Click += (_,_) =>
        {
            if (cropping || stroke!=null) return;
            if (tool=="pan") tool=beforePan;
            else { beforePan=tool; tool="pan"; }
            MarkButtons();
        };
        foreach (var bar in new[] { FrameHorizontal, FrameVertical })
        {
            AutomationProperties.SetAutomationId(bar,"VideoRepair."+bar.Name);
            AutomationProperties.SetName(bar,T(bar.Name));
            bar.ToolTip=T(bar.Name);
            bar.ValueChanged += (_,_) =>
            {
                if (updatingPan || !Ready) return;
                panX=FrameHorizontal.Maximum/2-FrameHorizontal.Value;
                panY=FrameVertical.Maximum/2-FrameVertical.Value;
                LayoutFrame();
            };
        }
        Sound.Click += (_,_) => { Original.IsMuted=!Original.IsMuted; Highlight(Sound,Original.IsMuted); };
        Full.Click += (_,_) => FullView();
        Shrink.Click += (_,_) => Zoom(.8);
        Enlarge.Click += (_,_) => Zoom(1.25);
        Fit.Click += (_,_) => Zoom(0);
        AB.Click += (_,_) =>
        {
            if (candidate!=null)
            {
                if (extra!=null) return;
                ExitCandidate(); comparing=true;
            }
            else comparing=!comparing;
            LayoutFrame(); MarkButtons(); Display(true);
        };
        Viewport.SizeChanged += (_,_) => LayoutFrame();
        Viewport.PreviewMouseWheel += (_,e) => { Zoom(e.Delta>0?1.25:.8); e.Handled=true; };
        Viewport.PreviewMouseDown += (_,e) =>
        {
            bool rightDrag=e.ChangedButton==MouseButton.Right && Ink.IsMouseOver && stroke==null;
            bool leftDrag=e.ChangedButton==MouseButton.Left && (Keyboard.IsKeyDown(Key.Space) ||
                Ink.IsMouseOver && !cropping && (tool=="pan" || comparing || Locked));
            if (scale<=1 || !(rightDrag || leftDrag || e.ChangedButton==MouseButton.Middle)) return;
            if (!Viewport.CaptureMouse()) return;
            dragFrom=e.GetPosition(Viewport);
            Viewport.Cursor=Cursors.Hand;
            e.Handled=true;
        };
        Viewport.PreviewMouseMove += (_,e) =>
        {
            if (dragFrom is not {} p) return;
            var at=e.GetPosition(Viewport);
            panX+=at.X-p.X; panY+=at.Y-p.Y; dragFrom=at; LayoutFrame(); e.Handled=true;
        };
        Viewport.PreviewMouseUp += (_,e) =>
        {
            if (dragFrom==null) return;
            dragFrom=null; Viewport.ReleaseMouseCapture(); e.Handled=true;
        };
        Viewport.LostMouseCapture += (_,_) => { dragFrom=null; Viewport.Cursor=null; };
        Divider.MouseLeftButtonDown += (_,e) => { sliding=true; Divider.CaptureMouse(); e.Handled=true; };
        Divider.MouseMove += (_,e) =>
        {
            if (sliding && e.LeftButton==MouseButtonState.Pressed)
            {
                split=Math.Clamp(e.GetPosition(Frame).X/Math.Max(1,Frame.ActualWidth),0,1);
                LayoutFrame();
            }
        };
        Divider.MouseLeftButtonUp += (_,_) => { sliding=false; Divider.ReleaseMouseCapture(); };
    }
    bool repeat;

    void ToggleRepeat()
    {
        if (!Ready || Selected==null || cropping || PreviewBlocked) return;
        repeat=!repeat;
        Highlight(Loop,repeat);
        Highlight(LoopRange,repeat);
        if (!repeat) return;
        if (!playing || !Inside()) Seek(Edit.StartFrame);
        if (!playing) TogglePlay();
    }

    void FullView()
    {
        fullscreen=!fullscreen;
        Left.Visibility=Right.Visibility=Header.Visibility=Timeline.Visibility=Show(!fullscreen);
        if (fullscreen) LeftWidth.Width=RightWidth.Width=new GridLength(0);
        else Widths();
    }
    void Zoom(double factor)
    {
        double next=Math.Clamp(scale*factor,1,7);
        panX*=next/scale;
        panY*=next/scale;
        scale=next;
        if (scale<=1)
        {
            panX=panY=0;
            if (tool=="pan") { tool=beforePan; MarkButtons(); }
        }
        Fit.Content=$"{scale:P0}";
        LayoutFrame();
    }
    void LayoutFrame()
    {
        if (!Ready || Viewport.ActualHeight<=0 || Viewport.ActualWidth<=0) return;
        var k=Math.Min(Viewport.ActualWidth/P.Width,Viewport.ActualHeight/P.Height)*scale;
        var w=Frame.Width=P.Width*k; var h=Frame.Height=P.Height*k;
        var dx=Math.Max(0,(w-Viewport.ActualWidth)/2); var dy=Math.Max(0,(h-Viewport.ActualHeight)/2);
        Canvas.SetLeft(Frame,(Viewport.ActualWidth-w)/2+(panX=Math.Clamp(panX,-dx,dx)));
        Canvas.SetTop(Frame,(Viewport.ActualHeight-h)/2+(panY=Math.Clamp(panY,-dy,dy)));
        // Scroll bars and the hand tool move the same viewport, never the source mask.
        updatingPan=true;
        try
        {
            PlaceBar(FrameHorizontal,dx,panX,Viewport.ActualWidth);
            PlaceBar(FrameVertical,dy,panY,Viewport.ActualHeight);
        }
        finally { updatingPan=false; }
        static void PlaceBar(System.Windows.Controls.Primitives.ScrollBar bar,double limit,double offset,double visible)
        {
            bar.Visibility=Show(limit>.01);
            bar.Maximum=2*limit;
            bar.ViewportSize=visible;
            bar.SmallChange=visible*.06;
            bar.LargeChange=visible*.85;
            bar.Value=limit-offset;
        }
        MoveFrame.Visibility=Show(scale>1 && !cropping);
        bool ab=comparing && candidate==null && !cropping;
        Result.Clip=ab?new RectangleGeometry(new Rect(w*split,0,w*(1-split),h)):null;
        Divider.Margin=new Thickness(Math.Clamp(w*split-14,0,Math.Max(0,w-28)),0,0,0);
        Divider.Visibility=Show(ab);
        Highlight(AB,ab);
        Legend.Visibility=Show(ab || candidate!=null || cropping);
        CompareLabel.MaxWidth=Math.Max(80,Viewport.ActualWidth-(MoveFrame.Visibility==Visibility.Visible?255:128));
        if (candidate!=null) UpdateReviewLabel();
        else CompareLabel.Text=T(cropping?"CropHint":ab && !P.Layers.Any(l=>l.Enabled && l.AcceptedId!="")?"OriginalOnly":"Sides");
        PaintInk();
    }
    void PauseVideo()
    {
        if (playing) Original.Pause();
        playing=false; browsingFilm=false; Play.Content="▶";
    }
    void TogglePlay()
    {
        if (playing) { PauseVideo(); return; }
        if (!Ready || cropping || PreviewBlocked) return;
        if (repeat && Selected!=null)
        {
            if (!Inside() || position==Edit.EndFrame-1) Seek(Edit.StartFrame);
        }
        else if (position==P.FrameCount-1) Seek(0);
        Original.Play(); playing=true; Play.Content="Ⅱ";
    }
    void Tick()
    {
        if (!Ready || disposed) return;
        if (Running) UpdatePause();
        if (!playing) return;
        var i=session.Index(Original.Position.TotalSeconds);
        if (repeat && Selected!=null && (i<Edit.StartFrame || i>=Edit.EndFrame)) Seek(Edit.StartFrame);
        else if (i!=position) { position=i; Display(); }
    }
    void Seek(int index)
    {
        if (!Ready) return;
        if (cropping && index!=position) { stroke=null; UseCrop.IsEnabled=false; }
        position=Math.Clamp(index,0,P.FrameCount-1);
        Original.Position=TimeSpan.FromSeconds(P.Times[position]);
        Display();
    }
    void Display(bool force=false)
    {
        if (!Ready || !force && displayed==position) return;
        displayed=position;
        TimeLabel.Text=$"{Stamp(position)} · {position+1}/{P.FrameCount}";
        try
        {
            Result.Source=previewFile?.Get(position);
            if (candidate is {} option)
            {
                UpdateReviewLabel();
                if (Inside() && Result.Source!=null && viewed!=option.Id)
                {
                    viewed=option.Id;
                    RefreshVariantActions();
                }
            }
            Tracked.Source=contours && !comparing && !cropping && candidate==null ? trackedFile?.Get(position) : null;
        }
        catch (Exception ex)
        {
            PauseVideo(); Result.Source=null;
            if (candidate!=null)
            {
                previewFile?.Dispose(); previewFile=null; viewed="";
                ReviewControls(); RefreshVariantActions();
            }
            Error(ex);
        }
        PaintInk(); CursorAtFrame();
    }
    bool PreviewBlocked => candidate!=null && (refreshing!=null || previewFile==null);

    void UpdateReviewLabel()
    {
        if (candidate is not {} v || Selected==null) return;
        int n=Selected.Variants.IndexOf(v)+1;
        CompareLabel.Text=F(previewFile==null ? "OptionNumber" :
            Inside() ? "PreviewNumber" : "BeyondOption",n);
    }

    void ReviewControls()
    {
        Play.IsEnabled=Loop.IsEnabled=LoopRange.IsEnabled=!PreviewBlocked;
        PreparingView.Visibility=Show(PreviewBlocked);
        PreparingBar.Visibility=Show(refreshing!=null);
        PreparingText.Text=T(refreshing!=null?"Composing":"PreviewFailed");
        UpdateReviewLabel();
    }

    async void UpdatePreview()
    {
        if (!Ready || disposed) return;
        refreshing?.Cancel();
        previewFile?.Dispose(); previewFile=null;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var view=candidate;
        if (view!=null) PauseVideo();
        else if (Status.Text==T("PreviewHelp") || Status.Text==T("PreviewFailed")) Say(T("Ready"));
        viewed="";
        refreshing=cts; Result.Source=null; LayoutFrame(); ReviewControls(); RefreshEnabled();
        try
        {
            var task=session.PreviewAsync(Selected,view,cts.Token);
            if (!task.IsCompleted) Say(T("Composing"));
            var path=await task;
            if (cts.IsCancellationRequested || disposed) return;
            if (path!=null) previewFile=new Overlay(path);
            if (view!=null && (previewFile==null || !previewFile.Covers(view.Edit)))
            {
                previewFile?.Dispose(); previewFile=null;
                throw new InvalidDataException("VideoRepair.PreviewFailed");
            }
            if (Status.Text==T("Composing")) Say(T(view==null?"Ready":"PreviewHelp"));
            Display(true);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) { if (!cts.IsCancellationRequested && !disposed) Error(ex); }
        finally
        {
            if (refreshing==cts && !disposed)
            {
                refreshing=null;
                ReviewControls(); RefreshEnabled();
            }
        }
    }
}
