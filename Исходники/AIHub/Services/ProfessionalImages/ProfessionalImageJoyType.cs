using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.ProfessionalImages;

internal static partial class ProfessionalImageJoyType
{
    internal const string ModelId = "jdh-algo/JoyType-v1-1M";
    internal const string ModelRevision = "6cfa61d973a5cef43ab6f88ed34dbe935c368bc2";
    internal const string Filtered = "ProfessionalImage.TextFiltered";
    private const string Component = "model.joytype-v1-1m";
    private const string OverlayRevision = "cp312-1";
    private static string Tools => Path.Combine(AppContext.BaseDirectory, "Tools", "JoyType");
    internal static string ModelDirectory => Path.Combine(AppDataPaths.ComponentModelsDirectory, Component, ModelRevision);
    internal static string OverlayDirectory => Path.Combine(AppDataPaths.ComponentLibrariesDirectory, "joytype-python", OverlayRevision);
    internal static bool IsPrepared => File.Exists(Path.Combine(ModelDirectory, "model_index.json")) &&
        File.Exists(Path.Combine(OverlayDirectory, "files.json"));

    internal static async Task<IReadOnlyDictionary<string, string>> RunAsync(string folder, CancellationToken token)
    {
        if (!IsPrepared) throw new BackgroundOperationWaitingException("ProfessionalImage.TextComponents");
        await ComponentLicenseGate.EnsureAsync([Component, OverlayComponent], token);
        var model = await ReadManifestAsync(Path.Combine(Tools, "model-files.json"), token);
        var overlay = await ReadManifestAsync(Path.Combine(OverlayDirectory, "files.json"), token);
        await RuntimeFileAudit.VerifyAsync(Component, ModelDirectory, ModelRevision, model, token);
        await RuntimeFileAudit.VerifyAsync("runtime.joytype-python", OverlayDirectory, OverlayRevision, overlay, token);

        await ApplicationBackgroundOperations.RetireModelsAsync();
        var runtime = await ManagedPythonRuntime.ResolveAsync("auto", token, requireReliableGpuProbe: true);
        var start = new ProcessStartInfo(runtime.Python)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = folder
        };
        foreach (var argument in new[] { "-B", Path.Combine(Tools, "worker.py"), folder, ModelDirectory, OverlayDirectory, runtime.Device })
            start.ArgumentList.Add(argument);
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.StandardOutputEncoding = start.StandardErrorEncoding = System.Text.Encoding.UTF8;
        token.ThrowIfCancellationRequested();
        using var process = OwnedProcessRegistry.Shared.Start(start, Component);
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            await OwnedProcessRegistry.Shared.StopAndWaitAsync(process.Id);
            await Task.WhenAll(output, errors);
            throw;
        }
        var diagnostic = await errors;
        await output;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            OwnedProcessRegistry.Log("request_failed", Component, process.Id,
                $"exit={process.ExitCode}; {diagnostic[^Math.Min(diagnostic.Length, 2400)..]}");
            throw new BackgroundOperationFailedException(process.ExitCode == 23 ? Filtered : "ProfessionalImage.TextModelFailed");
        }
        return new Dictionary<string, string>
        {
            [Component] = ModelRevision, ["runtime.joytype-python"] = RuntimeFileAudit.Revision(OverlayRevision, overlay),
            [runtime.Entry.Id] = runtime.Entry.Version
        };
    }

    private static async Task<PinnedTreeFile[]> ReadManifestAsync(string path, CancellationToken token)
    {
        Lopata.Updates.SafeUpdatePath.RejectLinks(path);
        await using var contents = File.OpenRead(path);
        if (contents.Length is <= 0 or > 4_000_000) throw new InvalidDataException("ProfessionalImage.TextComponents");
        return await JsonSerializer.DeserializeAsync<PinnedTreeFile[]>(contents, cancellationToken: token)
            ?? throw new InvalidDataException("ProfessionalImage.TextComponents");
    }
}
