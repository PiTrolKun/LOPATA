using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services.SongClip;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services;

public sealed partial class ImageUtilityAiService
{
    private sealed record KandinskyWorker(string Python, string[] Arguments);

    private async Task<KandinskyWorker> PrepareKandinskyAsync(IReadOnlyList<ManagedModelArtifactCard> cards,
        CancellationToken token, bool installing = false)
    {
        await ComponentLicenseGate.EnsureAsync(cards.Select(card => card.ModelArtifactId).ToArray(), token);
        var model = cards.Single(card => card.ModelArtifactId == ImageUtilityAiCatalog.Kandinsky);
        var runtime = cards.Single(card => card.ModelArtifactId == KandinskyVsr.RuntimeId);
        var torch = cards.Single(card => card.ModelArtifactId == SongClipDenoComponents.SolTorchId);
        await ManagedModelRuntimeAudit.VerifyAsync(_store, model.ModelArtifactId, token);
        string pythonRoot;
        try { pythonRoot = await UpscaleRuntime.PrepareAsync(runtime, token); }
        catch (Exception error) when (installing && error is IOException or InvalidDataException)
        { pythonRoot = await UpscaleRuntime.PrepareAsync(runtime, token, reinstall: true); }
        var torchRoot = await SongClipDenoComponents.PrepareKandinskyTorchAsync(torch, token);
        var tools = Path.Combine(AppContext.BaseDirectory, "Tools");
        const string worker = "image-utility-kandinsky.py";
        using var resource = typeof(ImageUtilityAiService).Assembly.GetManifestResourceStream("AIHub.ImageUtility.KandinskyWorker")
            ?? throw new InvalidDataException("Kandinsky ImageSR worker manifest is missing.");
        await RuntimeFileAudit.VerifyAsync("ImageUtility.Kandinsky.Adapter", tools, ApplicationBuildVersion.Value,
            [new(worker, resource.Length, Convert.ToHexString(SHA256.HashData(resource)).ToLowerInvariant())], token);
        return new(RuntimeFileAudit.Contained(pythonRoot, "Python/python.exe"),
            [Path.Combine(tools, worker), "--dependencies", Path.Combine(pythonRoot, "Lib", "site-packages"),
             "--torch", torchRoot, "--models", model.InstallDirectory, "--wheel",
             RuntimeFileAudit.Contained(model.InstallDirectory, model.Files.Single(file => file.Purpose == "image-sr-wheel").RelativePath)]);
    }

    private async Task CheckKandinskyAsync(IReadOnlyList<ManagedModelArtifactCard> cards, CancellationToken token, bool installing = false)
    {
        var worker = await PrepareKandinskyAsync(cards, token, installing);
        await RunKandinskyAsync(worker, ["--check"], null, token);
    }

    private async Task ProcessKandinskyAsync(IReadOnlyList<ManagedModelArtifactCard> cards, string inputPath, string outputPath,
        IReadOnlyDictionary<string, string> parameters, IProgress<ImageUtilityProgress>? progress, CancellationToken token)
    {
        var width = Number(parameters, "target-width", 0, 1, 32768);
        var height = Number(parameters, "target-height", 0, 1, 32768);
        var creativity = Number(parameters, "creativity", 4, 0, 8);
        progress?.Report(new("ImageUtility.Ai.Loading"));
        var worker = await PrepareKandinskyAsync(cards, token);
        await RunKandinskyAsync(worker,
            ["--input", inputPath, "--output", outputPath, "--width", width.ToString(CultureInfo.InvariantCulture),
             "--height", height.ToString(CultureInfo.InvariantCulture), "--creativity", creativity.ToString(CultureInfo.InvariantCulture)], progress, token);
        if (!File.Exists(outputPath) || new FileInfo(outputPath).Length == 0)
            throw new ImageUtilityException("ImageUtility.Error.NoResult", retryable: true);
        progress?.Report(new("ImageUtility.Ai.Processing", Fraction: 1));
    }

    private static async Task RunKandinskyAsync(KandinskyWorker worker, string[] arguments,
        IProgress<ImageUtilityProgress>? progress, CancellationToken token)
    {
        try { await RunAsync(worker.Python, worker.Arguments.Concat(arguments), progress, token, "Kandinsky ImageSR 2.0", "cuda"); }
        catch (ImageUtilityException error) when (error.Message.Contains("ImageUtility.Ai.KandinskyGpuRequired", StringComparison.Ordinal))
        { throw new ImageUtilityException("ImageUtility.Ai.KandinskyGpuRequired"); }
    }
}
