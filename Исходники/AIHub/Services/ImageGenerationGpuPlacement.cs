using System.Text.RegularExpressions;

namespace AIHub.Services;

internal enum ImageGenerationGpuPlacement
{
    Unknown,
    Vram,
    Hybrid,
    GpuUnavailable,
    MemoryUnavailable
}

internal static partial class ImageGenerationPlacementLog
{
    // Format emitted by the auto-fit planner in the pinned sd.cpp build.
    [GeneratedRegex("""auto-fit: --backend "([^"]+)"(?: --params-backend "([^"]+)")?""",
        RegexOptions.CultureInvariant)]
    private static partial Regex Plan();

    internal static ImageGenerationGpuPlacement Read(string line)
    {
        if (line.Contains("auto-fit: no GPU devices", StringComparison.Ordinal))
            return ImageGenerationGpuPlacement.GpuUnavailable;
        if (line.Contains("auto-fit: no GPU memory budget available", StringComparison.Ordinal))
            return ImageGenerationGpuPlacement.MemoryUnavailable;

        var plan = Plan().Match(line);
        if (!plan.Success) return ImageGenerationGpuPlacement.Unknown;

        static IEnumerable<string> Devices(string assignment) => assignment
            .Split([',', '&'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part[(part.IndexOf('=') + 1)..]);

        var compute = Devices(plan.Groups[1].Value).ToArray();
        if (compute.Length == 0 || compute.All(device => device is "cpu" or "(default)")
            || plan.Groups[1].Value.Split(',').Any(part => part.Trim() == "diffusion=cpu"))
            return ImageGenerationGpuPlacement.GpuUnavailable;

        var parameters = Devices(plan.Groups[2].Value).ToArray();
        if (parameters.Contains("disk")) return ImageGenerationGpuPlacement.MemoryUnavailable;
        return parameters.Contains("cpu") || compute.Contains("cpu")
            ? ImageGenerationGpuPlacement.Hybrid : ImageGenerationGpuPlacement.Vram;
    }
}

internal sealed partial class ImageGenerationPlacementMonitor
{
    private ImageGenerationGpuPlacement _legacyPlacement;
    private ImageGenerationGpuPlacement _graphFailure;
    private bool _gpuDenoiser;
    private bool _usesCpu;

    [GeneratedRegex(@"\b(load_dit|load_text_encoder|load_vae): [\d.]+ MiB params, compute ([^,]+), params (.+?) --- run_plan\.cpp:\d+",
        RegexOptions.CultureInvariant)]
    private static partial Regex GraphModel();

    internal ImageGenerationGpuPlacement Placement
    {
        get
        {
            if (_graphFailure != ImageGenerationGpuPlacement.Unknown) return _graphFailure;
            if (!_gpuDenoiser) return _legacyPlacement;
            return _usesCpu ? ImageGenerationGpuPlacement.Hybrid : ImageGenerationGpuPlacement.Vram;
        }
    }

    internal void Observe(string line)
    {
        if (line.Contains("auto-fit:", StringComparison.Ordinal))
        {
            var placement = ImageGenerationPlacementLog.Read(line);
            if (placement != ImageGenerationGpuPlacement.Unknown) _legacyPlacement = placement;
            return;
        }
        // The graph runtime prints a new plan for each request, including requests on a warm server.
        if (line.Contains("auto-fit plan:", StringComparison.Ordinal) && line.Contains("run_plan.cpp:", StringComparison.Ordinal))
        {
            _legacyPlacement = _graphFailure = ImageGenerationGpuPlacement.Unknown;
            _gpuDenoiser = _usesCpu = false;
            return;
        }
        if (!line.Contains("MiB params, compute", StringComparison.Ordinal)) return;
        var model = GraphModel().Match(line);
        if (!model.Success) return;

        var compute = model.Groups[2].Value.Trim();
        var parameters = model.Groups[3].Value.Trim();
        var denoiser = model.Groups[1].Value == "load_dit";
        if (parameters.Equals("disk", StringComparison.OrdinalIgnoreCase))
            _graphFailure = ImageGenerationGpuPlacement.MemoryUnavailable;
        if (denoiser && IsCpu(compute))
            _graphFailure = ImageGenerationGpuPlacement.GpuUnavailable;
        _usesCpu |= IsCpu(compute) || IsCpu(parameters);
        if (denoiser && IsGpu(compute) && (IsGpu(parameters) || IsCpu(parameters))) _gpuDenoiser = true;
    }

    private static bool IsCpu(string backend) => backend.StartsWith("cpu", StringComparison.OrdinalIgnoreCase);
    private static bool IsGpu(string backend) => backend.StartsWith("Vulkan", StringComparison.OrdinalIgnoreCase)
        || backend.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase);
}
