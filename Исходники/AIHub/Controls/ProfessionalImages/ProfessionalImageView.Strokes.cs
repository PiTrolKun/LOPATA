using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ProfessionalImages;
using SkiaSharp;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using Cursors = System.Windows.Input.Cursors;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly RadioButton _ellipseTool = new(), _lassoTool = new(), _maskBrushTool = new(), _pencilTool = new(), _pipetteTool = new();
    private readonly Slider _strokeSize = new() { Minimum = 1, Maximum = 128, Value = 10, Width = 76,
        IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _strokeCombination = new() { MinWidth = 118, Margin = new(3, 0, 4, 0) };
    private readonly Button _strokeColor = new() { Padding = new(4), Margin = new(4, 0, 5, 0),
        MinWidth = 32, Height = 30, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _inkSample = new() { CornerRadius = new(3) };
    private Popup? _colorPopup;
    private ProfessionalImagePalette? _inkPalette;
    private readonly Path _strokeGuide = new() { IsHitTestVisible = false, Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1.8 };
    private CanvasStroke? _canvasStroke;
    private Color _ink = Colors.DeepSkyBlue;
    private RadioButton? _previousSelectionTool;

    private sealed record SelectionChoice(ProfessionalImageSelectionMode Mode, string Title)
    {
        public override string ToString() => Title;
    }

    private sealed record CanvasStroke(ProfessionalImageStrokeShape Shape, ProfessionalImageSelectionMode SelectionMode,
        Rect ScreenBounds, int Diameter, bool Paint, List<Point> Points);

    private bool StrokeSelectionActive => _ellipseTool.IsChecked == true || _lassoTool.IsChecked == true || _maskBrushTool.IsChecked == true;
    private bool DirectPixelTool => _pencilTool.IsChecked == true || _pipetteTool.IsChecked == true;
    private bool StrokeToolActive => StrokeSelectionActive || DirectPixelTool;

    private void AddStrokeControls(WrapPanel tools)
    {
        _strokeSize.ToolTip = T("ToolStrokeSize");
        _strokeCombination.ItemsSource = new[]
        {
            new SelectionChoice(ProfessionalImageSelectionMode.Replace, T("SelectionNew")),
            new SelectionChoice(ProfessionalImageSelectionMode.Add, T("SelectionAdd")),
            new SelectionChoice(ProfessionalImageSelectionMode.Subtract, T("SelectionSubtract")),
            new SelectionChoice(ProfessionalImageSelectionMode.Intersect, T("SelectionIntersect"))
        };
        AutomationProperties.SetName(_strokeCombination, T("SelectionCombine"));
        AutomationProperties.SetAutomationId(_strokeCombination, "ProfessionalImage.SelectionCombine");
        AutomationProperties.SetName(_strokeSize, T("ToolStrokeSize"));
        AutomationProperties.SetAutomationId(_strokeSize, "ProfessionalImage.StrokeSize");
        _strokeColor.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        _strokeColor.Content = new Border { Width = 20, Height = 20, CornerRadius = new(3),
            Background = ProfessionalImagePalette.Checkerboard, Child = _inkSample };
        AutomationProperties.SetAutomationId(_strokeColor, "ProfessionalImage.StrokeColor");
        AutomationProperties.SetName(_strokeColor, T("PaletteOpen"));
        _strokeColor.Click += (_, _) => OpenInkPalette(tools);
        SetInk(_ink);
        tools.Children.Add(_strokeCombination);
        tools.Children.Add(_strokeSize);
        tools.Children.Add(_strokeColor);
        _workSurface.Children.Add(_strokeGuide);
    }

    private void SetInk(Color color)
    {
        _ink = color;
        _inkSample.Background = new SolidColorBrush(color);
        var description = $"#{color.R:X2}{color.G:X2}{color.B:X2} · {T("PaletteTransparency")} {(255 - color.A) * (100d / 255):0}%";
        _strokeColor.ToolTip = $"{T("PaletteOpen")} · {description}";
        AutomationProperties.SetHelpText(_strokeColor, description);
    }

    private void OpenInkPalette(WrapPanel tools)
    {
        if (_colorPopup is null)
        {
            _inkPalette = new ProfessionalImagePalette(T, SetInk);
            _inkPalette.SelectColor(_ink);
            _colorPopup = new Popup { PlacementTarget = _strokeColor, Placement = PlacementMode.Bottom,
                AllowsTransparency = true, StaysOpen = false, VerticalOffset = 4, Child = _inkPalette };
            _colorPopup.Opened += (_, _) => _inkPalette.FocusWheel();
            _inkPalette.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;
                _colorPopup.IsOpen = false;
                _strokeColor.Focus();
                e.Handled = true;
            };
            tools.Children.Add(_colorPopup);
        }
        _colorPopup.IsOpen = true;
    }

    private void UpdateStrokeControls(bool hasImage)
    {
        var canWork = hasImage && AllowsCanvasExpansion && _attempt is null && Pending is null && !ObjectPlacementIsDraft;
        foreach (var tool in new[] { _ellipseTool, _lassoTool, _maskBrushTool, _pencilTool, _pipetteTool })
            tool.IsEnabled = canWork;
        var selectionTool = _maskBrushTool.IsChecked == true ? _maskBrushTool :
            _ellipseTool.IsChecked == true ? _ellipseTool : _lassoTool.IsChecked == true ? _lassoTool : null;
        if (!ReferenceEquals(selectionTool, _previousSelectionTool))
        {
            _previousSelectionTool = selectionTool;
            _strokeCombination.SelectedIndex = selectionTool == _maskBrushTool ? 1 : 0;
        }
        _strokeCombination.Visibility = StrokeSelectionActive ? Visibility.Visible : Visibility.Collapsed;
        _strokeCombination.IsEnabled = canWork;
        _strokeSize.IsEnabled = canWork;
        _strokeSize.Visibility = _maskBrushTool.IsChecked == true || _pencilTool.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _strokeColor.Visibility = DirectPixelTool ? Visibility.Visible : Visibility.Collapsed;
        _strokeColor.IsEnabled = canWork;
        if ((!canWork || !DirectPixelTool) && _colorPopup is { } popup) popup.IsOpen = false;
    }

    private bool BeginCanvasStroke(Point pointer, int clickCount)
    {
        var image = ImageScreenBounds();
        if (!AllowsCanvasExpansion || _attempt is not null || Pending is not null || !image.Contains(pointer) ||
            !SelectionViewport().Contains(pointer) || _canvasImage.Source is not BitmapSource bitmap) return false;
        _workSurface.Focus();
        if (_pipetteTool.IsChecked == true ||
            _pencilTool.IsChecked == true && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            var p = ToImagePixels(pointer, image);
            if (SampleInk(bitmap, (int)p.X, (int)p.Y, _pipetteSize) is { } ink)
            {
                ink.A = _ink.A;
                SetInk(ink);
                _inkPalette?.SelectColor(ink);
            }
            return true;
        }
        if (_pencilTool.IsChecked == true && _ink.A == 0)
        {
            _status.Text = T("PaletteInvisibleInk");
            return true;
        }
        var shape = _ellipseTool.IsChecked == true ? _geometryMode
            : _lassoTool.IsChecked == true ? _lassoMode : _pencilTool.IsChecked == true ? _pencilMode : _selectionBrushMode;
        if (shape == ProfessionalImageStrokeShape.PolygonLasso && _canvasStroke is { } polygon)
        {
            if ((clickCount > 1 || (pointer - polygon.Points[0]).Length <= 5) && polygon.Points.Count >= 3)
                CommitCanvasStroke();
            else if (clickCount == 1 && pointer != polygon.Points[^1])
            {
                polygon.Points.Add(pointer);
                DrawStrokeGuide(polygon);
            }
            return true;
        }
        if (shape != ProfessionalImageStrokeShape.PolygonLasso && !_workSurface.CaptureMouse()) return false;
        var modifiers = Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift);
        var mode = modifiers switch
        {
            ModifierKeys.Alt | ModifierKeys.Shift => ProfessionalImageSelectionMode.Intersect,
            ModifierKeys.Alt => ProfessionalImageSelectionMode.Subtract,
            ModifierKeys.Shift => ProfessionalImageSelectionMode.Add,
            _ => (_strokeCombination.SelectedItem as SelectionChoice)?.Mode ?? ProfessionalImageSelectionMode.Replace
        };
        _canvasStroke = new(shape, mode, image, (int)_strokeSize.Value, _pencilTool.IsChecked == true, [pointer]);
        DrawStrokeGuide(_canvasStroke);
        return true;
    }

    private void ContinueCanvasStroke(Point pointer)
    {
        if (_canvasStroke is not { } stroke) return;
        var box = stroke.ScreenBounds;
        var next = new Point(Math.Clamp(pointer.X, box.Left, box.Right), Math.Clamp(pointer.Y, box.Top, box.Bottom));
        if (stroke.Shape == ProfessionalImageStrokeShape.PolygonLasso)
        {
            DrawStrokeGuide(stroke, next);
            return;
        }
        if (stroke.Points[^1] == next) return;
        if (ProfessionalImageStroke.IsDragShape(stroke.Shape) && stroke.Points.Count > 1)
            stroke.Points.RemoveAt(1);
        stroke.Points.Add(next);
        DrawStrokeGuide(stroke);
    }

    private void DrawStrokeGuide(CanvasStroke stroke, Point? hover = null)
    {
        var color = stroke.Paint ? new SolidColorBrush(_ink)
            : stroke.SelectionMode == ProfessionalImageSelectionMode.Subtract ? Brushes.OrangeRed : Brushes.DeepSkyBlue;
        _strokeGuide.Stroke = color;
        _strokeGuide.Fill = null;
        var box = stroke.ScreenBounds;
        var scaleX = box.Width / _imageFrame.Width;
        var scaleY = box.Height / _imageFrame.Height;
        _strokeGuide.StrokeThickness = stroke.Shape == ProfessionalImageStrokeShape.Brush || ProfessionalImageStroke.IsOutline(stroke.Shape)
            ? Math.Max(1, stroke.Diameter * scaleX) : 1.8;
        _strokeGuide.StrokeStartLineCap = _strokeGuide.StrokeEndLineCap = PenLineCap.Round;
        _strokeGuide.StrokeDashCap = PenLineCap.Round;
        _strokeGuide.StrokeDashArray = stroke.Shape == ProfessionalImageStrokeShape.DashedLine ? [3, 2] : null;
        _strokeGuide.Clip = new RectangleGeometry(SelectionViewport());
        if (ProfessionalImageStroke.IsDragShape(stroke.Shape) || stroke.Shape == ProfessionalImageStrokeShape.SquareBrush)
        {
            var points = StrokePixels(stroke);
            using var path = stroke.Shape == ProfessionalImageStrokeShape.SquareBrush
                ? ProfessionalImageStroke.SquareBrushPath(points, stroke.Diameter)
                : ProfessionalImageStroke.DragPath(stroke.Shape, points[0], points[^1]);
            if (stroke.Shape == ProfessionalImageStrokeShape.SquareBrush)
            {
                _strokeGuide.Fill = color;
                _strokeGuide.Stroke = null;
            }
            _strokeGuide.Data = PathPreview(path, scaleX, scaleY, box.Left, box.Top);
            return;
        }
        if (stroke.Points.Count == 1 && stroke.Shape == ProfessionalImageStrokeShape.Brush)
        {
            _strokeGuide.Data = new LineGeometry(stroke.Points[0], new Point(stroke.Points[0].X + .1, stroke.Points[0].Y));
            return;
        }
        var geometry = new StreamGeometry();
        using (var drawing = geometry.Open())
        {
            drawing.BeginFigure(stroke.Points[0], false, stroke.Shape == ProfessionalImageStrokeShape.Lasso);
            var vertices = stroke.Points.Skip(1);
            if (hover is { } end) vertices = vertices.Append(end);
            drawing.PolyLineTo(vertices.ToArray(), true, true);
        }
        _strokeGuide.Data = geometry;
    }

    private void EndCanvasStroke(Point pointer)
    {
        ContinueCanvasStroke(pointer);
        CommitCanvasStroke();
    }

    private void CommitCanvasStroke()
    {
        if (_canvasStroke is not { } stroke) return;
        CancelCanvasStroke();
        if (_project is not { CurrentVersion: { } version } project || !AllowsCanvasExpansion ||
            _attempt is not null || Pending is not null) return;
        var points = StrokePixels(stroke);
        var mask = ProfessionalImageStroke.Mask(version.Width, version.Height, points, stroke.Shape, stroke.Diameter);
        if (!mask.Any) return;
        if (stroke.Paint)
        {
            var color = (uint)(_ink.B | _ink.G << 8 | _ink.R << 16 | _ink.A << 24);
            var region = CanMarkPixels ? _region : null;
            var painted = _store.PaintPixels(project, version, mask, region, color, T("ToolPencil"));
            if (painted.Id == version.Id)
            {
                _status.Text = T("ToolStrokeBlocked");
                return;
            }
            ShowAccepted();
            _region = region;
        }
        else
        {
            var previous = CanMarkPixels && _region is { } prior
                ? _store.ReadMask(project, prior, version.Width, version.Height) : null;
            var combined = ProfessionalImageStroke.Combine(mask, previous, stroke.SelectionMode);
            ClearSelection();
            if (combined.Any) _region = _store.SaveMask(project, version.Width, version.Height, combined);
            if (CreatingTool) SelectCanvasTool(EditTask.Manual);
        }
        DrawRegions();
        UpdateCommands();
    }

    private SKPoint[] StrokePixels(CanvasStroke stroke) => stroke.Points.Select(pointer =>
    {
        var point = ToImagePixels(pointer, stroke.ScreenBounds);
        return new SKPoint((float)point.X, (float)point.Y);
    }).ToArray();

    internal static Geometry? PathPreview(SKPath path, double scaleX, double scaleY, double left, double top)
    {
        if (path.IsEmpty) return null;
        var geometry = Geometry.Parse("F1 " + path.ToSvgPathData()).Clone();
        geometry.Transform = new MatrixTransform(scaleX, 0, 0, scaleY, left, top);
        return geometry;
    }

    internal static Color? SampleInk(BitmapSource bitmap, int x, int y, int side)
    {
        x = Math.Clamp(x, 0, bitmap.PixelWidth - 1);
        y = Math.Clamp(y, 0, bitmap.PixelHeight - 1);
        var radius = side / 2;
        var left = Math.Max(0, x - radius);
        var top = Math.Max(0, y - radius);
        var width = Math.Min(bitmap.PixelWidth, x + radius + 1) - left;
        var height = Math.Min(bitmap.PixelHeight, y + radius + 1) - top;
        var source = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[width * height * 4];
        source.CopyPixels(new Int32Rect(left, top, width, height), bytes, width * 4, 0);
        var red = 0;
        var green = 0;
        var blue = 0;
        var totalAlpha = 0;
        for (var i = 0; i < bytes.Length; i += 4)
        {
            var alpha = bytes[i + 3];
            blue += bytes[i] * alpha;
            green += bytes[i + 1] * alpha;
            red += bytes[i + 2] * alpha;
            totalAlpha += alpha;
        }
        if (totalAlpha == 0) return null;
        return Color.FromRgb(Average(red), Average(green), Average(blue));

        byte Average(int sum) => (byte)((sum + totalAlpha / 2) / totalAlpha);
    }

    private void CancelCanvasStroke()
    {
        if (_canvasStroke is null) return;
        _canvasStroke = null;
        _strokeGuide.Data = null;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
    }
}
