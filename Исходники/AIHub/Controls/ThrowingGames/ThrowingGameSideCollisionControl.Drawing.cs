using System.Buffers;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideCollisionControl
{
    private static readonly Color[] Palette =
    [
        Color.FromRgb(235, 87, 129), Color.FromRgb(50, 213, 144), Color.FromRgb(80, 149, 248),
        Color.FromRgb(86, 227, 233), Color.FromRgb(255, 171, 62)
    ];

    private sealed class MaskCanvas : FrameworkElement
    {
        private static readonly Pen BrushOuter = CreatePen(Brushes.Black, 3);
        private static readonly Pen BrushInner = CreatePen(Brushes.WhiteSmoke, 1);
        private readonly BitmapSource _image;
        private readonly ThrowingGameTerrainViewport _viewport = new();
        private readonly Size _imageSize;
        private PlaneMask[] _masks = [];
        private PlaneMask[]? _suggestion;
        private Plane _plane = Plane.Middle;
        private int _diameter = 24;
        private bool _eraser;
        private Point? _pointer;
        private Point? _lastPan;
        private BrushStroke? _stroke;

        private readonly record struct BrushStroke(Plane Plane, int Diameter, bool Erase, Point Last);

        internal MaskCanvas(BitmapSource image)
        {
            _image = image;
            _imageSize = new Size(image.PixelWidth, image.PixelHeight);
            Focusable = true;
            ClipToBounds = true;
            Cursor = Cursors.Cross;
        }

        internal event Action? MaskChanged;

        internal void SetMasks(ThrowingGameSideCollisionData data)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            _masks = MakeMasks(data);
            InvalidateVisual();
        }

        internal void ShowSuggestion(ThrowingGameSideCollisionData? data)
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            _suggestion = data is null ? null : MakeMasks(data);
            InvalidateVisual();
        }

        private static PlaneMask[] MakeMasks(ThrowingGameSideCollisionData data) =>
        [
            new(data.Width, data.Height, data.Foreground, Palette[(int)Plane.Foreground]),
            new(data.Width, data.Height, data.Middle, Palette[(int)Plane.Middle]),
            new(data.Width, data.Height, data.Background, Palette[(int)Plane.Background]),
            new(data.Width, data.Height, data.FloorOverrides, Palette[(int)Plane.Floor]),
            new(data.Width, data.Height, data.ObstacleOverrides, Palette[(int)Plane.Obstacle])
        ];

        internal ThrowingGameSideCollisionData GetMasks(ThrowingGameSideCollisionSettings settings) =>
            new(_masks[0].Width, _masks[0].Height, _masks[0].CopyMask(), _masks[1].CopyMask(), _masks[2].CopyMask(), settings,
                _masks[(int)Plane.Floor].CopyMarkedMask(), _masks[(int)Plane.Obstacle].CopyMarkedMask());

        internal void SetTool(Plane plane, int diameter, bool eraser)
        {
            _plane = plane;
            _diameter = diameter;
            _eraser = eraser;
            InvalidateVisual();
        }

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs args)
        {
            base.OnPreviewMouseWheel(args);
            if (_stroke is not null)
            {
                args.Handled = true;
                return;
            }

            var position = args.GetPosition(this);
            if (!_viewport.ZoomAt(RenderSize, _imageSize, position, args.Delta)) return;
            _pointer = position;
            InvalidateVisual();
            args.Handled = true;
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs args)
        {
            base.OnPreviewMouseLeftButtonDown(args);
            var position = args.GetPosition(this);
            if (!ImageBounds().Contains(position)) return;
            args.Handled = true;
            _pointer = position;
            Focus();
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if (CaptureMouse())
                {
                    _lastPan = position;
                    Cursor = Cursors.Hand;
                    InvalidateVisual();
                }
                return;
            }

            if (_suggestion is not null) return;
            var cell = CellAt(position);
            var stroke = new BrushStroke(_plane, _diameter, _eraser, cell);
            if (CaptureMouse()) _stroke = stroke;
            Paint(stroke, cell);
            InvalidateVisual();
        }

        protected override void OnPreviewMouseMove(MouseEventArgs args)
        {
            base.OnPreviewMouseMove(args);
            var position = args.GetPosition(this);
            _pointer = position;
            if (_lastPan is { } previous)
            {
                args.Handled = true;
                if (args.LeftButton == MouseButtonState.Pressed && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    _viewport.MoveBy(RenderSize, _imageSize, position - previous);
                    _lastPan = position;
                }
                else ReleaseMouseCapture();
            }
            else if (_stroke is { } stroke)
            {
                args.Handled = true;
                if (args.LeftButton == MouseButtonState.Pressed)
                {
                    var cell = CellAt(position);
                    Paint(stroke, cell);
                    _stroke = stroke with { Last = cell };
                }
                else ReleaseMouseCapture();
            }
            InvalidateVisual();
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs args)
        {
            base.OnPreviewMouseLeftButtonUp(args);
            if (_stroke is null && _lastPan is null) return;
            if (_stroke is { } stroke) Paint(stroke, CellAt(args.GetPosition(this)));
            ReleaseMouseCapture();
            args.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs args)
        {
            base.OnLostMouseCapture(args);
            _stroke = null;
            _lastPan = null;
            Cursor = Cursors.Cross;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs args)
        {
            base.OnMouseLeave(args);
            _pointer = null;
            InvalidateVisual();
        }

        private Rect ImageBounds() => _viewport.Bounds(RenderSize, _imageSize);

        private Point CellAt(Point position)
        {
            var bounds = ImageBounds();
            if (bounds.IsEmpty) return new Point(0, 0);
            var mask = _masks[0];
            var x = (position.X - bounds.X) * mask.Width / bounds.Width;
            var y = (position.Y - bounds.Y) * mask.Height / bounds.Height;
            return new(Math.Clamp(Math.Floor(x), 0, mask.Width - 1), Math.Clamp(Math.Floor(y), 0, mask.Height - 1));
        }

        private void Paint(BrushStroke stroke, Point cell)
        {
            var changed = Apply(stroke.Plane, stroke.Erase);
            if (stroke.Plane is Plane.Floor or Plane.Obstacle && !stroke.Erase)
            {
                changed |= Apply(Plane.Middle, false);
                changed |= Apply(Plane.Foreground, true);
                changed |= Apply(Plane.Background, true);
                changed |= Apply(stroke.Plane == Plane.Floor ? Plane.Obstacle : Plane.Floor, true);
            }
            else if (stroke.Plane == Plane.Middle && stroke.Erase)
            {
                changed |= Apply(Plane.Floor, true);
                changed |= Apply(Plane.Obstacle, true);
            }
            if (changed) MaskChanged?.Invoke();

            bool Apply(Plane plane, bool erase) =>
                _masks[(int)plane].Stroke(stroke.Last, cell, stroke.Diameter, erase);
        }

        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var bounds = ImageBounds();
            if (bounds.IsEmpty) return;
            drawing.DrawImage(_image, bounds);
            var layers = _suggestion ?? _masks;
            for (var index = (int)Plane.Background; index >= 0; index--)
                drawing.DrawImage(layers[index].Preview, bounds);
            drawing.DrawImage(layers[(int)Plane.Floor].Preview, bounds);
            drawing.DrawImage(layers[(int)Plane.Obstacle].Preview, bounds);
            if (_suggestion is not null || _lastPan is not null || _pointer is not { } pointer || !bounds.Contains(pointer)) return;

            var mask = _masks[0];
            var radiusX = _diameter * bounds.Width / mask.Width / 2;
            var radiusY = _diameter * bounds.Height / mask.Height / 2;
            drawing.PushClip(new RectangleGeometry(bounds));
            drawing.DrawEllipse(null, BrushOuter, pointer, radiusX, radiusY);
            drawing.DrawEllipse(null, BrushInner, pointer, radiusX, radiusY);
            drawing.Pop();
        }

        private static Pen CreatePen(System.Windows.Media.Brush brush, double thickness)
        {
            var pen = new Pen(brush, thickness);
            pen.Freeze();
            return pen;
        }
    }

    private sealed class PlaneMask
    {
        private readonly byte[] _bits;
        private readonly int _pixel;

        internal PlaneMask(int width, int height, byte[]? bits, Color color)
        {
            Width = width;
            Height = height;
            _bits = bits is null ? new byte[width * height] : (byte[])bits.Clone();
            _pixel = 119 << 24 | color.R << 16 | color.G << 8 | color.B;
            Preview = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            if (_bits.Contains((byte)1)) RenderRegion(new Int32Rect(0, 0, width, height));
        }

        internal int Width { get; }
        internal int Height { get; }
        internal WriteableBitmap Preview { get; }

        internal byte[] CopyMask() => (byte[])_bits.Clone();
        internal byte[]? CopyMarkedMask() => _bits.Contains((byte)1) ? CopyMask() : null;

        internal bool Stroke(Point start, Point end, int diameter, bool erase)
        {
            var changed = ThrowingGameSideCollisionRaster.Stroke(_bits, Width, Height, start, end, diameter, erase);
            if (changed.IsEmpty) return false;
            RenderRegion(changed);
            return true;
        }

        private void RenderRegion(Int32Rect area)
        {
            var pixels = ArrayPool<int>.Shared.Rent(area.Width * area.Height);
            try
            {
                var destination = 0;
                for (var y = area.Y; y < area.Y + area.Height; y++)
                {
                    var source = y * Width + area.X;
                    for (var x = 0; x < area.Width; x++) pixels[destination++] = _bits[source + x] == 1 ? _pixel : 0;
                }
                Preview.WritePixels(area, pixels, area.Width * sizeof(int), 0);
            }
            finally { ArrayPool<int>.Shared.Return(pixels); }
        }
    }
}
