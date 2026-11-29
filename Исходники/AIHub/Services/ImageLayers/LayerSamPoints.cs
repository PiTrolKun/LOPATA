using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.ImageLayers;

internal static class LayerSamPoints
{
    internal static OutputModelUse Model => LayerSamBatch.Model;

    internal static Task<bool> PrepareAsync(bool download, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken token)
    {
        var storage = new StorageSettingsStore().Read();
        var connections = new AppSettingsStore().LoadOrCreate().ModelDownloads?.MaximumParallelConnections ?? 0;
        return new LayerAnalysisPreparation(new(), storage, connections).PrepareSamPointsAsync(download, progress, token);
    }

    internal static Task<LayerMask[]> RunAsync(LayerSource source, int x, int y, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!source.Frame.Contains(x, y))
            throw new ArgumentOutOfRangeException(nameof(x), "The point is outside the image.");
        var pixel = checked(y * source.Width + x);
        if (source.Pixels[pixel * 4 + 3] == 0) return Task.FromResult<LayerMask[]>([]);

        return LayerSamBatch.RunWorkerAsync(new(), source, source.Frame, "point.json", JsonSerializer.Serialize(new[] { x, y }),
            (folder, ct) => ReadMasksAsync(source, pixel, folder, ct), token);
    }

    private static async Task<LayerMask[]> ReadMasksAsync(LayerSource source, int pixel, string folder, CancellationToken token)
    {
        var manifest = new FileInfo(Path.Combine(folder, "points-count.txt"));
        if (!manifest.Exists || manifest.Length != 1)
            throw new InvalidDataException("ImageLayers.RasterFailed");
        var countText = await File.ReadAllTextAsync(manifest.FullName, token);
        if (countText.Length != 1 || countText[0] is < '0' or > '3')
            throw new InvalidDataException("ImageLayers.RasterFailed");
        var masks = await LayerRasterBatch.ReadMasksAsync(source, source.Frame, folder, countText[0] - '0', token);
        if (masks.Any(mask => !mask[pixel])) throw new InvalidDataException("ImageLayers.RasterFailed");
        return masks;
    }
}
