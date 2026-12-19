using AIHub.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace AIHub.Controls;

public sealed partial class SoundWave : FrameworkElement
{
    const int Rate = SoundWorkshopAudio.Rate;
    SoundTake? _take;
    int _left, _right, _cursor, _anchor, _offset;
    Point _down;
    bool _looping, _drag;
    DrawingGroup? _cache;
    SoundPlan _plan = SoundPlan.Empty;
    SoundTool _tool = SoundTool.All[0];
    internal (int Start,int End)? Range, Loop;
    internal Action<int>? Seek;
    internal Action<bool>? Changed;
    internal Func<string,string> Translate = x => x;

    int First => _take?.Start(_offset) ?? 0;
    int Last => _take?.End(_offset) ?? Rate;
    double X(int f) => (f-_left)*ActualWidth/Math.Max(1,_right-_left);
    int Frame(double x) => _left + (int)(Math.Clamp(x/Math.Max(1,ActualWidth),0,1)*(_right-_left));
    internal static string Time(int f) => (f < 0 ? "−" : "") + TimeSpan.FromSeconds(Math.Abs((double)f)/Rate).ToString(@"mm\:ss\.f");
    internal static Brush Tint(SoundTool tool) => (Brush)new System.Windows.Media.BrushConverter().ConvertFromString(tool.Color)!;

    internal void Update(SoundTake? take, SoundPlan plan, SoundTool tool)
    {
        bool fit = take != _take || _offset != plan.Offset;
        bool redraw = fit || _tool != tool || _plan.VoicePlan != plan.VoicePlan;
        if (fit || _plan != plan) CancelFade();
        _take = take; _plan = plan; _tool = tool; _offset = plan.Offset;
        if (fit) Fit();
        else if (redraw) Redraw();
        else { _fadeOverlay = null; InvalidateVisual(); }
    }
    void Redraw() { _cache = _fadeOverlay = null; InvalidateVisual(); }
    void Fit() { _left = First; _right = Last; Redraw(); }
    internal void Position(int frame)
    {
        if (_cursor == frame) return;
        _cursor = frame; InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); Redraw(); }

    void Label(DrawingContext dc, string label, double x, double y, Brush brush)
    {
        var text = new FormattedText(label,CultureInfo.CurrentCulture,System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI"),12,brush,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text,new Point(Math.Clamp(x,0,Math.Max(0,ActualWidth-text.Width)),y));
    }

    DrawingGroup DrawWave()
    {
        var result = new DrawingGroup();
        using var dc = result.Open();
        var w = ActualWidth; var h = ActualHeight;
        dc.DrawRoundedRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(10,21,39)),null,new Rect(0,0,w,h),8,8);
        if (_take == null || w < 1) return result;
        dc.PushClip(new RectangleGeometry(new Rect(0,0,w,h)));
        for (int i=0, n=Math.Max(1,(int)(w/96)); i<=n; i++)
        {
            double x = w*i/n;
            Label(dc,Time(Frame(x)),x-18,1,Brushes.LightSteelBlue);
            dc.DrawLine(new Pen(Brushes.SlateGray,1),new Point(x,18),new Point(x,22));
        }
        void Peaks(float[] data, int shift, double center, double height, Brush brush)
        {
            var pen = new Pen(brush,1.35);
            for (int x=0; x<w; x+=2)
            {
                int a = Math.Max(0, Frame(x)-shift), b = Math.Min(data.Length/2,Frame(x+2)-shift);
                if (b<=a) continue;
                float high = 0;
                for (int i=2*a;i<2*b;i+=Math.Max(1,(b-a)/256)) high = Math.Max(high, Math.Abs(data[i]));
                double half = Math.Max(.7,Math.Sqrt(Math.Min(1,high))*height);
                dc.DrawLine(pen,new Point(x,center-half),new Point(x,center+half));
            }
        }
        var span = h-(FadeBus == null ? 52 : 35);
        bool pair = _take.Music.Length>0;
        if (FadeBus != null) dc.PushOpacity(FadeBus == SoundBus.Music ? .22 : .64);
        Peaks(_take.Voice,0,24+span*(pair?.32:.5),span*(pair?.31:.49),Brushes.DodgerBlue);
        if (FadeBus != null) { dc.Pop(); dc.PushOpacity(FadeBus == SoundBus.Voice ? .22 : .64); }
        if (pair) Peaks(_take.Music,_offset,24+span*.82,span*.16,Brushes.MediumPurple);
        if (FadeBus != null) dc.Pop();
        if (FadeBus != null || _right <= 0 || _left >= _take.Voice.Length/2)
        {
            dc.Pop();
            return result;
        }
        var tint = Tint(_tool);
        if (_plan.Global.FirstOrDefault(e=>e.Id==_tool.Id) is { } global)
        {
            dc.PushOpacity(global.Enabled ? .7 : .22);
            dc.DrawRectangle(tint,null,new Rect(X(0),h-4,X(_take.Voice.Length/2)-X(0),3)); dc.Pop();
        }
        foreach (var (a,b,chain) in _plan.Sections(Math.Max(0,_left),Math.Min(_take.Voice.Length/2,_right)))
        {
            var effect = chain.FirstOrDefault(e=>e.Id==_tool.Id);
            if (effect == null) continue;
            bool local = _plan.Regions.Any(r => r.Contains(a) &&
                (r.Full || r.States?.ContainsKey(_tool.Id)==true || r.Effects.Any(e=>e.Id==_tool.Id)));
            dc.PushOpacity(effect.Enabled ? 1 : .45);
            if (local) dc.DrawRectangle(tint,null,new Rect(X(a),h-9,X(b)-X(a),4));
            if (X(b)-X(a)>52) Label(dc,(effect.Enabled?"":"⊘ ")+_tool.Format(effect.Value),X(a)+4,h-27,tint);
            dc.Pop();
        }
        dc.Pop(); return result;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        dc.DrawDrawing(_cache ??= DrawWave());
        double h = ActualHeight;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        if (Range is { } s)
        {
            dc.PushOpacity(.16);
            dc.DrawRectangle(Brushes.Cyan,null,new Rect(X(s.Start),22,X(s.End)-X(s.Start),h-22));
            dc.Pop();
            foreach(var x in new[] { X(s.Start), X(s.End) })
            {
                dc.DrawLine(new Pen(Brushes.Turquoise,2),new Point(x,21),new Point(x,h));
                dc.DrawRoundedRectangle(Brushes.Turquoise,null,new Rect(x-5,h/2-9,10,20),4,4);
                dc.DrawLine(new Pen(Brushes.Teal,2),new Point(x,h/2-4),new Point(x,h/2+6));
            }
        }
        if (Loop is { } loop)
        {
            double a = X(loop.Start), b = X(loop.End);
            dc.DrawRectangle(Brushes.Gold,null,new Rect(a,19,b-a,3));
            foreach (var x in new[] { a,b }) dc.DrawRectangle(Brushes.Gold,null,new Rect(x-2,16,4,12));
        }
        dc.DrawLine(new Pen(Brushes.White,1.6),new Point(X(_cursor),20),new Point(X(_cursor),h));
        if (FadeBus is { } bus && _take != null && Last > First && h > FadeTop + 10)
        {
            dc.DrawDrawing(_fadeOverlay ??= DrawFade(bus));
            if (_draft == null)
                dc.DrawEllipse(Brushes.White,new Pen(Brushes.Black,1),
                    new Point(X(_cursor),FadeY(_plan.Levels.FadeAt(bus,_cursor))),4,4);
        }
        dc.Pop();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_take == null) return;
        if (_draft != null) { e.Handled = true; return; }
        var x = e.GetPosition(this).X;
        int span = Math.Clamp((int)((_right-_left)*(e.Delta>0?.67:1.5)),Math.Min(Rate/12,Last-First),Last-First);
        _left = Math.Clamp(Frame(x)-(int)(x*span/ActualWidth),First,Last-span);
        _right = _left+span; Redraw(); e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_take == null) return;
        _seekTimer.Stop();
        _down = e.GetPosition(this); _anchor = Frame(_down.X);
        _looping = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (FadeBus != null && _down.Y >= 22 && !_looping && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (Last > First && CaptureMouse()) BeginFade(_down);
            e.Handled = true;
            return;
        }
        if (e.ClickCount == 2) { Fit(); return; }
        _drag = false;
        if ((_looping ? Loop : Range) is { } bounds)
        {
            if (Math.Abs(X(bounds.Start)-_down.X)<7) { _anchor = bounds.End; _drag = true; }
            else if (Math.Abs(X(bounds.End)-_down.X)<7) { _anchor = bounds.Start; _drag = true; }
        }
        CaptureMouse(); e.Handled = true;
    }

    readonly System.Windows.Threading.DispatcherTimer _seekTimer = new();
    public SoundWave()
    {
        _seekTimer.Interval = TimeSpan.FromMilliseconds(SystemInformation.DoubleClickTime);
        _seekTimer.Tick += (_,_) => { _seekTimer.Stop(); Seek?.Invoke(_anchor); };
        Unloaded += (_,_) => { _seekTimer.Stop(); CancelFade(); };
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_take == null) return;
        var position = e.GetPosition(this);
        if (_draft != null) { MoveFade(position); e.Handled = true; return; }
        double x = position.X;
        int f = Frame(x);
        if (!IsMouseCaptured)
        {
            if (FadeBus is { } bus)
            {
                ToolTip = Time(f) + " · " + Translate(bus.ToString()) + " " +
                    _plan.Levels.FadeAt(bus,f).ToString("0.###") + " %\n" + Translate("FadeHelp");
                return;
            }
            var effect = _plan.At(f).FirstOrDefault(t=>t.Id==_tool.Id);
            ToolTip = Time(f) + (effect == null ? "" : " · "+Translate(_tool.Id)+" "+_tool.Format(effect.Value)+(effect.Enabled?"":" ⊘"))+"\n"+Translate("WaveHelp");
            return;
        }
        if (!_drag && Math.Abs(x-_down.X)<3) return;
        _drag = true;
        SelectRange(_anchor, f, _looping);
    }

    void SelectRange(int anchor, int frame, bool looping)
    {
        int a = Math.Max(First, Math.Min(anchor, frame)), b = Math.Min(Last, Math.Max(anchor, frame));
        if (b <= a) return;
        if (looping) Loop = (a,b);
        else Range = (a,b);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        if (_draft != null) { EndFade(e.GetPosition(this)); e.Handled = true; return; }
        ReleaseMouseCapture();
        if (_drag) Changed?.Invoke(_looping);
        else { _seekTimer.Stop(); _seekTimer.Start(); }
    }
}
