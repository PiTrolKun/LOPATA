using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.PhotoNarrator;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace AIHub.Controls.PhotoNarrator;

internal sealed class NarratorCanvas : FrameworkElement
{
    private static readonly Brush CanvasColor = new SolidColorBrush(Color.FromRgb(32, 41, 56));
    private readonly Dictionary<NarratorLayer, (BitmapSource Image, NarratorTransform Transform)> _layers = [];
    private Point? _origin;
    private NarratorTransform? _initial;
    private Rect _viewport;
    private double _displayScale;
    private Size _canvas = new(720, 1080);
    private NarratorAnimation? _animation;
    private int _mouth, _blink;

    internal NarratorLayer? Selected { get; set; }
    internal event Action<NarratorLayer, NarratorTransform>? LayerMoved;

    internal NarratorCanvas CopyComposition()
    {
        var copy = new NarratorCanvas { _canvas = _canvas };
        foreach (var (layer, value) in _layers) copy._layers.Add(layer, value);
        return copy;
    }

    internal void Animate(NarratorAnimation? animation, NarratorMotion? motion, double? seconds)
    {
        int mouth = 0, blink = 0;
        if (motion is not null && seconds is { } time && motion.Mouth.Length > 0)
        {
            var frame = Math.Clamp((int)(time * motion.Fps), 0, motion.Mouth.Length - 1);
            mouth = motion.Mouth[frame];
            blink = motion.Eyes[frame];
        }
        if (ReferenceEquals(_animation, animation) && _mouth == mouth && _blink == blink) return;
        _animation = animation;
        _mouth = mouth;
        _blink = blink;
        InvalidateVisual();
    }

    internal void Update(NarratorLayer layer, BitmapSource? image, NarratorTransform transform)
    {
        if (image is null) _layers.Remove(layer);
        else _layers[layer] = (image, transform);
        InvalidateVisual();
    }

    internal void SetSize(int width, int height)
    {
        _canvas = new(width, height);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var host = new Rect(RenderSize);
        dc.DrawRectangle(Brushes.Transparent, null, host);
        _viewport = Fit(host, _canvas);
        _displayScale = _viewport.Width / _canvas.Width;
        dc.DrawRectangle(CanvasColor, null, _viewport);
        dc.PushClip(new RectangleGeometry(_viewport));
        foreach (var role in Enum.GetValues<NarratorLayer>())
        {
            if (!_layers.TryGetValue(role, out var layer)) continue;
            var t = layer.Transform;
            var image = layer.Image;
            var xFit = _viewport.Width / image.PixelWidth;
            var yFit = _viewport.Height / image.PixelHeight;
            var factor = (role == NarratorLayer.Background ? Math.Max(xFit, yFit) : Math.Min(xFit, yFit)) * t.Scale / 100;
            var width = image.PixelWidth * factor;
            var height = image.PixelHeight * factor;
            var x = _viewport.X + _viewport.Width / 2 + t.X * _displayScale;
            var y = _viewport.Y + _viewport.Height / 2 + t.Y * _displayScale;
            dc.PushTransform(new RotateTransform(t.Angle, x, y));
            dc.PushTransform(new ScaleTransform(t.Mirror ? -1 : 1, 1, x, y));
            var target = new Rect(x - width / 2, y - height / 2, width, height);
            if (role == NarratorLayer.Portrait && (_mouth != 0 || _blink != 0) && _animation is { } motion)
                DrawAnimated(dc, image, target, factor, motion.Patches);
            else dc.DrawImage(image, target);
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
    }

    private void DrawAnimated(DrawingContext dc, BitmapSource source, Rect target, double scale, NarratorPatch[] patches)
    {
        var boxes = patches.Select(patch => new RectangleGeometry(new Rect(
            target.X + patch.Box.X * scale, target.Y + patch.Box.Y * scale,
            patch.Box.Width * scale, patch.Box.Height * scale))).ToArray();
        Geometry uncovered = new RectangleGeometry(target);
        foreach (var box in boxes) uncovered = new CombinedGeometry(GeometryCombineMode.Exclude, uncovered, box);
        dc.PushClip(uncovered);
        dc.DrawImage(source, target);
        dc.Pop();

        for (var i = 0; i < patches.Length; i++)
        {
            Geometry visible = boxes[i];
            for (var j = i + 1; j < boxes.Length; j++)
                if (boxes[i].Rect.IntersectsWith(boxes[j].Rect))
                    visible = new CombinedGeometry(GeometryCombineMode.Exclude, visible, boxes[j]);
            dc.PushClip(visible);
            var frames = patches[i].Frames;
            dc.DrawImage(frames[Math.Min(frames.Length - 1, i == 0 ? _mouth : _blink)], boxes[i].Rect);
            dc.Pop();
        }
    }

    private static Rect Fit(Rect host, Size size)
    {
        var scale = Math.Min(host.Width / size.Width, host.Height / size.Height);
        var width = size.Width * scale;
        var height = size.Height * scale;
        return new Rect((host.Width - width) / 2, (host.Height - height) / 2, width, height);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        if (!_viewport.Contains(point)) return;
        if (Selected is { } layer && _layers.TryGetValue(layer, out var current) && CaptureMouse())
        {
            _origin = point;
            _initial = current.Transform;
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        if (_origin is not { } origin || _initial is not { } initial || Selected is not { } layer || _displayScale <= 0) return;
        var shift = e.GetPosition(this) - origin;
        LayerMoved?.Invoke(layer, initial with
        {
            X = Math.Round(initial.X + shift.X / _displayScale),
            Y = Math.Round(initial.Y + shift.Y / _displayScale)
        });
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        _origin = null;
        _initial = null;
    }
}
