using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageExpansion(int Width, int Height, int SourceX, int SourceY)
{
    internal static ProfessionalImageExpansion? FromSelection(int sourceWidth, int sourceHeight, ProfessionalImageRegion selection)
    {
        if (!ProfessionalImageCanvas.SupportedSize(sourceWidth, sourceHeight) || selection.Width < 1 || selection.Height < 1)
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        if (selection.Fits(sourceWidth, sourceHeight)) return null;
        if (selection.MaskSha256 is not null) throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        var canvas = new ProfessionalImageCanvas(0, 0, sourceWidth, sourceHeight).Include(selection);
        return new(canvas.Width, canvas.Height, -canvas.X, -canvas.Y);
    }

    internal ProfessionalImageRegion Place(ProfessionalImageRegion sourceRegion) => sourceRegion.Translate(SourceX, SourceY);

    internal bool FitsSource(ProfessionalImageVersion source) =>
        ProfessionalImageCanvas.SupportedSize(Width, Height) &&
        (Width != source.Width || Height != source.Height) &&
        new ProfessionalImageRegion(SourceX, SourceY, source.Width, source.Height).Fits(Width, Height);

    internal ProfessionalImageCanvas CanvasFrom(ProfessionalImageVersion source) =>
        new(source.OriginX - SourceX, source.OriginY - SourceY, Width, Height);
}

internal readonly record struct ProfessionalImageCanvas(int X, int Y, int Width, int Height)
{
    internal ProfessionalImageRegion Bounds => new(X, Y, Width, Height);
    internal ProfessionalImageRegion Area => new(0, 0, Width, Height);

    internal bool Contains(ProfessionalImageCanvas other) =>
        other.X >= X && other.Y >= Y && (long)other.X + other.Width <= (long)X + Width &&
        (long)other.Y + other.Height <= (long)Y + Height;

    internal ProfessionalImageCanvas Include(ProfessionalImageRegion area)
    {
        var left = Math.Min(X, area.X);
        var top = Math.Min(Y, area.Y);
        var width = Math.Max((long)X + Width, (long)area.X + area.Width) - left;
        var height = Math.Max((long)Y + Height, (long)area.Y + area.Height) - top;
        if (!SupportedSize(width, height)) throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        return new(left, top, (int)width, (int)height);
    }

    internal static bool SupportedSize(long width, long height) => width is >= 1 and <= LayerSource.MaxPixels &&
        height is >= 1 and <= LayerSource.MaxPixels && width * height <= LayerSource.MaxPixels;
}

internal sealed partial class ProfessionalImageStore
{
    internal BitmapSource ExpansionBaseBitmap(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageExpansion expansion)
    {
        source = FindVersion(project, source.Id);
        var canvas = ExpandedCanvas(source, expansion);
        return MakeBitmap(PlaceRaster(ReadAsset(project, source.Asset), source.Canvas, canvas));
    }

    internal string CreateExpansionInput(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageExpansion expansion, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        source = FindVersion(project, source.Id);
        var canvas = ExpandedCanvas(source, expansion);
        var original = ReadAsset(project, source.Asset);
        var input = PlaceRaster(original, source.Canvas, canvas, background: 0xFF808080);
        token.ThrowIfCancellationRequested();
        var asset = WriteAsset(project, input);
        token.ThrowIfCancellationRequested();
        return CheckedAssetPath(project, asset);
    }

    private static ProfessionalImageCanvas ExpandedCanvas(ProfessionalImageVersion source, ProfessionalImageExpansion expansion)
    {
        if (!expansion.FitsSource(source)) throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        return expansion.CanvasFrom(source);
    }

    private static LayerSource PlaceRaster(LayerSource source, ProfessionalImageCanvas from, ProfessionalImageCanvas to,
        uint background = 0)
    {
        var rowSize = checked(to.Width * 4);
        var pixels = new byte[checked(rowSize * to.Height)];
        if (background != 0) MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()).Fill(background);
        var x = from.X - to.X;
        var y = from.Y - to.Y;
        var sourceRowSize = from.Width * 4;
        for (var row = 0; row < from.Height; row++)
            source.Pixels.AsSpan(row * sourceRowSize, sourceRowSize).CopyTo(pixels.AsSpan((y + row) * rowSize + x * 4));
        return new(source.Name, [], to.Width, to.Height, pixels);
    }
}
