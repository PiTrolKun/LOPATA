using System.IO;
using System.Net.Http;
using System.Text.Json;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

public sealed record EngineSetStartupProgress(string Id, int CheckedFiles, int TotalFiles, bool CheckingIntegrity)
{
    public int Percent => TotalFiles == 0 ? 0 : 80 * CheckedFiles / TotalFiles;
}

/// <summary>Verified optional components and durable user choice, separate from the application update manifest.</summary>
public sealed partial class EngineSetService
{
    private static readonly Lazy<EngineSetService> Default = new(CreateDefault);
    public static EngineSetService Shared => Default.Value;
    private readonly EngineSetCatalog _catalog;
    private readonly string _statePath, _installedRoot, _bundledRoot, _cacheRoot;
    private readonly HttpClient _http;
    private readonly Func<bool> _isBusy;
    private readonly Func<IReadOnlyCollection<string>> _requiredCapabilities;
    private readonly IReadOnlyDictionary<string, string> _legacyDirectories;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private EngineSetState? _state;

    public EngineSetService(EngineSetCatalog catalog, IReadOnlyDictionary<string, string> trustedKeys,
        string statePath, string installedRoot, string bundledRoot, HttpClient http,
        Func<bool>? isBusy = null, Func<IReadOnlyCollection<string>>? requiredCapabilities = null,
        IReadOnlyDictionary<string, string>? legacyDirectories = null)
    {
        catalog.Validate(trustedKeys);
        _catalog = catalog; _statePath = Path.GetFullPath(statePath);
        _installedRoot = Path.GetFullPath(installedRoot); _bundledRoot = Path.GetFullPath(bundledRoot);
        _cacheRoot = Path.Combine(Path.GetDirectoryName(_statePath)!, "EngineSetDownloads");
        _http = http; _isBusy = isBusy ?? (() => false);
        _requiredCapabilities = requiredCapabilities ?? (() => []);
        _legacyDirectories = legacyDirectories ?? new Dictionary<string, string>();
    }

    public IReadOnlyList<EngineSetDefinition> GetCatalog() => _catalog.Sets.ToArray();
    public EngineSetState GetState() => _state ?? throw new InvalidOperationException("Initialize engine sets first.");
    public Task InitializeAsync(CancellationToken ct = default, IProgress<EngineSetStartupProgress>? progress = null) =>
        InitializeAsync(ct, progress, forRun: false);

    public Task InitializeForRunAsync(CancellationToken ct = default, IProgress<EngineSetStartupProgress>? progress = null) =>
        InitializeAsync(ct, progress, forRun: true);

    private async Task InitializeAsync(CancellationToken ct, IProgress<EngineSetStartupProgress>? progress, bool forRun)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await _gate.WaitAsync(ct);
        try
        {
            var first = _state is null;
            if (!first && !forRun) return;
            if (first)
            {
                if (!File.Exists(_statePath))
                {
                    var legacy = _catalog.Sets.SingleOrDefault(s => s.Id == "001");
                    if (legacy is not null && _legacyDirectories.Count > 0) await MigrateLegacyAsync(legacy, ct);
                    if (!File.Exists(_statePath)) Save(new(_catalog.RecommendedId));
                }
                _state ??= EngineSetSelection.ReadChoice(_statePath, _catalog);
                EngineSetSelection.Publish(_state.ActiveId, _catalog.RecommendedId);
            }
            var id = GetState().ActiveId;
            var verified = await VerifyAsync(Find(id), ct, progress);
            ct.ThrowIfCancellationRequested();
            // Settings can list and repair a damaged set. Starting work requires the very same verified selection.
            if (forRun && (!verified || id != EngineSetSelection.ActiveId ||
                id != EngineSetSelection.ReadChoice(_statePath, _catalog).ActiveId))
                throw new InvalidDataException("The selected engine set is unavailable or changed: " + id);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<string>> GetInstalledAsync(CancellationToken ct = default)
    {
        using var audit = ComponentAudit.CaptureOperation();
        var result = new List<string>();
        foreach (var set in _catalog.Sets) if (await VerifyAsync(set, ct)) result.Add(set.Id);
        return result;
    }
    public async Task<EngineSetDefinition?> GetOfferAsync(CancellationToken ct = default)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await InitializeAsync(ct);
        var state = GetState();
        var recommended = Find(_catalog.RecommendedId);
        return state.ActiveId != recommended.Id && state.DeclinedRecommendation != recommended.Id
            && await VerifyAsync(recommended, ct) ? recommended : null;
    }
    public async Task ActivateAsync(string id, CancellationToken ct = default)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await InitializeAsync(ct);
        await _gate.WaitAsync(ct);
        try
        {
            if (_isBusy()) throw new InvalidOperationException("An operation still owns its engine set.");
            var set = Find(id);
            var missing = _requiredCapabilities().Except(set.SupportedCapabilities, StringComparer.Ordinal).ToArray();
            if (missing.Length > 0) throw new InvalidDataException("The selected set does not support: " + string.Join(", ", missing));
            var verified = await VerifyAsync(set, ct);
            ct.ThrowIfCancellationRequested();
            if (!verified) throw new InvalidDataException("The selected engine set is missing or damaged. Download it again.");
            if (_isBusy()) throw new InvalidOperationException("An operation started before the switch completed.");
            ct.ThrowIfCancellationRequested();
            Save(GetState() with { ActiveId = id, ManualSelection = true,
                DeclinedRecommendation = id == _catalog.RecommendedId ? id : GetState().DeclinedRecommendation });
            EngineSetSelection.Publish(id, _catalog.RecommendedId);
        }
        finally { _gate.Release(); }
    }
    public void Decline(string id)
    {
        _ = Find(id);
        _gate.Wait();
        try { Save(GetState() with { DeclinedRecommendation = id }); }
        finally { _gate.Release(); }
    }
    private EngineSetDefinition Find(string id) => _catalog.Sets.SingleOrDefault(s => s.Id == id)
        ?? throw new InvalidDataException("Unknown engine set: " + id);
    private async Task<bool> VerifyAsync(EngineSetDefinition set, CancellationToken ct,
        IProgress<EngineSetStartupProgress>? progress = null)
    {
        foreach (var parent in new[] { _installedRoot, _bundledRoot }.Distinct(StringComparer.OrdinalIgnoreCase))
            if (await VerifyAtAsync(set, SafeUpdatePath.Resolve(parent, set.Id), ct, progress))
            { EngineSetSelection.RegisterDirectory(set.Id, SafeUpdatePath.Resolve(parent, set.Id)); return true; }
        return false;
    }
    private static Task<bool> VerifyAtAsync(EngineSetDefinition set, string root, CancellationToken ct,
        IProgress<EngineSetStartupProgress>? progress = null) => Task.Run(async () =>
    {
        // Hashing thousands of files must not resume on the WPF dispatcher after
        // every asynchronous read. Keep the complete signed-manifest check on a worker.
        try
        {
            if (!Directory.Exists(root)) return false;
            // An absent/partial optional copy may legitimately fall back to the bundled set.
            // Do not publish an audit failure for that inventory case.
            var manifestFiles = set.VerifiedManifest.Files;
            var fileCount = manifestFiles.Length;
            progress?.Report(new(set.Id, 0, fileCount, false));
            var checkedCount = 0;
            var bucket = 0;
            foreach (var file in manifestFiles)
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(SafeUpdatePath.Resolve(root, file.Path))) return false;
                checkedCount++;
                var next = 8 * checkedCount / fileCount;
                if (progress is null || next == bucket || checkedCount == fileCount) continue;
                bucket = next;
                progress.Report(new(set.Id, checkedCount, fileCount, false));
            }
            progress?.Report(new(set.Id, checkedCount, fileCount, true));
            var files = manifestFiles.Select(file => new PinnedTreeFile(file.Path, file.Size, file.Sha256)).ToArray();
            await RuntimeFileAudit.VerifyAsync("engine-set-" + set.Id, root, set.Date, files, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }, ct);
    private void Save(EngineSetState value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        SafeUpdatePath.RejectLinks(_statePath);
        var temporary = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        { JsonSerializer.Serialize(file, value, EngineSetCatalog.JsonOptions); file.Flush(true); }
        File.Move(temporary, _statePath, true);
        _state = value;
    }
}
