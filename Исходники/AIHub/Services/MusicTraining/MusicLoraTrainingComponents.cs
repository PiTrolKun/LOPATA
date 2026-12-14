using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal sealed record MusicLoraTrainingAssets(string Python, string Device, long FreeBytes, long TotalBytes,
    string Archive, string Weights, string MertDirectory, string Tokenizer, string FFmpeg, string FFprobe,
    string WorkerDirectory, string TorchAudioDirectory);

/// <summary>Preparation for the Windows FTW trainer. Inference and training share the same audited Ruach archive.</summary>
internal sealed partial class MusicLoraTrainingComponents : IDisposable
{
    private const string WorkerId = "Music.LoRATraining.Worker";
    private const string HardwareId = "Music.LoRATraining.Hardware";
    private static readonly IReadOnlySet<string> GpuProfiles = new HashSet<string>
        { HardwareRuntimeCatalog.PythonCudaId, HardwareRuntimeCatalog.PythonCuda128Id };
    private static string WorkerDirectory => Path.Combine(AppContext.BaseDirectory, "Tools", "MusicLoraTraining");
    private static string AudioDirectory => Path.Combine(AppContext.BaseDirectory, "MusicAudioRuntime");

    private readonly ComponentManager _components = new();
    private readonly ManagedModelLibraryStore _store = new();
    private readonly ManagedModelAcquisitionService _downloads;

    internal MusicLoraTrainingComponents() => _downloads = new(_store);

    internal static long DedicatedVideoMemoryBytes() => NvidiaAdapters().Select(adapter => adapter.Total).DefaultIfEmpty().Max();

    internal Task<IReadOnlyList<ManagedModelArtifactCard>> CheckAsync(string modelsRoot,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token) => CheckCoreAsync(modelsRoot, false, progress, token);

    internal Task<IReadOnlyList<ManagedModelArtifactCard>> PrepareAsync(string modelsRoot,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token) => CheckCoreAsync(modelsRoot, true, progress, token);

    internal async Task<MusicLoraTrainingAssets> ResolveAsync(string modelsRoot, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        var cards = TrainingCards(modelsRoot);
        await ComponentLicenseGate.EnsureAsync(cards.Select(card => card.ModelArtifactId)
            .Concat([MusicAudioRuntime.ComponentId, MusicLyricsComponentCatalog.TorchAudioId]).ToArray(), token);
        await VerifyWorkerAsync(token);
        await MusicAudioRuntime.Default.VerifyFilesAsync(token);
        await MusicLyricsComponentCatalog.VerifyTorchAudioAsync(_components, token);
        var runtime = await ManagedPythonRuntime.ResolveAsync("auto", token, GpuProfiles,
            requireReliableGpuProbe: true, requireGpu: true);
        foreach (var card in cards)
        {
            var verified = await VerifyModelAsync(card, false, null, token);
            if (!Ready(verified)) throw new IOException(verified.LastError);
        }
        var archive = cards.Single(card => card.ModelArtifactId == MusicFtwCatalog.RuntimeId);
        var weights = cards.Single(card => card.ModelArtifactId == TrainingWeightsId);
        var audio = cards.Single(card => card.ModelArtifactId == TrainingAudioId);
        return new(runtime.Python, runtime.Device, runtime.FreeBytes, runtime.TotalVideoBytes,
            RuntimeFileAudit.Contained(archive.InstallDirectory, archive.Files.Single().RelativePath),
            RuntimeFileAudit.Contained(weights.InstallDirectory, WeightsFile),
            RuntimeFileAudit.Contained(audio.InstallDirectory, MertDirectoryName),
            RuntimeFileAudit.Contained(audio.InstallDirectory, TokenizerFile),
            Path.Combine(AudioDirectory, "ffmpeg.exe"), Path.Combine(AudioDirectory, "ffprobe.exe"),
            WorkerDirectory, MusicLyricsComponentCatalog.TorchAudioDirectory(_components));
    }

    private async Task<IReadOnlyList<ManagedModelArtifactCard>> CheckCoreAsync(string modelsRoot, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        var cards = TrainingCards(modelsRoot);
        var rows = new List<ManagedModelArtifactCard>
        {
            await CheckLocalAsync(WorkerId, "LOPATA · FTW trainer", WorkerDirectory, VerifyWorkerAsync, token),
            await CheckLocalAsync(MusicAudioRuntime.ComponentId, "FFmpeg · LOPATA audio", AudioDirectory,
                MusicAudioRuntime.Default.VerifyFilesAsync, token)
        };
        var hardware = await ChoosePythonAsync(token);
        var torchAudio = MusicLyricsComponentCatalog.Entries.Single(entry => entry.Id == MusicLyricsComponentCatalog.TorchAudioId);
        if (hardware is null)
        {
            rows.Add(new() { ModelArtifactId = HardwareId, DisplayName = "PyTorch · CUDA",
                Status = ManagedModelStatuses.RuntimeIncompatible, SupportsDirectDownload = false,
                LastError = "The Windows FTW trainer requires a CUDA device supported by the managed PyTorch runtime." });
        }
        else
        {
            if (download && rows.All(Ready))
                await ComponentLicenseGate.EnsureAsync(cards.Select(card => card.ModelArtifactId)
                    .Concat([MusicAudioRuntime.ComponentId]).Concat(torchAudio.LicenseIds).Concat(hardware.LicenseIds)
                    .Distinct(StringComparer.Ordinal).ToArray(), token);
            var profile = HardwareRuntimeCatalog.PythonProfile(hardware.Id);
            rows.Add(await CheckInstalledComponentAsync(hardware, download && rows.All(Ready), progress,
                ct => PythonRuntimeBundleVerifier.VerifyAsync(profile, _components.GetInstallDirectory(hardware), ct), token));
        }
        var canDownload = download && rows.All(Ready);
        rows.Add(await CheckInstalledComponentAsync(torchAudio, canDownload, progress,
            ct => MusicLyricsComponentCatalog.VerifyTorchAudioAsync(_components, ct), token));
        canDownload &= rows.All(Ready);
        foreach (var card in cards)
        {
            try { rows.Add(await VerifyModelAsync(card, canDownload, progress, token)); }
            catch (IOException error) when (!canDownload)
            { card.Status = ManagedModelStatuses.Corrupted; card.LastError = error.Message; rows.Add(card); }
        }
        return rows;
    }

    private async Task<ManagedModelArtifactCard> VerifyModelAsync(ManagedModelArtifactCard card, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        _store.Upsert(card);
        var result = await _downloads.VerifyAsync(card.ModelArtifactId, progress, token);
        if (download && !Ready(result)) result = await _downloads.DownloadAsync(card.ModelArtifactId, progress, token);
        if (download && !Ready(result)) throw new IOException(result.LastError);
        return result;
    }

    private async Task<ManagedModelArtifactCard> CheckInstalledComponentAsync(ComponentCatalogEntry entry, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, Func<CancellationToken, Task> verify, CancellationToken token)
    {
        var directory = _components.GetInstallDirectory(entry);
        var row = await CheckLocalAsync(entry.Id, entry.Name, directory, verify, token);
        row.SupportsDirectDownload = true;
        row.Files = [new() { RelativePath = entry.FileName, SizeBytes = entry.DownloadSizeBytes }];
        row.StoredBytes = Ready(row) ? row.TotalBytes : 0;
        if (download && !Ready(row))
        {
            await _components.DownloadAndInstallAsync(entry.Id, new ComponentProgress(entry, progress), token,
                forceReinstall: row.Status == ManagedModelStatuses.Corrupted);
            await verify(token);
            row.Status = ManagedModelStatuses.Installed;
            row.LastError = "";
            row.StoredBytes = row.TotalBytes;
        }
        return row;
    }

    private static async Task<ManagedModelArtifactCard> CheckLocalAsync(string id, string name, string directory,
        Func<CancellationToken, Task> verify, CancellationToken token)
    {
        var row = new ManagedModelArtifactCard { ModelArtifactId = id, DisplayName = name, InstallDirectory = directory,
            Role = ManagedModelRoles.Tool, SupportsDirectDownload = false };
        try { await verify(token); row.Status = ManagedModelStatuses.Installed; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { row.Status = ManagedModelStatuses.NotInstalled; row.LastError = error.Message; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { row.Status = ManagedModelStatuses.Corrupted; row.LastError = error.Message; }
        return row;
    }

    private async Task<ComponentCatalogEntry?> ChoosePythonAsync(CancellationToken token)
    {
        var nvidia = NvidiaAdapters();
        if (nvidia.Length == 0) return null;
        var inventory = nvidia.Select(adapter => new GpuPassport { Name = adapter.Name }).ToArray();
        var majors = await Task.Run(() => HardwareInventoryCache.ComputeMajors(inventory, ComponentAudit.FullRequired,
            NvidiaDriverCapabilities.ReadComputeMajors), token);
        var recommended = HardwareRuntimeCatalog.RequiredComponents(inventory, majors).Where(GpuProfiles.Contains).ToArray();
        var installed = _components.GetStatus().Where(status => GpuProfiles.Contains(status.Entry.Id) && status.IsAvailable).ToArray();
        return installed.FirstOrDefault(status => recommended.Contains(status.Entry.Id))?.Entry
            ?? installed.FirstOrDefault()?.Entry
            ?? ComponentCatalog.Find(recommended.FirstOrDefault() ?? HardwareRuntimeCatalog.PythonCudaId);
    }

    private static (string Name, long Total, string Luid)[] NvidiaAdapters() => MusicFtwCatalog.ReadAdapters()
        .Where(adapter => adapter.Total > 0 && adapter.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)).ToArray();

    private static bool Ready(ManagedModelArtifactCard card) => card.Status == ManagedModelStatuses.Installed;

    private static async Task VerifyWorkerAsync(CancellationToken token)
    {
        using var manifest = typeof(MusicLoraTrainingComponents).Assembly.GetManifestResourceStream("AIHub.MusicLoraTraining.WorkerFiles")
            ?? throw new InvalidDataException("The bundled FTW trainer manifest is missing.");
        using var reader = new StreamReader(manifest);
        var lines = (await reader.ReadToEndAsync(token)).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var files = new List<PinnedTreeFile>();
        foreach (var line in lines)
        {
            var parts = line.Split('|');
            if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit)
                || parts[1] != Path.GetFileName(parts[1]) || !parts[1].EndsWith(".py", StringComparison.Ordinal))
                throw new InvalidDataException("The bundled FTW trainer manifest is invalid.");
            files.Add(new(parts[1], -1, parts[0]));
        }
        if (files.All(file => file.Path != "train_lora.py")) throw new InvalidDataException("The bundled FTW trainer entry is missing.");
        await RuntimeFileAudit.VerifyAsync(WorkerId, WorkerDirectory, ApplicationBuildVersion.Value, files, token);
    }

    private sealed class ComponentProgress(ComponentCatalogEntry entry, IProgress<ManagedModelDownloadProgress>? progress)
        : IProgress<ComponentDownloadProgress>
    {
        public void Report(ComponentDownloadProgress value) => progress?.Report(new(entry.Id, entry.FileName,
            value.DownloadedBytes, value.TotalBytes, value.BytesPerSecond, value.Stage));
    }

    public void Dispose() => _downloads.Dispose();
}
