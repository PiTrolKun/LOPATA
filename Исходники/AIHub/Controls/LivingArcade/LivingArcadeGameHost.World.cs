using System.Windows;
using System.Windows.Media;
using AIHub.Models;
using AIHub.Services.LivingArcade;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace AIHub.Controls.LivingArcade;

public sealed partial class LivingArcadeGameHost
{
    private static Vector CameraShake(LivingArcadeSnapshot snapshot, double width)
    {
        var offset = new Vector();
        var scale = Math.Min(8, width * .014);
        foreach (var explosion in snapshot.Explosions)
        {
            var dx = explosion.X - snapshot.PlayerX;
            var dy = explosion.Y - snapshot.PlayerY;
            var proximity = Math.Clamp(1 - Math.Sqrt(dx * dx + dy * dy), 0, 1);
            var remaining = Math.Max(0, 1 - explosion.Age / LivingArcadeSimulation.ExplosionLifetime);
            var amplitude = scale * explosion.Intensity * proximity * proximity * remaining * remaining;
            var time = explosion.Age * Math.Tau;
            offset.X += Math.Sin(time * 27 + explosion.Id) * amplitude;
            offset.Y += Math.Cos(time * 21 - explosion.Id) * amplitude * .75;
        }
        if (offset.Length > scale) offset *= scale / offset.Length;
        return offset;
    }

    private void DrawRoadHazards(DrawingContext dc, LivingArcadeSnapshot snapshot, double left, double width, double height)
    {
        var projection = new LivingArcadeProjection(ViewMode == LivingArcadeViewMode.Perspective, left, width, height);
        for (var index = snapshot.Road.Count - 1; index >= 0; index--)
            DrawRoadPiece(dc, snapshot.Road[index], projection, width);

        foreach (var bomb in snapshot.Bombs)
        {
            var center = ProjectWorld(bomb.X, bomb.Y, left, width, height);
            var radius = Math.Max(4, width * .012 * DepthScale(bomb.Y));
            Disc(dc, center, radius, "#321D2D");
            var frequency = bomb.SecondsUntilExplosion is < .35 ? 16 : 8;
            dc.PushOpacity(.62 + .35 * Math.Sin(bomb.Age * Math.Tau * frequency));
            dc.DrawEllipse(null, new Pen(Brush("#FF763F"), Math.Max(1, radius * .21)), center, radius, radius);
            Disc(dc, center + new Vector(0, -radius * .6), radius * .27, "#FFC66B");
            dc.Pop();
        }
    }

    private void DrawExplosions(DrawingContext dc, LivingArcadeSnapshot snapshot, double left, double width, double height)
    {
        foreach (var explosion in snapshot.Explosions)
        {
            var progress = Math.Clamp(explosion.Age / LivingArcadeSimulation.ExplosionLifetime, 0, 1);
            var radius = Math.Max(3, explosion.Radius * width * DepthScale(explosion.Y));
            var center = ProjectWorld(explosion.X, explosion.Y, left, width, height);
            var fade = Math.Clamp((1 - progress) * (.55 + .45 * explosion.Intensity), 0, 1);
            dc.PushOpacity(fade * .35);
            Disc(dc, center, radius * (.15 + progress * .72), "#FF6D24");
            dc.Pop();
            dc.PushOpacity(fade);
            var ring = radius * (.18 + progress * .9);
            dc.DrawEllipse(null, new Pen(Brush("#FFC25C"), Math.Max(1, radius * .05 * (1 - progress))),
                center, ring, ring * (ViewMode == LivingArcadeViewMode.Perspective ? .68 : 1));
            if (progress < .31)
                Disc(dc, center, radius * (.19 + progress * .42), "#FFDA92");
            for (var index = 0; index < 10; index++)
            {
                var angle = (index / 10d + explosion.Id * .38197) * Math.Tau;
                var growth = .68 + .27 * Math.Sin(index * 17 + explosion.Id * .77);
                var length = radius * growth * (.12 + progress * .95);
                var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
                Line(dc, center + direction * (length * .7), center + direction * length,
                    Math.Max(1, radius * .026), index % 3 == 0 ? "#FFFFFF" : "#FF9C50");
            }
            dc.Pop();
        }
    }

    private void DrawCourierTag(DrawingContext dc, Point center, double radius)
    {
        var x = center.X + radius * .20;
        var y = center.Y + radius * .43;
        var size = Math.Max(3.2, radius * .61);
        Fill(dc, x, y, size, size * .72, "#FFBE57");
        Line(dc, new(x, y + size * .32), new(x + size, y + size * .32), Math.Max(1, size * .12), "#55351A");
        Line(dc, new(x + size * .49, y), new(x + size * .49, y + size * .72), Math.Max(1, size * .12), "#55351A");
    }
}
