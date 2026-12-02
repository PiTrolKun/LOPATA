using AIHub.Models;
using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    private static LayerSource FitSceneObject(LayerSource raster, ProfessionalImageRegion area)
    {
        var bounds = LayerMask.Build(raster.Width * raster.Height, bits =>
        {
            for (var index = 0; index < bits.Length; index++) bits[index] = raster.Pixels[index * 4 + 3] >= 32;
        }).Bounds(raster.Width);
        if (bounds.IsEmpty) throw new BackgroundOperationFailedException("ProfessionalImage.TransparencyMissing");

        var croppedPixels = new byte[checked(bounds.Width * bounds.Height * 4)];
        var croppedStride = bounds.Width * 4;
        for (var row = 0; row < bounds.Height; row++)
        {
            var source = ((bounds.Y + row) * raster.Width + bounds.X) * 4;
            raster.Pixels.AsSpan(source, croppedStride).CopyTo(croppedPixels.AsSpan(row * croppedStride, croppedStride));
        }
        var cropped = new LayerSource(raster.Name, [], bounds.Width, bounds.Height, croppedPixels);
        var scale = Math.Min(area.Width / (double)bounds.Width, area.Height / (double)bounds.Height);
        var width = Math.Clamp((int)Math.Round(bounds.Width * scale), 1, area.Width);
        var height = Math.Clamp((int)Math.Round(bounds.Height * scale), 1, area.Height);
        var target = new ProfessionalImageRegion((area.Width - width) / 2, (area.Height - height) / 2, width, height);
        var fitted = ProfessionalImageTransform.Rasterize(cropped, null, target, 0, area.Width, area.Height).Raster;
        var pixels = new byte[checked(area.Width * area.Height * 4)];
        DrawLayer(pixels, area.Width, fitted, target.X, target.Y);
        for (var alpha = 3; alpha < pixels.Length; alpha += 4)
            if (pixels[alpha] >= 32) return new(raster.Name, [], area.Width, area.Height, pixels);
        throw new BackgroundOperationFailedException("ProfessionalImage.TransparencyMissing");
    }
}
