using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using W = System.Windows.Controls;
using M = System.Windows.Media;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private Action<LightSpan[], bool>? _materialListen;

    private void LightListen(double start, double end)
    {
        if (start >= 0 && end > start && double.IsFinite(end))
            _materialListen?.Invoke([new LightSpan { Start = start, End = end }], true);
    }

    // The standard song decoder supports the workshop's Opus and FLAC files.
    // Only open it on demand, even if the user marks many lines without listening.
    private UIElement MaterialPlayer(Action<LightSpan>? select = null, LightSpan? scene = null)
    {
        EnsureMaterialOwner();
        var owner = Mat;
        MusicAudioPlayer? media = null;
        var ruler = new W.Canvas { Height = select == null ? 52 : 71, Margin = new(7), ClipToBounds = true, Background = M.Brushes.Transparent };
        AutomationProperties.SetName(ruler, MT("Timeline"));
        var position = new System.Windows.Shapes.Rectangle { Height = 52, Width = 2, Fill = M.Brushes.DeepSkyBlue };
        var counter = LightText(MaterialTime(scene?.Start ?? 0), 14);
        var repeat = new W.CheckBox { Content = LightText(MT("Repeat"), 14), Margin = new(4), VerticalAlignment = VerticalAlignment.Center };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        LightSpan[] queue = scene == null ? [] : [scene];
        int index = 0;
        bool playing = false, opened = false;
        double cursor = scene?.Start ?? 0;
        var play = MB("Listen", () => { }, true);
        string PlayLabel() => scene == null ? MT("Listen") : _l("LightPro.Listen");
        if (scene != null)
        {
            ((W.TextBlock)play.Content).Text = PlayLabel();
            AutomationProperties.SetName(play,PlayLabel());
            AutomationProperties.SetAutomationId(play,"SongClip.LightPro.Listen");
        }
        string? path = null;
        void Draw()
        {
            var width = ruler.ActualWidth;
            if (!(owner.Duration > 0) || width < 1) return;
            ruler.Children.Clear();
            if (_materialWave is { } wave)
            {
                var bars = new M.StreamGeometry();
                using (var ctx = bars.Open())
                    for (int i = 0; i < width; i += 4)
                    {
                        var amplitude = Math.Max(1, wave.Peak(i * owner.Duration / width, (i + 4) * owner.Duration / width) * 23);
                        ctx.BeginFigure(new(i, 26 - amplitude), false, false);
                        ctx.LineTo(new(i, 26 + amplitude), true, false);
                    }
                bars.Freeze();
                ruler.Children.Add(new System.Windows.Shapes.Path { Data = bars, StrokeThickness = 2, Stroke = M.Brushes.SteelBlue });
            }
            else ruler.Children.Add(new System.Windows.Shapes.Rectangle { Fill = M.Brushes.SlateGray, Height = 2, Width = width, Margin = new(0, 25, 0, 0) });
            if (select != null)
                foreach (var span in owner.Spans)
                {
                    var w = (span.End - span.Start) / owner.Duration * width;
                    var left = span.Start / owner.Duration * width;
                    var label = VoiceLabel(span);
                    var bar = new System.Windows.Shapes.Rectangle { Width = Math.Max(1, w - 1), Height = 16,
                        Fill = span.Confirmed ? M.Brushes.Teal : M.Brushes.DarkOrange, Opacity = .8, ToolTip = label };
                    W.Canvas.SetTop(bar, 54); W.Canvas.SetLeft(bar, left); ruler.Children.Add(bar);
                    if (w >= 28)
                    {
                        var text = new W.TextBlock { Text = label, FontSize = 11, Foreground = M.Brushes.White,
                            TextTrimming = TextTrimming.CharacterEllipsis, Width = w - 2, ToolTip = label };
                        W.Canvas.SetTop(text, 54); W.Canvas.SetLeft(text, left + 2); ruler.Children.Add(text);
                    }
                }
            foreach (var range in queue)
            {
                var marker = new System.Windows.Shapes.Rectangle { Width = (range.End - range.Start) * width / owner.Duration,
                    Height = 52, Fill = M.Brushes.DodgerBlue, Opacity = .35, IsHitTestVisible = false };
                W.Canvas.SetLeft(marker, width * range.Start / owner.Duration);
                ruler.Children.Add(marker);
            }
            W.Canvas.SetLeft(position,cursor * width / owner.Duration);
            ruler.Children.Add(position);
        }
        void Pause()
        {
            playing = false;
            timer.Stop();
            if (opened) media?.Pause();
            ((W.TextBlock)play.Content).Text = PlayLabel();
            AutomationProperties.SetName(play,PlayLabel());
        }
        void Seek(double at)
        {
            cursor = at;
            if (opened) media?.Seek(TimeSpan.FromSeconds(at));
            counter.Text = MaterialTime(at);
            if (owner.Duration > 0) W.Canvas.SetLeft(position, at * ruler.ActualWidth / owner.Duration);
        }
        void Play()
        {
            playing = true;
            if (media == null)
            {
                if (path == null) { Pause(); LightNotice(MT("PlayFailed")); return; }
                media = new MusicAudioPlayer();
                media.Failed += _ =>
                {
                    opened = false;
                    Pause();
                    media?.Dispose();
                    media = null;
                    LightNotice(MT("PlayFailed"));
                };
                media.Changed += () =>
                {
                    if (media?.IsReady != true) return;
                    if (!opened)
                    {
                        opened = true;
                        if (owner.Duration <= 0) owner.Duration = media.Duration.TotalSeconds;
                        Seek(cursor);
                        if (playing) Play();
                        Draw();
                    }
                    else if (playing && !media.IsPlaying) Advance();
                };
                media.Open(path);
                return;
            }
            if (!opened) return;
            if (!media.IsPlaying) media.Toggle();
            timer.Start();
            ((W.TextBlock)play.Content).Text = MT("Pause");
            AutomationProperties.SetName(play,MT("Pause"));
        }
        void Advance()
        {
            if (!playing) return;
            if (index + 1 >= queue.Length)
            {
                index = 0;
                if (repeat.IsChecked != true) Pause();
            }
            else index++;
            Seek(queue.Length == 0 ? 0 : queue[index].Start);
            if (playing) Play();
        }
        void Listen(LightSpan[] ranges, bool start)
        {
            Pause();
            queue = ranges.OrderBy(x => x.Start).ToArray();
            index = 0;
            Seek(queue.Length == 0 ? 0 : queue[0].Start);
            Draw();
            if (start) Play();
        }
        _materialListen = Listen;
        play.Click += (_, _) => { if (playing) Pause(); else Play(); };
        timer.Tick += (_, _) =>
        {
            var at = media?.Position.TotalSeconds ?? 0;
            if (queue.Length > 0 && at >= queue[index].End) { Advance(); return; }
            counter.Text = MaterialTime(at);
            if (owner.Duration > 0) W.Canvas.SetLeft(position, at * ruler.ActualWidth / owner.Duration);
        };
        double start = 0;
        double At(System.Windows.Input.MouseEventArgs e) =>
            Math.Clamp(e.GetPosition(ruler).X / Math.Max(1, ruler.ActualWidth), 0, 1) * owner.Duration;
        ruler.MouseLeftButtonDown += (_, e) => { start = At(e); ruler.CaptureMouse(); };
        ruler.MouseLeftButtonUp += (_, e) =>
        {
            if (!ruler.IsMouseCaptured) return;
            ruler.ReleaseMouseCapture();
            var end = At(e);
            if (select != null && Math.Abs(end - start) >= .05)
                select(new LightSpan { Start = Math.Min(start, end), End = Math.Max(start, end) });
            else
            {
                if (scene == null) queue = [];
                index = 0;
                Seek(scene == null ? end : Math.Clamp(end,scene.Start,scene.End));
                Draw();
            }
        };
        ruler.SizeChanged += (_, _) => Draw();
        ruler.Loaded += async (_, _) =>
        {
            try
            {
                path = SongFile;
                await ReadLightAudioAsync();
                if (owner != _project.LightPro?.Materials || !ruler.IsLoaded) return;
                if (_materialWave == null)
                {
                    var wave = await (_materialWaveRead ??= VideoWaveform.ReadAsync(path, _materialStream, owner.Duration, ApplicationBackgroundOperations.ExitToken));
                    if (_project.LightPro?.Materials != owner) return;
                    _materialWave = wave;
                    if (owner.Duration <= 0) owner.Duration = wave.Count * wave.BinSeconds;
                }
                Draw();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                OwnedProcessRegistry.Log("lightpro_wave_unavailable", "SongClip", detail: e.GetType().Name);
                if (path == null) LightNotice(MT("PlayFailed"));
            }
        };
        ruler.Unloaded += (_, _) =>
        {
            Pause(); opened = false; media?.Dispose(); media = null;
            if (_materialListen == Listen) _materialListen = null;
        };
        return MS(MG((0, play), (1, ruler)), MW(counter, repeat));
    }
}
