using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Shared pinned line-alignment components; compatible GPU first, CPU fallback.</summary>
public static class MusicLyricsComponentCatalog
{
    public const string ModelId = "model.gigaam.multilingual-v2";
    public const string RuntimeId = "runtime.gigaam.multilingual-v2";
    internal const string TorchAudioId = "runtime.gigaam.torchaudio";
    public const string SourceRevision = "e9bbf2e773eedd217c6f0d3b89b9728c41332b7d";
    public const string ModelHash = "dc962fb3c9f975bf3add59820a516256aa6f8dac29d4d2274120f6b2df360464";
    internal const string Checkpoint = "multilingual_v2_rnnt.ckpt";
    internal static string WorkerPath => Path.Combine(AppContext.BaseDirectory, "Tools", "music_lyrics_gigaam.py");
    private const string Source = "https://github.com/salute-developers/GigaAM/tree/" + SourceRevision;
    private static readonly ModelAsset[] Assets = [
        new(ModelId, Checkpoint, 1574887968, ModelHash),
        new("model.gigaam.multilingual-v2.tokenizer-raw", "multilingual_v2_rnnt_raw_tokenizer.model", 26877,
            "c51fe228b747218891e3facdaeda12957065f4238452c377f38f76d3c2d4c423"),
        new("model.gigaam.multilingual-v2.tokenizer-e2e", "multilingual_v2_rnnt_e2e_tokenizer.model", 54214,
            "3b049685e51a893350452f31613b47f4bd7640857f53facdf32266de82df3c0a"),
        new("model.gigaam.multilingual-v2.vad", "vad.ckpt", 5417979,
            "b0673c0184bc30c4839e6e878d1a9d70c86fa538a29e55b24c382ddcb9afb2bf")
    ];
    private static readonly IReadOnlyList<Payload> Payloads = JsonSerializer.Deserialize<List<Payload>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Tools", "music-lyrics-components.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidDataException("The music line-alignment manifest is missing.");
    public static IReadOnlyList<ComponentCatalogEntry> Entries { get; } = CreateEntries();
    public static IReadOnlyList<string> ComponentIds { get; } = Entries.Select(x => x.Id).ToArray();

    public static IReadOnlyList<string> LicenseIds => ComponentCatalog.ResolveDependencies([ModelId])
        .SelectMany(x => x.LicenseIds.Count > 0 ? x.LicenseIds : new[] { x.Id }).Distinct(StringComparer.Ordinal).ToArray();

    public static bool IsAvailable(ComponentManager manager)
    {
        var statuses = manager.GetStatus().ToDictionary(x => x.Entry.Id, StringComparer.Ordinal);
        return ComponentIds.All(id => statuses.TryGetValue(id, out var status) && status.IsAvailable);
    }

    public static string GetModelPath(ComponentManager manager) =>
        Path.Combine(manager.GetInstallDirectory(Entries.Single(x => x.Id == ModelId)), Checkpoint);

    internal static Dictionary<string, string> GetModelFiles(ComponentManager manager) => Assets.ToDictionary(
        asset => asset.File, asset => Path.Combine(manager.GetInstallDirectory(Entries.Single(x => x.Id == asset.Id)), asset.File));

    public static IReadOnlyList<string> GetImportRoots(ComponentManager manager) => Payloads.Select(p =>
        Path.Combine(manager.GetInstallDirectory(Entries.Single(x => x.Id == p.Id)), p.ImportRoot)).ToArray();

    internal static string TorchAudioDirectory(ComponentManager manager) =>
        manager.GetInstallDirectory(Entries.Single(entry => entry.Id == TorchAudioId));

    internal static Task VerifyTorchAudioAsync(ComponentManager manager, CancellationToken token) =>
        VerifyPayloadAsync(manager, Payloads.Single(payload => payload.Id == TorchAudioId), token);

    public static async Task VerifyAsync(ComponentManager manager, CancellationToken token)
    {
        VerifyWorkerFile();
        if (!IsAvailable(manager)) throw new IOException("Music.Preparation.Missing");
        await VerifyPythonAsync(manager, token);
        foreach (var asset in Assets) await VerifyModelAsync(manager, asset, token);
        foreach (var payload in Payloads) await VerifyPayloadAsync(manager, payload, token);
    }

    public static async Task PrepareAsync(bool download, IProgress<ComponentDownloadProgress>? progress, CancellationToken token)
    {
        VerifyWorkerFile();
        var manager = new ComponentManager();
        await ComponentLicenseGate.EnsureAsync(LicenseIds, token);
        if (download)
        {
            await manager.DownloadAndInstallAsync(ModelId, progress, token);
            try { await VerifyPythonAsync(manager, token); }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                await manager.DownloadAndInstallAsync(HardwareRuntimeCatalog.PythonCpuId, progress, token, forceReinstall: true);
            }
            // A health file alone cannot detect a modified module or DLL. Repair only failed payloads.
            foreach (var payload in Payloads)
            {
                try { await VerifyPayloadAsync(manager, payload, token); }
                catch (Exception error) when (error is IOException or InvalidDataException)
                { await manager.DownloadAndInstallAsync(payload.Id, progress, token, forceReinstall: true); }
            }
            foreach (var asset in Assets)
            {
                try { await VerifyModelAsync(manager, asset, token); }
                catch (Exception error) when (error is IOException or InvalidDataException)
                { await manager.DownloadAndInstallAsync(asset.Id, progress, token, forceReinstall: true); }
            }
        }
        await VerifyAsync(manager, token);
    }

    public static ComponentSemanticPassport? Passport(string id)
    {
        if (id == ModelId) return new(
            "GigaAM Multilingual v2 RNN-T распознаёт фактическое исполнение песни и время слов. Поддерживает русский и английский текст. Сначала используется совместимая подготовленная видеокарта, CPU служит резервом.",
            "GigaAM Multilingual v2 RNN-T recognizes the performed lyrics and word timing in Russian and English. Prefers a compatible prepared GPU with CPU fallback.");
        var entry = Entries.FirstOrDefault(x => x.Id == id);
        if (entry is null) return null;
        return new($"Закреплённый компонент {entry.Name} для локального сопоставления строк песни. Загружается вместе с любой музыкальной моделью; исходная среда Python не изменяется. Оригинальные лицензии включены в комплект.",
            $"Pinned {entry.Name} component for local song-line alignment. Downloaded with every music model; the base Python environment remains unchanged. Original licenses are included.");
    }

    private static IReadOnlyList<ComponentCatalogEntry> CreateEntries()
    {
        var result = Payloads.Select(p => new ComponentCatalogEntry {
            Id = p.Id, Name = p.Name == "source" ? "GigaAM · official source" : "GigaAM · " + p.Name,
            Version = p.Version, Description = "Pinned CPU song-line alignment dependency.",
            DeliveryKind = ComponentDeliveryKinds.Archive, DownloadUrl = p.Url, FileName = p.File,
            DownloadSizeBytes = p.Size, InstalledSizeBytes = p.InstalledSize, Sha256 = p.Sha256,
            License = p.License, LicenseIds = [p.Id], Source = p.Url,
            Dependencies = p.Id == RuntimeId
                ? [HardwareRuntimeCatalog.PythonCpuId, .. Payloads.Where(x => x.Id != RuntimeId).Select(x => x.Id)] : [],
            HealthCheckRelativePath = p.Health
        }).ToList();
        foreach (var asset in Assets)
            result.Add(new() {
                Id = asset.Id, Name = asset.Id == ModelId ? "GigaAM Multilingual v2 · RNN-T" : "GigaAM · " + asset.File,
                Version = "multilingual-v2-" + asset.Hash[..12],
                Description = "Pinned local GigaAM song transcription component.",
                DeliveryKind = ComponentDeliveryKinds.File, FileName = asset.File,
                DownloadUrl = "https://cdn.chatwm.opensmodel.sberdevices.ru/GigaAM/" + asset.File,
                DownloadSizeBytes = asset.Size, InstalledSizeBytes = asset.Size, Sha256 = asset.Hash,
                License = "MIT", LicenseIds = [ModelId], Source = Source,
                Dependencies = asset.Id == ModelId ? [RuntimeId, .. Assets.Skip(1).Select(x => x.Id)] : [],
                HealthCheckRelativePath = asset.File
            });
        return result;
    }

    private static void VerifyWorkerFile()
    {
        if (!File.Exists(WorkerPath)) throw new FileNotFoundException("GigaAM lyrics worker is missing.", WorkerPath);
    }

    private static Task VerifyPythonAsync(ComponentManager manager, CancellationToken token)
    {
        var entry = ComponentCatalog.Find(HardwareRuntimeCatalog.PythonCpuId)
            ?? throw new InvalidDataException("Music.Preparation.Missing");
        return PythonRuntimeBundleVerifier.VerifyCpuAsync(manager.GetInstallDirectory(entry), token);
    }

    private static Task VerifyModelAsync(ComponentManager manager, ModelAsset asset, CancellationToken token) =>
        RuntimeFileAudit.VerifyAsync(asset.Id, manager.GetInstallDirectory(Entries.Single(x => x.Id == asset.Id)), asset.Hash,
            [new(asset.File, asset.Size, asset.Hash)], token);
    private static Task VerifyPayloadAsync(ComponentManager manager, Payload payload, CancellationToken token) =>
        RuntimeFileAudit.VerifyAsync(payload.Id, manager.GetInstallDirectory(Entries.Single(x => x.Id == payload.Id)), payload.Version,
            payload.Files.Select(f => new PinnedTreeFile(f.Path, f.Size, f.Sha256)).ToArray(), token);

    private sealed record Payload(string Id, string Name, string Version, string Url, string File, string Sha256,
        long Size, long InstalledSize, string Health, string ImportRoot, string License, List<PayloadFile> Files);
    private sealed record PayloadFile(string Path, string Sha256, long Size);
    private sealed record ModelAsset(string Id, string File, long Size, string Hash);
}
