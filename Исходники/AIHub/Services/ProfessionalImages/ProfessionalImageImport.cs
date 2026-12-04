using System.IO;
using AIHub.Models;
using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal static class ProfessionalImageImport
{
    private static readonly string[] NativeExtensions = [".png", ".jpg", ".jpeg", ".jpe", ".webp", ".bmp", ".gif", ".ico", ".svg"];

    internal static async Task<string> FilterAsync(string label, ImageUtilityProcessor processor, CancellationToken token)
    {
        var extensions = NativeExtensions.AsEnumerable();
        if (processor.IsAvailable)
        {
            try { extensions = extensions.Concat(await processor.ReadableExtensionsAsync(token)); }
            catch (ImageUtilityException error)
            { OwnedProcessRegistry.Log("image_import_format_discovery_failed", "ProfessionalImages", detail: error.GetType().Name); }
        }
        return label + "|" + string.Join(';', extensions.Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).Select(extension => "*" + extension));
    }

    internal static async Task<LayerSource> ReadAsync(string path, ImageUtilityProcessor processor, CancellationToken token)
    {
        byte[] bytes;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
        {
            if (stream.Length is <= 0 or > LayerSource.MaxInputBytes) throw new InvalidDataException("ImageLayers.InvalidImage");
            bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, token);
        }

        var name = Path.GetFileName(path);
        try { return await Task.Run(() => LayerSource.Load(name, bytes), token); }
        catch (InvalidDataException) when (processor.IsAvailable && ImageUtilitySources.SupportedExtensions.Contains(Path.GetExtension(name)))
        { return await processor.DecodeEditorImageAsync(name, bytes, token); }
    }
}
