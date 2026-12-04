using System.IO;
using AIHub.Models;
using AIHub.Services.ImageLayers;

namespace AIHub.Services;

public sealed partial class ImageUtilityProcessor
{
    internal async Task<IReadOnlySet<string>> ReadableExtensionsAsync(CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        var formats = ImageUtilityFormats.ReadableCoders(await RunAsync(["-list", "format"], token));
        return ImageUtilitySources.SupportedExtensions.Where(extension => formats.Contains(Decoder(extension)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string Decoder(string extension) => extension.ToLowerInvariant() switch
    {
        ".jpg" or ".jpe" => "JPEG",
        ".tif" => "TIFF",
        ".heif" => "HEIC",
        ".jpc" => "J2K",
        ".fit" or ".fts" => "FITS",
        ".ff" => "FARBFELD",
        _ => extension.TrimStart('.')
    };

    internal async Task<LayerSource> DecodeEditorImageAsync(string name, byte[] input, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        var extension = Path.GetExtension(name);
        if (!ImageUtilitySources.SupportedExtensions.Contains(extension) || input.Length is 0 or > LayerSource.MaxInputBytes)
            throw new InvalidDataException("ImageLayers.InvalidImage");
        var scratch = Path.Combine(ManagedWorkStorage.Current.ScratchRoot("ImageUtility"), "editor-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var source = Path.Combine(scratch, "source" + extension.ToLowerInvariant());
        var output = Path.Combine(scratch, "normalized.png");
        try
        {
            await File.WriteAllBytesAsync(source, input, token);
            var first = source + "[0]";
            var info = await InspectControlledPathAsync(first, token);
            if (info.Width < 2 || info.Height < 2 || (long)info.Width * info.Height > LayerSource.MaxPixels)
                throw new InvalidDataException("ImageLayers.InvalidImage");
            await RunAsync([first, "-auto-orient", "-colorspace", "sRGB", "-depth", "8", "PNG32:" + output], token);
            if (new FileInfo(output).Length > LayerSource.MaxInputBytes) throw new InvalidDataException("ImageLayers.InvalidImage");
            return LayerSource.Load(name, await File.ReadAllBytesAsync(output, token));
        }
        finally
        {
            File.Delete(source);
            File.Delete(output);
            Directory.Delete(scratch);
        }
    }
}
