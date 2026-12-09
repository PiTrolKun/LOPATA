using System.IO;
using System.Text.Json;

namespace AIHub.Services;

/// <summary>One CPU encoder for the active literary project, with per-request files and query mode.</summary>
internal sealed class LiteraryEmbeddingWorker
{
    internal static LiteraryEmbeddingWorker Shared { get; } = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ResidentPythonWorker? _worker;
    private string? _project;
    private ModelStamp[]? _weights;

    private sealed record ModelStamp(string Path, long Bytes, DateTime Written);

    private LiteraryEmbeddingWorker() =>
        ApplicationBackgroundOperations.RegisterModel(this, owner => owner.RetireAsync());

    internal async Task<bool> TryRunAsync(string project, string policy, string input, string output,
        bool query, string logDirectory, Action<string> progress, CancellationToken token)
    {
        if (policy is not ("cpu" or "auto")) return false;
        var root = Path.GetFullPath(project);
        await _gate.WaitAsync(token);
        try
        {
            if (!string.Equals(_project, root, StringComparison.OrdinalIgnoreCase)) await CloseAsync();
            if (policy == "auto" && _worker is null) return false;
            var startupBudget = _worker is null ? 3 * LlamaDenseMemoryPolicy.GiB : 0;
            if (!ImageAnalysisHeavyResourcePlanningService.HasResidentHostBudget(startupBudget))
            {
                await CloseAsync();
                return false;
            }

            var model = GigaEmbeddingInstallation.ModelDirectory;
            var stamps = GigaEmbeddingInstallation.Files().Select(artifact =>
            {
                var file = new FileInfo(Path.Combine(model, artifact.Name));
                return new ModelStamp(file.FullName, file.Exists ? file.Length : -1, file.LastWriteTimeUtc);
            }).ToArray();
            if (_worker is not null && (!_worker.IsAlive || !_weights!.SequenceEqual(stamps))) await CloseAsync();
            if (_worker is null)
            {
                if (!await GigaEmbeddingInstallation.ModelReadyAsync(token)) return false;
                await ComponentLicenseGate.EnsureAsync([GigaEmbeddingInstallation.LicenseId, GigaEmbeddingInstallation.RuntimeLicenseId], token);
                var runtime = await ManagedPythonRuntime.ResolveAsync("cpu", token, log: progress);
                _worker = await ResidentPythonWorker.StartAsync(GigaEmbeddingInstallation.CreateStartInfo(runtime.Python,
                    [GigaEmbeddingInstallation.Script, "--model", model, "--device", "cpu", "--serve"]), "Literary.Giga", token);
                _project = root;
                _weights = stamps;
            }

            if (!Directory.Exists(Path.GetDirectoryName(logDirectory))) throw new DirectoryNotFoundException("Project embedding data disappeared.");
            Directory.CreateDirectory(logDirectory);
            var pid = _worker.Pid;
            var logPath = Path.Combine(logDirectory, $"resident-{pid}-{Guid.NewGuid():N}.log");
            using var log = new StreamWriter(logPath);
            log.WriteLine(JsonSerializer.Serialize(new { pid, device = "cpu", query, project = root }));
            await _worker.RunAsync(new { input, output, query }, line => { log.WriteLine(line); progress(line); }, token);
            OwnedProcessRegistry.Log("resident_request_complete", "Literary.Giga", pid, query ? "query" : "index");
            return true;
        }
        catch (OperationCanceledException) { await CloseAsync(); throw; }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            await CloseAsync();
            OwnedProcessRegistry.Log("resident_fallback", "Literary.Giga", detail: error.Message);
            return false;
        }
        finally { _gate.Release(); }
    }

    internal async Task RetireAsync(string? project = null)
    {
        await _gate.WaitAsync();
        try
        {
            if (project is null || string.Equals(_project, Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase))
                await CloseAsync();
        }
        finally { _gate.Release(); }
    }

    private async Task CloseAsync()
    {
        var worker = _worker;
        _worker = null;
        _project = null;
        _weights = null;
        if (worker is not null) await worker.DisposeAsync();
    }
}
