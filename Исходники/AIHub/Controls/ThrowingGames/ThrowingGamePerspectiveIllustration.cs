using System.Windows;
using System.Windows.Media;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using Pen = System.Windows.Media.Pen;

namespace AIHub.Controls.ThrowingGames;

internal static class ThrowingGamePerspectiveIllustration
{
    private static readonly DrawingImage Side = Build(DrawSide);
    private static readonly DrawingImage Top = Build(DrawTop);

    internal static FrameworkElement Create(ThrowingGamePerspective perspective) => new Image
    {
        Source = perspective == ThrowingGamePerspective.Top ? Top : Side,
        MaxWidth = 190,
        MaxHeight = 94,
        Stretch = Stretch.Uniform,
        StretchDirection = System.Windows.Controls.StretchDirection.DownOnly,
        IsHitTestVisible = false
    };

    private static DrawingImage Build(Action<DrawingContext> draw)
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRoundedRectangle(Paint(24, 52, 66), null, new Rect(0, 0, 190, 94), 10, 10);
            draw(context);
        }

        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    private static void DrawSide(DrawingContext drawing)
    {
        var waterline = new Pen(Paint(78, 141, 155), 1.4);
        Shape(drawing, "M 10,68 H 180 M 17,79 H 30 M 146,81 H 172", null, waterline);
        Shape(drawing,
            "M 25,68 H 166 L 151,78 Q 129,84 99,84 Q 59,83 40,78 Z", Paint(112, 83, 67));
        Shape(drawing,
            "M 25,68 C 41,62 46,44 63,36 C 82,27 97,52 112,57 C 130,62 150,58 166,68 Z",
            Paint(146, 185, 102), new Pen(Paint(189, 210, 128), 1.4));

        Shape(drawing, "M 128,60 L 129,43 L 132,43 L 132,60 Z", Paint(118, 77, 55));
        Shape(drawing,
            "M 119,46 C 111,44 113,35 120,33 C 119,26 132,24 136,31 C 144,32 146,41 139,46 Z",
            Paint(56, 115, 78), new Pen(Paint(125, 171, 106), 1.4));
    }

    private static void DrawTop(DrawingContext drawing)
    {
        var ripple = new Pen(Paint(78, 141, 155), 1.4);
        Shape(drawing,
            "M 12,43 C 18,20 47,11 68,12 M 153,19 Q 174,28 179,45 M 20,66 Q 34,83 69,84 M 143,80 Q 164,75 175,61",
            null, ripple);
        Shape(drawing,
            "M 25,45 C 29,25 56,16 79,18 C 110,21 115,16 139,24 C 157,29 166,41 165,53 C 161,69 138,77 113,75 C 81,73 61,80 41,67 Q 23,60 25,45 Z",
            Paint(146, 185, 102), new Pen(Paint(189, 210, 128), 1.4));
        Shape(drawing,
            "M 44,47 C 45,32 62,25 79,28 C 98,30 108,39 103,50 C 97,63 79,67 61,63 C 50,60 43,56 44,47 Z",
            Paint(112, 159, 87));
        Shape(drawing,
            "M 57,46 C 58,37 68,33 78,35 C 88,37 94,41 92,48 C 89,56 80,59 70,56 Q 57,54 57,46 Z",
            Paint(177, 200, 113));
        Shape(drawing,
            "M 119,51 C 112,48 115,40 121,39 C 123,33 133,33 137,38 C 145,41 146,48 140,52 C 138,59 123,60 119,51 Z",
            Paint(56, 115, 78), new Pen(Paint(125, 171, 106), 1.4));
    }

    private static SolidColorBrush Paint(byte red, byte green, byte blue) => new(Color.FromRgb(red, green, blue));

    private static void Shape(DrawingContext drawing, string path, SolidColorBrush? fill, Pen? stroke = null) =>
        drawing.DrawGeometry(fill, stroke, Geometry.Parse(path));
}
