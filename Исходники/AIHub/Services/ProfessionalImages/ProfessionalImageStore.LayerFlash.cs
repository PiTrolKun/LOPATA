using System.Windows.Media.Imaging;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    internal BitmapSource? ReadLayerFlash(ProfessionalImageProject project, ProfessionalImageVersion version, string id,
        byte red, byte green, byte blue, CancellationToken token)
    {
        var layer = ProfessionalImageLayerTree.Entries(LayersFor(version)).FirstOrDefault(entry => entry.Layer.Id == id)?.Layer;
        if (layer is null) return null;
        var pixels = new byte[checked(version.Width * version.Height * 4)];
        var visible = false;
        AddLayer(layer);
        return visible ? MakeBitmap(version.Width, version.Height, pixels) : null;

        void AddLayer(ProfessionalImageLayer node)
        {
            token.ThrowIfCancellationRequested();
            if (node.Children is { } children)
            {
                foreach (var child in children)
                    if (child.Visible) AddLayer(child);
                return;
            }
            var asset = node.Asset!;
            var raster = node.Replace is null ? ReadAsset(project, asset) : null;
            var mask = node.Replace is { } region ? ReadMask(project, region, asset.Width, asset.Height) : null;
            var coverage = node.Replace ?? new ProfessionalImageRegion(0, 0, asset.Width, asset.Height);
            var x0 = node.X - version.OriginX;
            var y0 = node.Y - version.OriginY;
            for (var y = coverage.Y; y < coverage.Y + coverage.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                var index = y * asset.Width + coverage.X;
                var dest = ((y + y0) * version.Width + x0 + coverage.X) * 4;
                for (var x = 0; x < coverage.Width; x++, index++, dest += 4)
                {
                    var alpha = mask is null ? raster!.Pixels[index * 4 + 3] : mask[index] ? (byte)255 : (byte)0;
                    if (alpha <= pixels[dest + 3]) continue;
                    pixels[dest] = blue;
                    pixels[dest + 1] = green;
                    pixels[dest + 2] = red;
                    pixels[dest + 3] = alpha;
                    visible = true;
                }
            }
        }
    }
}
