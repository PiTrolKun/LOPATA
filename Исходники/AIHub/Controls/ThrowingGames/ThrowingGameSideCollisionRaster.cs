using System.Windows;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal static class ThrowingGameSideCollisionRaster
{
    internal static Int32Rect Stroke(byte[] mask, int width, int height, Point start, Point end, int diameter, bool erase)
    {
        var radius = diameter / 2d;
        var radiusSquared = radius * radius;
        var left = Math.Max(0, (int)Math.Floor(Math.Min(start.X, end.X) - radius));
        var top = Math.Max(0, (int)Math.Floor(Math.Min(start.Y, end.Y) - radius));
        var right = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(start.X, end.X) + radius));
        var bottom = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(start.Y, end.Y) + radius));
        var direction = end - start;
        var lengthSquared = direction.LengthSquared;
        var value = erase ? (byte)0 : (byte)1;
        var firstX = width;
        var firstY = height;
        var lastX = -1;
        var lastY = -1;

        for (var y = top; y <= bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                var index = y * width + x;
                if (mask[index] == value) continue;
                var offsetX = x - start.X;
                var offsetY = y - start.Y;
                var along = lengthSquared == 0 ? 0 : Math.Clamp((offsetX * direction.X + offsetY * direction.Y) / lengthSquared, 0, 1);
                var dx = offsetX - along * direction.X;
                var dy = offsetY - along * direction.Y;
                if (dx * dx + dy * dy > radiusSquared) continue;

                mask[index] = value;
                firstX = Math.Min(firstX, x);
                firstY = Math.Min(firstY, y);
                lastX = Math.Max(lastX, x);
                lastY = Math.Max(lastY, y);
            }
        }

        return lastX < 0 ? Int32Rect.Empty : new(firstX, firstY, lastX - firstX + 1, lastY - firstY + 1);
    }
}
