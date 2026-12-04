using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Services.Collages;

internal sealed class CollageImage(string path, BitmapSource pixels)
{
    internal string Path { get; } = path;
    internal BitmapSource Pixels { get; } = pixels;
    internal string Caption { get; set; } = "";
}

internal sealed class CollageElement(Rect bounds, CollageImage? image = null, string text = "")
{
    internal CollageImage? Image { get; } = image;
    internal string Text { get; set; } = text;
    internal Rect Bounds { get; set; } = bounds;
    internal double Angle { get; set; }
    internal bool FlipHorizontal { get; set; }
    internal bool FlipVertical { get; set; }
    internal Point Center => new(Bounds.Left + Bounds.Width / 2, Bounds.Top + Bounds.Height / 2);

    internal Matrix Transform(bool includeReflection = true)
    {
        var transform = Matrix.Identity;
        var center = Center;
        if (includeReflection)
            transform.ScaleAt(FlipHorizontal ? -1 : 1, FlipVertical ? -1 : 1, center.X, center.Y);
        transform.RotateAt(Angle, center.X, center.Y);
        return transform;
    }

    internal bool Contains(Point world)
    {
        var transform = Transform();
        transform.Invert();
        return Bounds.Contains(transform.Transform(world));
    }
}

internal readonly record struct CollageGrid(int Columns, int Rows)
{
    private const int OutputWidth = 1920, OutputHeight = 1080;
    internal Rect Bounds => new(0, 0, OutputWidth, OutputHeight);
    private double CellWidth => (double)OutputWidth / Columns;
    private double CellHeight => (double)OutputHeight / Rows;
    internal Rect Cell(int index) => new(index % Columns * CellWidth, index / Columns * CellHeight, CellWidth, CellHeight);
    internal double CaptionHeight => CellHeight * .08;

    internal Rect PictureArea(int index)
    {
        var cell = Cell(index);
        var padding = Math.Min(CellWidth, CellHeight) * .04;
        return new Rect(cell.Left + padding, cell.Top + padding,
            cell.Width - 2 * padding, cell.Height - 2 * padding - CaptionHeight);
    }

    internal static CollageGrid For(int count)
    {
        count = Math.Max(1, count);
        var columns = count <= 3 ? count : (int)Math.Ceiling(Math.Sqrt(count));
        var rows = (count - 1) / columns + 1;
        return new(columns, rows);
    }
}

internal sealed class CollageDocument
{
    internal const int MinEdge = 48, MaxEdge = 8192;
    internal List<CollageImage> FreeImages { get; } = [];
    internal List<CollageImage> CardImages { get; } = [];
    internal List<CollageElement> Elements { get; } = [];
    internal DateTimeOffset CreatedUtc { get; } = DateTimeOffset.UtcNow;
    internal Rect FreeBounds { get; private set; } = new(0, 0, 1200, 800);
    internal bool CardMode { get; set; }
    internal List<CollageImage> Images => CardMode ? CardImages : FreeImages;
    internal CollageGrid CardGrid => CollageGrid.For(CardImages.Count);
    internal Rect Bounds => CardMode ? CardGrid.Bounds : FreeBounds;
    internal bool HasArtwork => CardMode ? CardImages.Count > 0 : Elements.Count > 0;

    internal static int ExportLongEdgeLimit(Size bounds)
    {
        var aspect = Math.Max(bounds.Width, bounds.Height) / Math.Min(bounds.Width, bounds.Height);
        return Math.Min(MaxEdge, (int)Math.Sqrt(LayerSource.MaxPixels * aspect));
    }

    internal static Size ExportSize(Size bounds, int? longEdge)
    {
        if (longEdge is null) return bounds;
        var edge = Math.Clamp(longEdge.Value, MinEdge, ExportLongEdgeLimit(bounds));
        var scale = edge / Math.Max(bounds.Width, bounds.Height);
        return bounds.Width >= bounds.Height
            ? new Size(edge, Math.Max(1, Math.Floor(bounds.Height * scale)))
            : new Size(Math.Max(1, Math.Floor(bounds.Width * scale)), edge);
    }

    internal CollageElement Place(CollageImage image)
    {
        var destination = new Rect(FreeBounds.X, FreeBounds.Y, FreeBounds.Width * .62, FreeBounds.Height * .72);
        var size = Fit(image.Pixels.PixelWidth, image.Pixels.PixelHeight, destination);
        var element = new CollageElement(Centered(size.Width, size.Height), image);
        Elements.Add(element);
        return element;
    }

    internal CollageElement AddText(string text)
    {
        var element = new CollageElement(Centered(Math.Min(520, FreeBounds.Width * .8), Math.Min(110, FreeBounds.Height * .35)), text: text);
        Elements.Add(element);
        return element;
    }

    internal void Resize(Rect original, CollageEdge edge, double offset)
    {
        var horizontal = edge is CollageEdge.Left or CollageEdge.Right;
        var leading = edge is CollageEdge.Left or CollageEdge.Top;
        var edgeLength = horizontal ? original.Width : original.Height;
        var otherLength = horizontal ? original.Height : original.Width;
        var maximum = Math.Min(MaxEdge, Math.Floor(LayerSource.MaxPixels / otherLength));
        var length = Math.Clamp(Math.Round(edgeLength + (leading ? -offset : offset)), MinEdge, maximum);
        if (horizontal)
            FreeBounds = new(leading ? original.Right - length : original.Left, original.Top, length, original.Height);
        else
            FreeBounds = new(original.Left, leading ? original.Bottom - length : original.Top, original.Width, length);
    }

    internal static Rect Fit(double width, double height, Rect slot)
    {
        var scale = Math.Min(slot.Width / width, slot.Height / height);
        var w = width * scale;
        var h = height * scale;
        return new(slot.Left + (slot.Width - w) / 2, slot.Top + (slot.Height - h) / 2, w, h);
    }

    private Rect Centered(double width, double height) => new(FreeBounds.Left + (FreeBounds.Width - width) / 2,
        FreeBounds.Top + (FreeBounds.Height - height) / 2, width, height);
}

internal enum CollageEdge { Left, Top, Right, Bottom }
