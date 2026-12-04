using System.Drawing;

namespace AIHub.Services.ImageLayers;

internal static class LayerWorkspace
{
    internal static long Pixels(Rectangle area) => (long)area.Width * area.Height;

    internal static ManagedTemporaryWorkspace Create(Rectangle area, int masks, long extraBytes = 0)
    {
        var pixels = Pixels(area);
        // Raw RGBA with room for PNG overhead, packed masks and small worker inputs.
        return ManagedTemporaryWorkspace.Create("ImageLayers",
            checked(pixels * 5 + (pixels + 7) / 8 * masks + extraBytes + 4L * 1024 * 1024));
    }
}
