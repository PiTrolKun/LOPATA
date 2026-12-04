using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services.Collages;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.Collages;

internal sealed class CollageSurface : FrameworkElement
{
    private const double MarginWidth = 28, HandleSize = 9;
    private readonly CollageDocument _document;
    private Drag? _drag;
    internal CollageElement? Selected { get; private set; }
    internal event Action? SelectionChanged;
    internal event Action? DeleteRequested;
    internal event Action? EditTextRequested;

    internal CollageSurface(CollageDocument document)
    {
        _document = document;
        Focusable = true;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        AutomationProperties.SetAutomationId(this, "Collage.Canvas");
    }

    internal void Select(CollageElement? item)
    {
        Selected = item;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    protected override void OnRender(DrawingContext context)
    {
        var viewport = new Rect(RenderSize);
        context.DrawRectangle(TryFindResource("PanelBrush") as Brush ?? Brushes.DimGray, null, viewport);
        if (viewport.Width <= MarginWidth * 2 || viewport.Height <= MarginWidth * 2) return;
        var view = _drag?.View ?? FitView();
        context.PushTransform(new MatrixTransform(view));
        CollageDrawing.Draw(context, _document);
        context.Pop();

        var board = MatrixTransformBounds(view, _document.Bounds);
        var line = TryFindResource("LineBrush") as Brush ?? Brushes.Gray;
        var accent = TryFindResource("AccentBrush") as Brush ?? Brushes.RoyalBlue;
        context.DrawRectangle(null, new Pen(line, 1), board);
        if (_document.CardMode) return;
        foreach (var (_, point) in Edges(board)) DrawHandle(context, point, line);
        if (Selected is not { } item) return;
        var transform = item.Transform(includeReflection: false);
        transform.Append(view);
        context.PushTransform(new MatrixTransform(transform));
        context.DrawRectangle(null, new Pen(accent, 1 / view.M11), item.Bounds);
        context.Pop();
        DrawHandle(context, transform.Transform(item.Bounds.BottomRight), accent);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_document.CardMode) return;
        Focus();
        var position = e.GetPosition(this);
        var view = FitView();
        var world = World(view, position);
        var edge = EdgeAt(view, position);
        if (edge is { } handle)
            _drag = new(view, world, _document.Bounds, handle, null, false);
        else if (OnElementHandle(view, position) && Selected is { } selected)
            _drag = new(view, world, selected.Bounds, null, selected, true);
        else
        {
            if (!_document.Bounds.Contains(world)) { Select(null); return; }
            var picked = _document.Elements.LastOrDefault(item => item.Contains(world));
            Select(picked);
            if (picked is null) return;
            if (e.ClickCount == 2 && picked.Image is null) { EditTextRequested?.Invoke(); return; }
            _drag = new(view, world, picked.Bounds, null, picked, false);
        }
        if (!CaptureMouse()) _drag = null;
        e.Handled = true;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        if (_document.CardMode) { Cursor = Cursors.Arrow; return; }
        var position = e.GetPosition(this);
        if (_drag is not { } drag)
        {
            var view = FitView();
            Cursor = EdgeAt(view, position) switch
            {
                CollageEdge.Left or CollageEdge.Right => Cursors.SizeWE,
                CollageEdge.Top or CollageEdge.Bottom => Cursors.SizeNS,
                _ => OnElementHandle(view, position) ? Cursors.SizeNWSE : Cursors.Arrow
            };
            return;
        }
        var world = World(drag.View, position);
        var delta = world - drag.Start;
        if (drag.Edge is { } edge)
            _document.Resize(drag.Original, edge, edge is CollageEdge.Left or CollageEdge.Right ? delta.X : delta.Y);
        else if (drag.Element is { } element)
            element.Bounds = drag.Scale ? ScaleElement(drag.Original, element.Angle, delta) : Rect.Offset(drag.Original, delta);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        _drag = null;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (_document.CardMode || Selected is null) return;
        if (e.Key == Key.Delete) DeleteRequested?.Invoke();
        else if (e.Key == Key.Enter && Selected.Image is null) EditTextRequested?.Invoke();
        else return;
        e.Handled = true;
    }

    private Matrix FitView()
    {
        var board = _document.Bounds;
        var scale = Math.Max(.001, Math.Min((ActualWidth - MarginWidth * 2) / board.Width, (ActualHeight - MarginWidth * 2) / board.Height));
        return new Matrix(scale, 0, 0, scale, (ActualWidth - board.Width * scale) / 2 - board.Left * scale,
            (ActualHeight - board.Height * scale) / 2 - board.Top * scale);
    }

    private CollageEdge? EdgeAt(Matrix view, Point point)
    {
        foreach (var (edge, center) in Edges(MatrixTransformBounds(view, _document.Bounds)))
            if ((point - center).Length <= HandleSize + 1) return edge;
        return null;
    }

    private bool OnElementHandle(Matrix view, Point position) => Selected is { } item &&
        (position - view.Transform(item.Transform(includeReflection: false).Transform(item.Bounds.BottomRight))).Length <= HandleSize + 1;

    private static Point World(Matrix view, Point screen)
    {
        view.Invert();
        return view.Transform(screen);
    }

    private static Rect MatrixTransformBounds(Matrix view, Rect rectangle) => new(view.Transform(rectangle.TopLeft), view.Transform(rectangle.BottomRight));

    private static (CollageEdge, Point)[] Edges(Rect board) =>
    [
        (CollageEdge.Left, new(board.Left, board.Top + board.Height / 2)),
        (CollageEdge.Top, new(board.Left + board.Width / 2, board.Top)),
        (CollageEdge.Right, new(board.Right, board.Top + board.Height / 2)),
        (CollageEdge.Bottom, new(board.Left + board.Width / 2, board.Bottom))
    ];

    private static void DrawHandle(DrawingContext context, Point point, Brush brush) =>
        context.DrawRectangle(brush, null, new Rect(point.X - HandleSize / 2, point.Y - HandleSize / 2, HandleSize, HandleSize));

    private static Rect ScaleElement(Rect original, double angle, Vector delta)
    {
        var reverse = Matrix.Identity;
        reverse.Rotate(-angle);
        var local = reverse.Transform(delta);
        var diagonal = new Vector(original.Width, original.Height);
        var factor = Math.Clamp(1 + Vector.Multiply(local, diagonal) / diagonal.LengthSquared,
            1 / Math.Min(original.Width, original.Height), CollageDocument.MaxEdge / Math.Max(original.Width, original.Height));
        var rotate = Matrix.Identity;
        rotate.Rotate(angle);
        // Keep the opposite corner anchored while the visible handle follows the rotated diagonal.
        var center = new Point(original.Left + original.Width / 2, original.Top + original.Height / 2) + rotate.Transform(diagonal * ((factor - 1) / 2));
        return new Rect(center.X - original.Width * factor / 2, center.Y - original.Height * factor / 2,
            original.Width * factor, original.Height * factor);
    }

    private sealed record Drag(Matrix View, Point Start, Rect Original, CollageEdge? Edge, CollageElement? Element, bool Scale);
}
