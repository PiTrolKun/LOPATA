using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.LivingArcade;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;

namespace AIHub.Controls.LivingArcade;

public sealed partial class LivingArcadeGameHost
{
    internal BitmapSource? CaptureGameDojoFrame(LivingArcadeSnapshot snapshot, string active, bool clean)
    {
        var width = ActualWidth;
        var viewportHeight = ActualHeight;
        if (width < 32 || viewportHeight < 32 || _released || _graphicsReleased || _renderFailed) return null;
        var scale = Math.Min(1, 384 / Math.Max(width, viewportHeight));
        var imageWidth = (int)Math.Ceiling(width * scale);
        var imageHeight = (int)Math.Ceiling(viewportHeight * scale);
        var roadWidth = Math.Min(width * .88, viewportHeight);
        var roadLeft = (width - roadWidth) / 2;
        var roadTop = (viewportHeight - roadWidth) / 2;
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(scale, scale));
            if (!clean) Draw(context, snapshot, shakeCamera: false);
            else
            {
                context.DrawRectangle(Brush("#161D27"), null, new Rect(0, 0, width, viewportHeight));
                context.DrawRectangle(Brush("#303946"), null, new Rect(roadLeft, roadTop, roadWidth, roadWidth));
                foreach (var piece in snapshot.Road)
                {
                    var left = piece.X - piece.Width / 2;
                    var right = piece.X + piece.Width / 2;
                    var front = piece.Y - piece.Depth / 2;
                    var back = piece.Y + piece.Depth / 2;
                    var shape = Polygon([Project(left, front), Project(right, front), Project(right, back), Project(left, back)]);
                    context.DrawGeometry(Brush(piece.Kind == "cover" ? "#A0906F" : "#DB70FF"), null, shape);
                }
                foreach (var shot in snapshot.Shots.Where(shot => shot.Y is >= 0 and <= 1))
                    Dot(shot.X, shot.Y, Math.Max(2, 1.6 / scale), shot.Hostile ? "#FF8192" : "#9AF0AE");
                foreach (var bomb in snapshot.Bombs)
                    Dot(bomb.X, bomb.Y, 5 / scale, "#EEA148");
                foreach (var ally in snapshot.Companions)
                    Dot(ally.X, ally.Y, 4 / scale, "#67BEEE");
                foreach (var enemy in snapshot.Enemies.Where(enemy => enemy.Y is >= 0 and <= 1))
                    Dot(enemy.X, enemy.Y, Math.Max((enemy.IsBoss ? 9 : 4) / scale, enemy.Radius * roadWidth * DepthScale(enemy.Y)),
                        enemy.Id == active ? "#FFD559" : "#DC6A76");
                Dot(snapshot.PlayerX, snapshot.PlayerY, 8 / scale, "#58E6A7");
            }
            Mark(snapshot.PlayerX, snapshot.PlayerY, 13 / scale, "#58E6A7", null);
            foreach (var enemy in snapshot.Enemies.Where(enemy => enemy.Y is >= 0 and <= 1))
            {
                var radius = Math.Max(9 / scale, enemy.Radius * roadWidth * DepthScale(enemy.Y) + 2 / scale);
                var label = enemy.Id[(enemy.Id.LastIndexOf('-') + 1)..];
                Mark(enemy.X, enemy.Y, radius, enemy.Id == active ? "#FFD559" : "#EE8C99", label);
            }
            context.Pop();

            Point Project(double x, double y)
            {
                var point = ProjectWorld(x, y, roadLeft, roadWidth, roadWidth);
                return new(point.X, point.Y + roadTop);
            }
            void Dot(double x, double y, double radius, string color) =>
                context.DrawEllipse(Brush(color), null, Project(x, y), radius, radius);
            void Mark(double x, double y, double radius, string color, string? label)
            {
                var point = Project(x, y);
                context.DrawEllipse(null, new Pen(Brush(color), 1.3 / scale), point, radius, radius);
                if (label is null) return;
                var text = new FormattedText(label, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 10 / scale, Brush(color), 1);
                context.DrawText(text, new Point(point.X + radius, point.Y - text.Height));
            }
        }
        var bitmap = new RenderTargetBitmap(imageWidth, imageHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing); bitmap.Freeze();
        return bitmap;
    }
}
