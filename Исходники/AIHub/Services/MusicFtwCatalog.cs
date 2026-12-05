using System.IO;
using System.Runtime.InteropServices;
using AIHub.Models;

namespace AIHub.Services;

internal static class MusicFtwCatalog
{
    internal const string Family = "YuE2 Full Tsunami Wave 4.6B";
    internal const string SelectionId = "yue2-ftw";
    internal const string Bf16 = "music-yue2-ftw-bf16";
    internal const string Q8 = "music-yue2-ftw-q8";
    internal const string Q6 = "music-yue2-ftw-q6";
    internal const string DecoderId = "music-yue2-ftw-vae";
    internal const string RuntimeId = "runtime-music-yue2-ftw";
    internal const string Revision = "32da3a2bec7c6316cdbc43b62129171420be7c43";
    internal const string VaeRevision = "34fffc5d08d7f0595a0ec6b9405b4e1aded70803";
    internal const string RuntimeRevision = "v2.1.0";
    internal const string RuntimePack = "ruach-windows-x64-beta";
    internal const int MaximumSeconds = 480;
    internal const string Attribution = "Based on Ruach Studio by Viktor Zhuromskyy · https://github.com/igrbible/Ruach_Studio · GNU AGPL v3 or later";

    private const string ModelRepo = "goldhub/YuE2-RS-FTW-4.6B";
    private const string VaeRepo = "goldhub/YuE2-VAE-RS-x3";
    private const string RuntimeRepo = "igrbible/Ruach_Studio";
    private const string Archive = "RuachStudio-2.1.0-windows-x64-beta.zip";
    private const long GiB = 1024L * 1024 * 1024;
    private sealed record Weight(string Id, string Format, long Bytes, string Hash, long GpuBytes);
    // Conservative presets for the author's full-duration, three-stream configuration.
    private static readonly Weight[] Weights =
    [
        new(Bf16, "BF16", 9_179_529_344, "9cc8ee351c25691dcdadb00463213c19778b95955d7fa9ce81c70482710792ab", 16 * GiB),
        new(Q8, "Q8_0", 4_880_144_704, "58705d9cbb406b136275850a6a8d51a95c9d65f34941644b2f74573b13da1785", 12 * GiB),
        new(Q6, "Q6_K", 3_769_449_792, "45ace6c6c502cbb09347c5add901b7d078e9625ff9a5f37c00ee4a2bac752720", 10 * GiB)
    ];

    internal static IReadOnlyList<string> Variations { get; } = [Bf16, Q8, Q6];
    internal static bool IsFtw(string id) => id is Bf16 or Q8 or Q6;
    internal static string Format(string id) => Find(id).Format;
    internal static long WeightBytes(string id) => Find(id).Bytes;
    internal static string? Recommended(long bytes) => Weights.FirstOrDefault(w => w.GpuBytes - 128 * 1024 * 1024 <= bytes)?.Id;
    internal static long DedicatedMemory() => Gpu()?.Bytes ?? 0;
    internal static (string Folder, string Device, long Bytes)? Gpu()
    {
        var adapters = ReadAdapters().Where(a => !a.Name.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)).ToArray();
        var nvidia = adapters.Where(a => a.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)).ToArray();
        // Avoid recommending memory from a different adapter than the executable will select.
        if (nvidia.Length == 1 && nvidia[0].Total >= 4 * GiB) return ("cuda", "CUDA0", nvidia[0].Total);
        if (adapters.Length == 1 && adapters[0].Total >= 4 * GiB) return ("vulkan", "Vulkan0", adapters[0].Total);
        return null;
    }
    internal static IReadOnlyList<(string Name, long Total, string Luid)> ReadAdapters()
    {
        try { return GpuAdapterMemoryMonitor.Adapters(); }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or PlatformNotSupportedException) { return []; }
    }

    internal static IReadOnlyList<ManagedModelArtifactCard> Cards(string root, string id)
    {
        var weight = Find(id);
        var file = $"YuE2-RS-FTW-4.6B-{weight.Format}.gguf";
        return [
            Card(id, Family + " · " + weight.Format, ModelRepo, Revision, "GGUF", "CC BY-NC-SA 4.0", "Hugging Face", "https://huggingface.co/" + ModelRepo,
                file, $"https://huggingface.co/{ModelRepo}/resolve/{Revision}/{file}", weight.Bytes, weight.Hash, weight.Format),
            Card(DecoderId, "YuE2 VAE-RS x3 v1 · F32", VaeRepo, VaeRevision, "GGUF", "CC BY-NC 4.0", "Hugging Face", "https://huggingface.co/" + VaeRepo,
                "YuE2-VAE-RS-x3_v1-F32.gguf", $"https://huggingface.co/{VaeRepo}/resolve/{VaeRevision}/VAE-RS/YuE2-VAE-RS-x3_v1-F32.gguf",
                803_056_768, "368a91278f0b25e67bc14b1a894f9e8c341c5fccb70afa880fbc1de6afdb4959"),
            Card(RuntimeId, "Ruach Studio 2.1.0 · Windows x64", RuntimeRepo, RuntimeRevision, "ZIP", "AGPL-3.0-or-later with additional terms", "GitHub",
                $"https://github.com/{RuntimeRepo}/releases/tag/{RuntimeRevision}", Archive,
                $"https://github.com/{RuntimeRepo}/releases/download/{RuntimeRevision}/{Archive}",
                1_314_071_613, "56987e63b2fc642066b8fb01b08edccf02837742eeddf895d51255e5ec6071c1")
        ];

        ManagedModelArtifactCard Card(string key, string name, string repo, string revision, string format, string license,
            string provider, string source, string filename, string url, long bytes, string hash, string quantization = "") => new()
        {
            ModelArtifactId = key, Family = Family, DisplayName = name, Role = ManagedModelRoles.Tool,
            Provider = provider, RepositoryId = repo, Revision = revision, Format = format, License = license,
            Quantization = quantization, SourcePage = source, IsManaged = true, CanRemoveFiles = true,
            ModelsRoot = root, RuntimeBackend = "Ruach yue-synth",
            InstallDirectory = string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "Music", key, revision[..Math.Min(12, revision.Length)]),
            Origin = ManagedModelOrigins.PredefinedScenario,
            Consumers = [new() { Id = ScenarioNavigationCatalog.Music, DisplayName = "Музыка / Music", Kind = "scenario" }],
            Files = [new() { RelativePath = filename, SizeBytes = bytes, Sha256 = hash, SourceUrl = url }]
        };
    }

    internal static MusicExpertSettings Defaults(string id)
    {
        var settings = new MusicExpertSettings { Variation = id, StudioSolver = "ab2", Ftw = new() };
        settings.Values["steps"] = 48;
        settings.Values["cfg_scale"] = 2.4;
        settings.Values["abc_sampling.temperature"] = .98;
        settings.Values["abc_sampling.top_p"] = .95;
        settings.Values["abc_sampling.top_k"] = 50;
        settings.Values["abc_sampling.min_tokens"] = 200;
        settings.Values["abc_sampling.max_tokens"] = 6144;
        settings.Values["semantic_sampling.temperature"] = .92;
        settings.Values["semantic_sampling.repetition_penalty"] = 1.3;
        settings.Values["semantic_sampling.penalty_window"] = 100;
        settings.Values["semantic_sampling.min_tokens"] = 750;
        settings.Values["semantic_sampling.max_tokens"] = 12000;
        return settings;
    }

    private static Weight Find(string id) => Weights.Single(w => w.Id == id);
}

public sealed record MusicFtwSettings
{
    public bool SeparateLyricsGuidance { get; init; } = true;
    public double LyricsGuidance { get; init; } = 1.6;
    public int? ScoreSeed { get; init; }
    public bool ScoreGuard { get; init; } = true;
    public int PlanRetries { get; init; } = 2;
    public bool NarPieces { get; init; }

    internal void Validate()
    {
        if (!double.IsFinite(LyricsGuidance) || LyricsGuidance is < 0 or > 20 || ScoreSeed is < 0 || PlanRetries is < 0 or > 8)
            throw new InvalidDataException("Music.Ftw.InvalidSettings");
    }
}
