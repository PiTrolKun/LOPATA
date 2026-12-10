using System.Windows;
using System.Windows.Media;
using AIHub.Models;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace AIHub.Controls.LivingArcade;

public sealed partial class LivingArcadeGameHost
{
    private void DrawRoadPiece(DrawingContext dc, LivingArcadeRoadView road, LivingArcadeProjection camera, double width)
    {
        Point Ground(double u, double v) => camera.Project(road.X + (u - .5) * road.Width,
            road.Y + (v - .5) * road.Depth);

        var cover = road.Kind == "cover";
        var lethal = road.Kind == "lethal_spikes";
        var scale = camera.ScaleAt(road.Y);
        var size = Math.Clamp(width / 440, .5, 1.8) * scale;
        var lift = (cover ? 15 : lethal ? 25 : 11) * size;
        var shadow = new Vector(lift * .26, lift * .35);
        var footprint = new[] { Ground(0, 0), Ground(1, 0), Ground(1, 1), Ground(0, 1) };
        dc.PushOpacity(.62);
        RoadFace(dc, "#080B16", footprint.Select(point => point + shadow).ToArray());
        dc.Pop();

        var groundColor = cover ? "#253341" : lethal ? "#602436" : "#493221";
        var edgeColor = cover ? "#708AA0" : lethal ? "#FF5268" : "#F2A348";
        dc.DrawGeometry(Brush(groundColor), new Pen(Brush(edgeColor), Math.Max(.7, size * 1.2)), Polygon(footprint));
        if (cover) DrawRoadCover(dc, Ground, road, lift, size);
        else DrawRoadSpikes(dc, Ground, road, lift, lethal);
    }

    private void DrawRoadCover(DrawingContext dc, Func<double, double, Point> ground, LivingArcadeRoadView road,
        double lift, double scale)
    {
        var worn = road.HealthFraction <= .4;
        switch (road.Variant)
        {
            case 1:
                // Individual bolted blocks have separate roofs and alternate heights.
                for (var block = 0; block < 3; block++)
                {
                    var left = block / 3d + .025;
                    var right = (block + 1) / 3d - .025;
                    var top = DrawBlock(left, right, .13, .92, .045, block == 1 ? .78 : 1,
                        worn ? "#816364" : "#7F9B8C", "#385951", "#253F43");
                    Disc(dc, ground((left + right) / 2, .60) + top, Math.Max(1, 1.75 * scale), "#C0D9C6");
                }
                break;
            case 2:
                // An inset spine rises above an angled concrete foundation.
                DrawBlock(.018, .982, .07, .94, .13, .60, worn ? "#8F6764" : "#71849E", "#465362", "#303A4B");
                var spine = DrawBlock(.15, .85, .27, .73, .13, 1.16,
                    worn ? "#AF8F7B" : "#9EAABA", "#586A7D", "#394557");
                Line(dc, ground(.29, .55) + spine, ground(.71, .55) + spine, Math.Max(.6, scale * 1.8), "#D4DBDE");
                break;
            default:
                var roof = DrawBlock(.025, .975, .12, .91, .073, .88,
                    worn ? "#8C6D70" : "#759DB9", "#3B536B", "#263748");
                for (var rib = 1; rib <= 3; rib++)
                {
                    var x = rib / 4d;
                    Line(dc, ground(x, .24) + roof, ground(x, .78) + roof, Math.Max(.75, 2 * scale), "#3C5C73");
                }
                break;
        }

        var barStart = ground(.12, .89);
        var barEnd = ground(.88, .89);
        Line(dc, barStart, barEnd, Math.Max(1.35, 3 * scale), "#172434");
        Line(dc, barStart, barStart + (barEnd - barStart) * road.HealthFraction, Math.Max(.8, 1.5 * scale),
            worn ? "#EBC381" : "#B9DFE8");

        Vector DrawBlock(double x0, double x1, double y0, double y1, double bevel, double height,
            string topColor, string frontColor, string sideColor)
        {
            var top = new Vector(0, -lift * height);
            var rearRight = ground(x1, y0 + .11);
            var right = ground(x1, y1 - .11);
            var frontRight = ground(x1 - bevel, y1);
            var frontLeft = ground(x0 + bevel, y1);
            var left = ground(x0, y1 - .11);
            var rearLeft = ground(x0, y0 + .11);
            var face = new[] { ground(x0 + bevel, y0), ground(x1 - bevel, y0), rearRight,
                right, frontRight, frontLeft, left, rearLeft };
            RoadFace(dc, sideColor, [rearRight, right, right + top, rearRight + top]);
            RoadFace(dc, frontColor, [right, frontRight, frontLeft, left, left + top, frontLeft + top,
                frontRight + top, right + top]);
            RoadFace(dc, topColor, face.Select(point => point + top).ToArray());
            Line(dc, face[0] + top, face[1] + top, Math.Max(.65, scale), "#CCDCE4");
            return top;
        }
    }

    private void DrawRoadSpikes(DrawingContext dc, Func<double, double, Point> ground, LivingArcadeRoadView road,
        double lift, bool lethal)
    {
        var rows = road.Variant == 1 ? 2 : 1;
        var teeth = Math.Clamp((int)(road.Width / (lethal ? .075 : .041)), 2, lethal ? 4 : 6);
        for (var row = 0; row < rows; row++)
        {
            var step = 1d / (teeth + (rows == 2 ? .4 : 0));
            var depth = rows == 2 ? .27 + row * .46 : .55;
            var halfDepth = rows == 2 ? .18 : .31;
            for (var index = 0; index < teeth; index++)
            {
                var center = step * (index + .5 + row * .4);
                var lean = road.Variant == 2 ? (index % 2 == 0 ? -.22 : .22) : 0;
                var height = road.Variant == 2 ? (index % 2 == 0 ? .82 : 1.11) : 1;
                var point = ground(center + step * lean, depth - halfDepth * .75) - new Vector(0, lift * height);
                var south = ground(center, depth + halfDepth);
                var left = ground(center - step * .39, depth);
                var right = ground(center + step * .39, depth);
                RoadFace(dc, lethal ? "#9C2946" : "#946037", [left, ground(center, depth - halfDepth), right, south]);
                RoadFace(dc, lethal ? "#FF657D" : "#FFC574", [point, left, south]);
                RoadFace(dc, lethal ? "#D33054" : "#BD7439", [point, south, right]);
                Line(dc, point, south, Math.Max(.55, lift * .055), lethal ? "#FFE3E2" : "#FFE0A6");
            }
        }
    }

    private void RoadFace(DrawingContext dc, string color, Point[] corners) =>
        dc.DrawGeometry(Brush(color), null, Polygon(corners));
}
