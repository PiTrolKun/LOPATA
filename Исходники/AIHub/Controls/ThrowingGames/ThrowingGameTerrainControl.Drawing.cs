using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Cursor = System.Windows.Input.Cursor;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameTerrainControl
{
    private sealed class TerrainMapPreview : FrameworkElement
    {
        private static readonly Pen RoutePen = FrozenPen(Brushes.LightGoldenrodYellow, 1.6);
        private static readonly Pen ScaleOutline = FrozenPen(Brushes.Black, 4.5);
        private static readonly Pen ScalePen = FrozenPen(Brushes.Aqua, 2);
        private readonly ThrowingGameTerrainViewport _viewport = new();
        private BitmapSource? _source;
        private BitmapSource? _cropped;
        private BitmapSource? _map;
        private ThrowingGameLayout? _layout;
        private Rect _crop = new(0, 0, 1, 1);
        private Point? _referenceStart;
        private Point? _referenceEnd;
        private Point? _panLast;
        private Cursor? _beforePanCursor;

        internal TerrainMapPreview()
        {
            Focusable = true;
            ClipToBounds = true;
        }

        internal bool HasSource => _source is not null;

        internal void SetSource(BitmapSource source, ThrowingGameLayout layout)
        {
            _source = source;
            _layout = layout;
            SetCrop(new Rect(layout.ViewX, layout.ViewY, layout.ViewWidth, layout.ViewHeight));
        }

        internal void SetCrop(int[] crop, int width, int height)
        {
            if (crop.Length != 4 || width <= 0 || height <= 0) return;
            SetCrop(new Rect(crop[0] / (double)width, crop[1] / (double)height,
                crop[2] / (double)width, crop[3] / (double)height));
        }

        private void SetCrop(Rect crop)
        {
            _crop = crop;
            if (_source is { } source)
            {
                var firstX = Math.Clamp((int)Math.Floor(crop.X * source.PixelWidth), 0, source.PixelWidth - 1);
                var firstY = Math.Clamp((int)Math.Floor(crop.Y * source.PixelHeight), 0, source.PixelHeight - 1);
                var lastX = Math.Clamp((int)Math.Ceiling(crop.Right * source.PixelWidth), firstX + 1, source.PixelWidth);
                var lastY = Math.Clamp((int)Math.Ceiling(crop.Bottom * source.PixelHeight), firstY + 1, source.PixelHeight);
                _cropped = new CroppedBitmap(source, new Int32Rect(firstX, firstY, lastX - firstX, lastY - firstY));
                _cropped.Freeze();
            }
            InvalidateVisual();
        }

        internal void SetMap(BitmapSource? map)
        {
            _map = map;
            InvalidateVisual();
        }

        internal void SetReference(Point? first, Point? second)
        {
            _referenceStart = first;
            _referenceEnd = second;
            InvalidateVisual();
        }

        internal Point? ToSource(Point point)
        {
            var bounds = ImageBounds();
            if (bounds.IsEmpty || !bounds.Contains(point)) return null;
            return new(_crop.X + _crop.Width * (point.X - bounds.X) / bounds.Width,
                _crop.Y + _crop.Height * (point.Y - bounds.Y) / bounds.Height);
        }

        internal Point ToMap(Point point)
        {
            var bounds = ImageBounds();
            return new(bounds.X + bounds.Width * (point.X - _crop.X) / _crop.Width,
                bounds.Y + bounds.Height * (point.Y - _crop.Y) / _crop.Height);
        }

        private Rect ImageBounds()
        {
            return _viewport.Bounds(RenderSize, ImageSize());
        }

        private Size ImageSize() => (_map ?? _cropped) is { } bitmap ? new(bitmap.PixelWidth, bitmap.PixelHeight) : new();

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs args)
        {
            base.OnPreviewMouseWheel(args);
            if (!_viewport.ZoomAt(RenderSize, ImageSize(), args.GetPosition(this), args.Delta)) return;
            InvalidateVisual();
            args.Handled = true;
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs args)
        {
            base.OnPreviewMouseLeftButtonDown(args);
            if (!HasSource || (Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            args.Handled = true;
            if (!CaptureMouse()) return;
            _panLast = args.GetPosition(this);
            _beforePanCursor = Cursor;
            Cursor = Cursors.Hand;
        }

        protected override void OnPreviewMouseMove(MouseEventArgs args)
        {
            base.OnPreviewMouseMove(args);
            if (_panLast is not { } previous) return;
            args.Handled = true;
            if (args.LeftButton != MouseButtonState.Pressed || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            {
                ReleaseMouseCapture();
                return;
            }

            var current = args.GetPosition(this);
            _viewport.MoveBy(RenderSize, ImageSize(), current - previous);
            _panLast = current;
            InvalidateVisual();
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs args)
        {
            base.OnPreviewMouseLeftButtonUp(args);
            if (_panLast is null) return;
            args.Handled = true;
            ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs args)
        {
            base.OnLostMouseCapture(args);
            if (_panLast is null) return;
            _panLast = null;
            Cursor = _beforePanCursor;
            _beforePanCursor = null;
        }

        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var bounds = ImageBounds();
            if (bounds.IsEmpty || _cropped is null) return;
            drawing.DrawImage(_cropped, bounds);
            if (_map is not null) drawing.DrawImage(_map, bounds);

            drawing.PushClip(new RectangleGeometry(bounds));
            if (_layout is { } layout)
            {
                var start = ToMap(new(layout.ShovelX, layout.ShovelY));
                var target = ToMap(new(layout.EnemyX, layout.EnemyY));
                drawing.DrawLine(RoutePen, start, target);
                drawing.DrawEllipse(Brushes.LightGoldenrodYellow, null, start, 3.5, 3.5);
                drawing.DrawEllipse(Brushes.LightGoldenrodYellow, null, target, 3.5, 3.5);
            }

            if (_referenceStart is { } first)
            {
                var start = ToMap(first);
                drawing.DrawEllipse(Brushes.Aqua, ScaleOutline, start, 3, 3);
                if (_referenceEnd is { } second)
                {
                    var end = ToMap(second);
                    drawing.DrawLine(ScaleOutline, start, end);
                    drawing.DrawLine(ScalePen, start, end);
                    drawing.DrawEllipse(Brushes.Aqua, ScaleOutline, end, 3, 3);
                }
            }
            drawing.Pop();
        }
    }

    private sealed class TerrainProfile : FrameworkElement
    {
        private static readonly Brush Relief = Solid(0xb9, 0x76, 0x64);
        private static readonly Brush Distance = Solid(0x28, 0x9f, 0xb2);
        private static readonly Brush Contact = Solid(0xe2, 0x89, 0x55);
        private static readonly Brush Clear = Solid(0x37, 0xb5, 0x86);
        private ThrowingGameTerrainSummary? _summary;
        private bool _distance;
        private int _trial;
        private string _start = string.Empty;
        private string _target = string.Empty;
        private Func<double, bool, string>? _format;

        internal void SetData(ThrowingGameTerrainSummary? summary, bool distance, int trial, string start, string target,
            Func<double, bool, string> format)
        {
            _summary = summary;
            _distance = distance;
            _trial = trial;
            _start = start;
            _target = target;
            _format = format;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            if (_summary is not { } summary || _format is not { } format || ActualWidth < 135 || ActualHeight < 95) return;
            var profile = _distance ? summary.DistanceProfile : summary.Profile;
            var values = profile.OfType<double>().ToArray();
            if (values.Length == 0) return;

            var maximum = values.Max();
            var minimum = _distance ? values.Min() : Math.Min(0, values.Min());
            if (!_distance && summary.Outcomes.Length > 0) maximum = Math.Max(maximum, summary.Outcomes.Max(outcome => outcome.Apex));
            maximum = Math.Max(maximum, minimum + .001);
            var textBrush = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gainsboro;
            var lineBrush = TryFindResource("LineBrush") as Brush ?? Brushes.SlateGray;
            var axis = new Pen(lineBrush, 1);
            var typeface = new Typeface("Segoe UI");
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            FormattedText Label(string value) => new(value, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight, typeface, 11, textBrush, dpi);

            const int divisions = 4;
            var labels = Enumerable.Range(0, divisions + 1).Select(index => Label(format(minimum + (maximum - minimum) * index / divisions,
                summary.Metric))).ToArray();
            var left = labels.Max(label => label.Width) + 13;
            var right = ActualWidth - 12;
            if (right <= left + 12) return;
            const double top = 14;
            var bottom = ActualHeight - 27;
            Point Position(double fraction, double height) => new(left + (right - left) * fraction,
                bottom - (bottom - top) * (height - minimum) / (maximum - minimum));

            for (var index = 0; index <= divisions; index++)
            {
                var y = bottom - (bottom - top) * index / divisions;
                drawing.DrawLine(axis, new(left, y), new(right, y));
                drawing.DrawText(labels[index], new(6, y - labels[index].Height / 2));
            }

            DrawProfile(drawing, profile, Position);
            if (!_distance && _trial < summary.Outcomes.Length && summary.ProbeRadius is { } radius)
            {
                var outcome = summary.Outcomes[_trial];
                var limit = outcome.FirstContact ?? 1;
                Point ArcPoint(double fraction) => Position(fraction, radius + (outcome.Apex - radius) * 4 * fraction * (1 - fraction));
                var points = Enumerable.Range(0, 81).Select(i => ArcPoint(i / 80d * limit)).ToArray();
                var color = outcome.Contact ? Contact : Clear;
                DrawPath(drawing, points, FrozenPen(color, 2));
                drawing.DrawEllipse(color, null, points[^1], 3.5, 3.5);
            }

            if (summary.Outcomes.Length > 0)
            {
                var target = Label(summary.Length is { } length ? _target + " · " + format(length, summary.Metric) : _target);
                drawing.DrawText(Label(_start), new(left, bottom + 6));
                drawing.DrawText(target, new(Math.Max(left, right - target.Width), bottom + 6));
            }
        }

        private void DrawProfile(DrawingContext drawing, double?[] profile, Func<double, double, Point> position)
        {
            var brush = _distance ? Distance : Relief;
            var pen = FrozenPen(brush, 1.75);
            var segment = new List<Point>();
            for (var index = 0; index < profile.Length; index++)
            {
                if (profile[index] is { } value) segment.Add(position(index / (double)Math.Max(1, profile.Length - 1), value));
                else if (segment.Count > 0)
                {
                    DrawPath(drawing, segment, pen);
                    segment.Clear();
                }
            }
            DrawPath(drawing, segment, pen);
        }

        private static void DrawPath(DrawingContext drawing, IReadOnlyList<Point> points, Pen pen)
        {
            if (points.Count == 0) return;
            if (points.Count == 1)
            {
                drawing.DrawEllipse(pen.Brush, null, points[0], pen.Thickness / 2, pen.Thickness / 2);
                return;
            }
            var path = new StreamGeometry();
            using (var context = path.Open())
            {
                context.BeginFigure(points[0], isFilled: false, isClosed: false);
                for (var index = 1; index < points.Count; index++) context.LineTo(points[index], isStroked: true, isSmoothJoin: true);
            }
            path.Freeze();
            drawing.DrawGeometry(null, pen, path);
        }
    }

    private static Brush Solid(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }
}
