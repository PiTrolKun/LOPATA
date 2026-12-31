using System.IO;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Standalone Flash. The language model, DiT and audio decoder form one versioned install.</summary>
public static class MusicFlashCatalog
{
    public const string Variation = "music-ace-flash";
    public const string ModelName = "ACE Music V1 Flash";
    public const string Repository = "Serveurperso/ACE-Music-V1-Flash-GGUF";
    public const string ModelRevision = "ecafd84bdfeb3335ef97736c56b1cd21bada8000";
    public const string Revision = ModelRevision;
    public const string CompanionRevision = ModelRevision;
    public const string RuntimeId = "runtime-music-ace-flash";
    public const string SourceRevision = "53bc029db12cd8568658e71c077afa3a62274df2";
    // The immediately preceding build used the same GGML, weights, ABC and replay contract.
    internal const string PreviousRevision = "83c10ad23774d71cc6796581c319b613bd7d42c3";
    internal static bool SupportsRuntime(string? revision, string? pack) =>
        revision is SourceRevision or PreviousRevision && revision == pack;
    public const string RuntimeRevision = SourceRevision;
    public const string LmFile = "ACE-Music-V1-Flash-lm-BF16.gguf";
    public const string DitFile = "ACE-Music-V1-Flash-dit-BF16.gguf";
    public const string DecoderFile = "ACE-Music-V1-Flash-decoder-F32.gguf";
    public const int MaximumDuration = 600;
    public static bool IsFlash(string id) => id == Variation;
    public static IReadOnlyList<string> Components { get; } = [Variation, RuntimeId];

    // The Studio axes and the two Flash sampling stages share these six keys and defaults.
    // The worker maps semantic_sampling to the upstream music_sampling object.
    public static IReadOnlyList<ExpertParameter> Parameters { get; } = [
        new("abc", "Plan", 0, 0, 1),
        new("bpm", "Plan", -1, -1, 300),
        new("sampler", "Sound", 0, 0, 1, Choices: ["ab3", "euler"]),
        new("steps", "Sound", -1, -1, 100),
        new("preview", "Sound", 1, 0, 1),
        new("lm_seed", "Random", -1, -1, int.MaxValue),
        new("seed", "Random", -1, -1, int.MaxValue),
        new("abc_sampling.temperature", "PlanSampling", .7, .05, 2, .01),
        new("abc_sampling.top_p", "PlanSampling", .9, .01, 1, .001),
        new("abc_sampling.top_k", "PlanSampling", 30, 1, 1000),
        new("semantic_sampling.temperature", "Sequence", 1, .05, 2, .01),
        new("semantic_sampling.top_p", "Sequence", .95, .01, 1, .001),
        new("semantic_sampling.top_k", "Sequence", 100, 1, 1000)
    ];

    public static MusicExpertSettings Defaults() => new()
    {
        Variation = Variation,
        Values = Parameters.ToDictionary(p => p.Key, p => p.Default)
    };

    public static void Validate(MusicExpertSettings settings)
    {
        if (!IsFlash(settings.Variation) || settings.TextValues.Count != 0 || settings.Values.Count != Parameters.Count ||
            settings.Tuning is { Profile: not MusicTuningProfile.FlashId })
            throw new InvalidDataException("Unexpected Flash settings or tuning profile.");
        settings.Tuning?.Validate();
        foreach (var p in Parameters)
            if (!settings.Values.TryGetValue(p.Key, out var v) || !double.IsFinite(v) ||
                v < p.Minimum || v > p.Maximum || p.Step == 1 && v != Math.Truncate(v) ||
                v == 0 && p.Key is ("steps" or "bpm"))
                throw new InvalidDataException("Invalid Flash parameter: " + p.Key);
    }

    public static IReadOnlyList<ManagedModelArtifactCard> Cards(string root) =>
    [
        new()
        {
            ModelArtifactId = Variation, DisplayName = ModelName + " · BF16", Family = ModelName,
            Role = ManagedModelRoles.Tool, Provider = "Hugging Face", RepositoryId = Repository,
            Revision = ModelRevision, Format = "GGUF BF16 + F32",
            License = "ACE Music v1 Flash Community License Agreement",
            SourcePage = "https://huggingface.co/" + Repository + "/tree/" + ModelRevision,
            RuntimeBackend = "acemusic.cpp", IsManaged = true, CanRemoveFiles = true, ModelsRoot = root,
            InstallDirectory = string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "Music", "ace-flash", ModelRevision[..12]),
            Origin = ManagedModelOrigins.PredefinedScenario,
            Consumers = [new() { Id = ScenarioNavigationCatalog.Music, DisplayName = "Музыка / Music", Kind = "scenario" }],
            Files = [
                File(LmFile, 3_916_917_024, "5aeb682a7b78622c11852c083cc24672bd1a9c54ff18347b0287b671b1a64f52", "model_weights"),
                File(DitFile, 5_893_076_224, "c599c3fe4ee997700e8b2d6dcc2c47a2b4011789dee6ff66442fbfec0ac891e1", "model_weights"),
                File(DecoderFile, 724_339_840, "1cf44fe9b25ac5c0e077fabd1a98318120237b4c59566a4c83d34cc71a700a05", "audio_decoder")
            ]
        }
    ];

    private static ManagedModelArtifactFile File(string name, long size, string sha256, string purpose) => new()
    {
        RelativePath = name, SourceUrl = $"https://huggingface.co/{Repository}/resolve/{ModelRevision}/{name}",
        SizeBytes = size, Sha256 = sha256, Purpose = purpose
    };
}
