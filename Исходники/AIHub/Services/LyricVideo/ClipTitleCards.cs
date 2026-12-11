using SkiaSharp;

namespace AIHub.Services.LyricVideo;

internal static class ClipTitleCards
{
    internal static readonly SKColor Background = new(3, 10, 8);
    private static readonly SKColor White = new(219, 244, 229);
    private static readonly SKColor Green = new(108, 255, 177);

    internal static void Brand(SceneDrawing drawing, SKCanvas canvas, byte opacity)
    {
        var caption = new SKColor(143, 170, 155, opacity);
        drawing.Text(canvas, "A PRODUCTION BY", 960, 443, 26, caption, true);
        drawing.Text(canvas, "LOPATA", 960, 548, 74, White.WithAlpha(opacity), true);
        drawing.Line(canvas, 850, 600, 1070, 600, new SKColor(66, 173, 112, opacity), 2);
        drawing.Text(canvas, "CREATED WITH LOCAL AI", 960, 669, 31, caption, true);
    }

    internal static void Song(SceneDrawing drawing, SKCanvas canvas, string title, string artist)
    {
        drawing.Glow(canvas, new(960, 580), 480, new(9, 68, 39, 65));
        drawing.Fitted(canvas, artist, new(260, 330, 1660, 455), 42, new(133, 183, 151));
        drawing.Fitted(canvas, title, new(220, 480, 1700, 720), 74, White);
        drawing.Line(canvas, 820, 780, 1100, 780, Green.WithAlpha(120), 2);
    }
}
