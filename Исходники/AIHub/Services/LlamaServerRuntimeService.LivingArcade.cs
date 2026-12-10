using System.Diagnostics;
using System.IO;

namespace AIHub.Services;

public sealed partial class LlamaServerRuntimeService
{
    // A failed level stage is resumed explicitly, never silently repeated after native failure.
    private bool _disableAutomaticInferenceRetry;
    internal void ConfigurePrivateNoRetry() => _disableAutomaticInferenceRetry = true;

    private string? _arcadeVisionProjector;
    private long ArcadeVisionMemoryAllowance => _arcadeVisionProjector is null
        ? 0 : new FileInfo(_arcadeVisionProjector).Length + 512L * 1024 * 1024;

    internal void ConfigureArcadeVision(string projector) => _arcadeVisionProjector = projector;

    internal Task RetireArcadeVisionAsync() => ModelProcessRetirement.StopAsync(_process, Stop);

    private void AddArcadeVisionArguments(ProcessStartInfo start)
    {
        if (_arcadeVisionProjector is null) return;
        foreach (var argument in new[] { "--mmproj", _arcadeVisionProjector, "--offline",
            "--image-max-tokens", "512", "--cache-ram", "0", "--fit", "off", "--no-context-shift" })
            AddArgument(start, argument);
    }
}
