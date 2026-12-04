using System.Drawing;
using System.IO;
using System.Text.Json;

namespace AIHub.Services.ImageLayers;

internal static class LayerSamBatch
{
    internal static OutputModelUse Model => new(ManagedModelCatalog.ImageLayerSam2Id, ManagedModelCatalog.ImageLayerSam2Name,
        ManagedModelCatalog.ImageLayerSam2Revision, "pixel segmentation");

    internal static Task<LayerMask[]> RunAsync(ManagedModelLibraryStore library, LayerSource source, Rectangle area,
        LayerMap[] targets, CancellationToken token) =>
        RunWorkerAsync(library, source, area, "boxes.json", JsonSerializer.Serialize(targets.Select(target => target.Box)),
            (folder, ct) => LayerRasterBatch.ReadMasksAsync(source, area, folder, targets.Length, ct), token, targets.Length);

    internal static async Task<LayerMask[]> RunWorkerAsync(ManagedModelLibraryStore library, LayerSource source, Rectangle area,
        string inputName, string input, Func<string, CancellationToken, Task<LayerMask[]>> readMasks, CancellationToken token,
        int maskCount = 3)
    {
        using var audit = ComponentAudit.CaptureOperation();
        var model = await ManagedModelRuntimeAudit.VerifyAsync(library, ManagedModelCatalog.ImageLayerSam2Id, token);
        var runtime = await ManagedPythonRuntime.ResolveAsync("cpu", token, probeCpuWithTorch: false);
        using var worker = typeof(LayerSamBatch).Assembly.GetManifestResourceStream("AIHub.ImageLayers.Sam2")
            ?? throw new InvalidOperationException("ImageLayers.Components");
        using var reader = new StreamReader(worker);
        var code = await reader.ReadToEndAsync(token);
        using var workspace = LayerWorkspace.Create(area, maskCount, input.Length * 4L);
        var folder = workspace.Path;
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "source.png"), source.Encode(area, forModel: false), token);
            await File.WriteAllTextAsync(Path.Combine(folder, inputName), input, token);
            await LayerRasterRuntime.RunAsync(runtime.Python, folder, code, [folder, model.InstallDirectory], token, "ImageLayers.Sam2");
            return await readMasks(folder, token);
        }
    }
}
