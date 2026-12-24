using System.IO;
using AIHub.Models;

namespace AIHub.Services;

public sealed partial class ImageUtilityAiService
{
    private string RealismRoot => _storageRoot ?? ImageUtilityAiCatalog.StorageRoot;
    private ImageGenerationInstallation RealismInstallation() =>
        new(_store) { MaximumParallelConnections = MaximumParallelConnections };

    // Keep the worker warm only for the current queue. A pause releases its GPU memory.
    private readonly AsyncLocal<(ImageGenerationResident Resident, IReadOnlyList<ManagedModelArtifactCard> Cards)?> _batch = new();

    internal async Task RunBatchAsync(ImageUtilityQueue queue, ImageUtilityJob job,
        IProgress<ImageUtilityProgress>? progress, CancellationToken token)
    {
        if (job.Options.FormatOnly || !IdeogramSession.Supports(job.Options.MethodId))
        {
            await queue.RunAsync(job, progress, token);
            return;
        }
        using var installation = RealismInstallation();
        var cards = await installation.PrepareAsync(RealismRoot, job.Options.MethodId, false, null, token);
        await using var resident = new ImageGenerationResident();
        try
        {
            _batch.Value = (resident, cards);
            await queue.RunAsync(job, progress, token);
        }
        finally
        {
            _batch.Value = null;
        }
    }

    internal ImageGenerationRequest RealismRequest(string input, string output,
        IReadOnlyDictionary<string, string> parameters)
    {
        var w = Number(parameters, "target-width", 1024, 1, int.MaxValue);
        var h = Number(parameters, "target-height", 1024, 1, int.MaxValue);
        if (Math.Max(w, h) > 6L * Math.Min(w, h))
            throw new ImageUtilityException("ImageUtility.Ai.RealismAspect");
        var size = IdeogramSizes.Fit(w, h, Math.Max(w, h));
        var prompt = parameters.GetValueOrDefault("prompt")?.Trim();
        if (string.IsNullOrEmpty(prompt))
            prompt = "Recreate the reference image faithfully. Preserve composition, subjects, colors and all lettering. Refine fine details.";
        var request = new ImageGenerationRequest(Guid.NewGuid().ToString("N"), IdeogramSession.ModelId,
            prompt, size.Width, size.Height, [Random.Shared.NextInt64(int.MaxValue)],
            RealismRoot, Path.GetDirectoryName(Path.GetFullPath(output))!)
        {
            ReferenceImages = [Path.GetFullPath(input)], EngineSetId = EngineSetSelection.ActiveId,
            SubmittedAt = DateTimeOffset.UtcNow
        };
        ImageGenerationCatalog.Validate(request);
        return request;
    }

    private async Task RedrawAsync(string input, string output, IReadOnlyDictionary<string, string> parameters,
        IProgress<ImageUtilityProgress>? progress, CancellationToken token)
    {
        var request = RealismRequest(input, output, parameters);
        progress?.Report(new("ImageUtility.Ai.Loading"));
        var batch = _batch.Value;
        using var installation = RealismInstallation();
        var cards = batch?.Cards ?? await installation.PrepareAsync(RealismRoot, request.ModelId, false, null, token);
        var steps = ImageGenerationCatalog.Get(request.ModelId).Steps;
        var worker = new ImageGenerationNativeWorker(null, batch?.Resident, ideogramProgress: (_, step) =>
            progress?.Report(new("ImageUtility.Ai.RealismStep", [request.Width, request.Height, step, steps],
                Fraction: (double)step / steps)));
        await worker.GenerateWithReceiptAsync(request, 0, cards, "", output, token);
        if (!ImageGenerationRuntime.IsValidImage(output, request))
            throw new ImageUtilityException("ImageUtility.Error.NoResult");
    }
}
