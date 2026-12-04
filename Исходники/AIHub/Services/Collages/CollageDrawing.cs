using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;

namespace AIHub.Services.Collages;

internal static class CollageDrawing
{
    private static readonly Typeface Typeface = new("Segoe UI");

    internal static BitmapSource Render(CollageDocument document, int? longEdge = null)
    {
        var bounds = document.Bounds;
        var size = CollageDocument.ExportSize(bounds.Size, longEdge);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var context = visual.RenderOpen())
        {
            var scaleX = size.Width / bounds.Width;
            var scaleY = size.Height / bounds.Height;
            context.PushTransform(new MatrixTransform(scaleX, 0, 0, scaleY, -bounds.X * scaleX, -bounds.Y * scaleY));
            Draw(context, document);
        }
        var output = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        output.Render(visual);
        output.Freeze();
        return output;
    }

    internal static void Draw(DrawingContext context, CollageDocument document)
    {
        var grid = document.CardMode ? document.CardGrid : (CollageGrid?)null;
        var bounds = grid?.Bounds ?? document.FreeBounds;
        context.DrawRectangle(Brushes.White, null, bounds);
        context.PushClip(new RectangleGeometry(bounds));
        if (grid is { } card) DrawCard(context, document.CardImages, card);
        else foreach (var element in document.Elements) DrawElement(context, element);
        context.Pop();
    }

    private static void DrawCard(DrawingContext context, List<CollageImage> images, CollageGrid grid)
    {
        var captionHeight = grid.CaptionHeight;
        for (var index = 0; index < images.Count; index++)
        {
            var source = images[index];
            var picture = grid.PictureArea(index);
            var fitted = CollageDocument.Fit(source.Pixels.PixelWidth, source.Pixels.PixelHeight, picture);
            context.DrawImage(source.Pixels, new Rect(Math.Round(fitted.X), Math.Round(fitted.Y),
                Math.Max(1, Math.Round(fitted.Width)), Math.Max(1, Math.Round(fitted.Height))));
            if (string.IsNullOrWhiteSpace(source.Caption)) continue;

            var caption = source.Caption.Replace('\r', ' ').Replace('\n', ' ').Trim();
            var size = captionHeight * .54;
            var text = Format(caption, size);
            if (text.Width > picture.Width)
                text = Format(caption, Math.Max(.1, size * picture.Width / text.Width));
            var slot = new Rect(picture.Left, picture.Bottom, picture.Width, captionHeight);
            context.PushClip(new RectangleGeometry(slot));
            context.DrawText(text, new Point(slot.X + (slot.Width - text.Width) / 2, slot.Y + (slot.Height - text.Height) / 2));
            context.Pop();
        }
    }

    private static void DrawElement(DrawingContext context, CollageElement element)
    {
        context.PushTransform(new MatrixTransform(element.Transform()));
        if (element.Image is { } image) context.DrawImage(image.Pixels, element.Bounds);
        else
        {
            var bounds = element.Bounds;
            var text = Format(element.Text, bounds.Height * .42);
            text.MaxTextWidth = bounds.Width;
            text.MaxTextHeight = bounds.Height;
            text.TextAlignment = TextAlignment.Center;
            context.DrawText(text, new Point(bounds.Left, bounds.Top + (bounds.Height - text.Height) / 2));
        }
        context.Pop();
    }

    private static FormattedText Format(string text, double size) =>
        new(text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight, Typeface, size, Brushes.Black, 1);
}
