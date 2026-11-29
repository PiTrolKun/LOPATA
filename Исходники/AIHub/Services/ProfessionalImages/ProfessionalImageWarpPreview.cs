namespace AIHub.Services.ProfessionalImages;

internal static class ProfessionalImageWarpPreview
{
    internal static byte[] RenderRegion(ProfessionalImageLayerMovement movement,
        ProfessionalImageTransform.WarpBuffer buffer, ProfessionalImageRegion dirty) => Render(movement, buffer, dirty, belowOnly: false);

    internal static byte[] RenderBelow(ProfessionalImageLayerMovement movement, ProfessionalImageTransform.WarpBuffer buffer) =>
        Render(movement, buffer, buffer.Layer.Position, belowOnly: true);

    private static byte[] Render(ProfessionalImageLayerMovement movement, ProfessionalImageTransform.WarpBuffer buffer,
        ProfessionalImageRegion dirty, bool belowOnly)
    {
        var pixels = new byte[checked(dirty.Width * dirty.Height * 4)];
        foreach (var entry in movement.BackToFront)
        {
            var isEdited = entry.Layer.Id == buffer.Layer.Layer.Id;
            if (isEdited && belowOnly) break;
            var input = isEdited ? buffer.Layer : entry;
            if (dirty.Intersect(isEdited ? input.Position : input.Content ?? input.Position) is not { } area) continue;
            var raster = input.Raster;
            var replacement = isEdited ? buffer.Coverage : null;
            var mask = isEdited ? null : entry.Replace;
            for (var y = area.Y; y < area.Y + area.Height; y++)
            {
                var source = (y - input.Position.Y) * raster.Width + area.X - input.Position.X;
                var dest = (y - dirty.Y) * dirty.Width + area.X - dirty.X;
                for (var column = 0; column < area.Width; column++, source++, dest++)
                {
                    var pixel = raster.Pixels.AsSpan(source * 4, 4);
                    var output = pixels.AsSpan(dest * 4, 4);
                    if (replacement is null && mask is null)
                        ProfessionalImageObjectPlacement.Blend(pixel, output);
                    else if (replacement is null ? mask![source] : replacement[source] == 255)
                        pixel.CopyTo(output);
                    else if (replacement is not null && replacement[source] != 0)
                        ProfessionalImageTransform.Mix(output, pixel, replacement[source] / 255d, output);
                }
            }
        }
        return pixels;
    }
}
