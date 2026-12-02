using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AIHub.Services.ThrowingGames;
using Image = System.Windows.Controls.Image;
using Panel = System.Windows.Controls.Panel;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameLayoutControl
{
    private const double SpinnerSize = 52;

    private sealed record ExpansionPreviewBounds(int Width, int Height, int WorldX, int WorldY, Int32Rect Band);

    private readonly Canvas _expansionBand = new()
    {
        ClipToBounds = true, IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly Viewbox _expansionSpinner = new()
    {
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly RotateTransform _expansionRotation = new();
    private readonly Dictionary<Int32Rect, Image> _expansionTiles = [];
    private ExpansionPreviewBounds? _expansionPreview;
    private double _expansionScale;

    internal void BeginExpansionPreview(string sourcePath, ThrowingGameExpansionDirection direction, int percent)
    {
        if (!_canExpand || _pixelWidth <= 0 || _pixelHeight <= 0)
            throw new InvalidDataException("ThrowingGames.Layout.ImageError");

        var (sourceWidth, sourceHeight) = string.Equals(sourcePath, ImagePath, StringComparison.OrdinalIgnoreCase)
            ? (_pixelWidth, _pixelHeight) : ReadImageDimensions(sourcePath);
        var bounds = ThrowingGameExpansion.GetBounds(sourceWidth, sourceHeight, _pixelWidth, _pixelHeight, direction, percent);
        var band = direction switch
        {
            ThrowingGameExpansionDirection.Left => new Int32Rect(0, 0, bounds.WorldX, bounds.Height),
            ThrowingGameExpansionDirection.Right => new Int32Rect(_pixelWidth, 0, bounds.Width - _pixelWidth, bounds.Height),
            ThrowingGameExpansionDirection.Up => new Int32Rect(0, 0, bounds.Width, bounds.WorldY),
            ThrowingGameExpansionDirection.Down => new Int32Rect(0, _pixelHeight, bounds.Width, bounds.Height - _pixelHeight),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        ClearExpansionTiles();
        _expansionPreview = new ExpansionPreviewBounds(bounds.Width, bounds.Height, bounds.WorldX, bounds.WorldY, band);
        RenderScene();
        _expansionRotation.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    internal void ShowExpansionPreview(ThrowingGameExpansionPreview preview)
    {
        if (_expansionPreview is not { } active || !Intersects(preview.Region, active.Band))
            return;

        if (!_expansionTiles.TryGetValue(preview.Region, out var tile))
        {
            tile = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
            _expansionTiles.Add(preview.Region, tile);
            _expansionBand.Children.Add(tile);
            PlaceExpansionTile(tile, preview.Region, active.Band);
        }
        tile.Source = preview.Bitmap;
    }

    internal void EndExpansionPreview()
    {
        if (_expansionPreview is null)
            return;
        _expansionPreview = null;
        _expansionRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        ClearExpansionTiles();
        RenderScene();
    }

    private void InitializeExpansionPreview()
    {
        SetId(_expansionBand, "ExpansionBand");
        SetId(_expansionSpinner, "ExpansionSpinner");
        _expansionBand.SetResourceReference(Panel.BackgroundProperty, "StepBadgeBrush");
        _canvas.Children.Add(_expansionBand);
        Panel.SetZIndex(_expansionSpinner, 1);
        _canvas.Children.Add(_expansionSpinner);

        var disk = new Grid { Width = SpinnerSize, Height = SpinnerSize };
        var background = new Ellipse { Opacity = 0.88 };
        background.SetResourceReference(Shape.FillProperty, "PanelBrush");
        disk.Children.Add(background);

        var track = new Ellipse { Width = 32, Height = 32, StrokeThickness = 3 };
        track.SetResourceReference(Shape.StrokeProperty, "LineBrush");
        disk.Children.Add(track);
        var motion = new Path
        {
            Data = Geometry.Parse("M 26,10 A 16,16 0 1 1 10,26"),
            StrokeThickness = 3,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _expansionRotation
        };
        motion.SetResourceReference(Shape.StrokeProperty, "TextPrimaryBrush");
        disk.Children.Add(motion);
        _expansionSpinner.Child = disk;
    }

    private void ConfigureExpansionPreview()
    {
        NameControl(_expansionBand, "ExpansionTitle");
        NameControl(_expansionSpinner, "ExpansionTitle");
    }

    private void PlaceExpansionPreview(Rect world, double scale)
    {
        _expansionScale = scale;
        var ready = _expansionPreview is not null && !world.IsEmpty;
        _expansionBand.Visibility = _expansionSpinner.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        if (!ready || _expansionPreview is not { } active)
            return;

        var band = active.Band;
        var width = band.Width * scale;
        var height = band.Height * scale;
        var x = world.X + band.X * scale;
        var y = world.Y + band.Y * scale;
        Place(_expansionBand, x, y, width, height);
        foreach (var (region, tile) in _expansionTiles)
            PlaceExpansionTile(tile, region, band);

        var size = Math.Clamp(Math.Min(width, height), 18, SpinnerSize);
        Place(_expansionSpinner, x + (width - size) / 2, y + (height - size) / 2, size, size);
    }

    private void PlaceExpansionTile(Image tile, Int32Rect region, Int32Rect band) =>
        Place(tile, (region.X - band.X) * _expansionScale, (region.Y - band.Y) * _expansionScale,
            region.Width * _expansionScale, region.Height * _expansionScale);

    private void ClearExpansionTiles()
    {
        _expansionTiles.Clear();
        _expansionBand.Children.Clear();
    }

    private static bool Intersects(Int32Rect a, Int32Rect b) => a.Width > 0 && a.Height > 0
        && a.X < (long)b.X + b.Width && b.X < (long)a.X + a.Width
        && a.Y < (long)b.Y + b.Height && b.Y < (long)a.Y + a.Height;

    private static (int Width, int Height) ReadImageDimensions(string path)
    {
        using var stream = File.OpenRead(path);
        return ReadImageDimensions(stream);
    }

    private static (int Width, int Height) ReadImageDimensions(Stream stream)
    {
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder.Frames.Count == 0)
            throw new FileFormatException();
        var frame = decoder.Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }
}
