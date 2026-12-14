using System.IO;
using AIHub.Models;

namespace AIHub.Services;

internal sealed partial class MusicLoraTrainingComponents
{
    internal const string TrainingWeightsId = "music-yue2-ftw-training-bf16";
    internal const string TrainingAudioId = "music-yue2-ftw-training-audio";
    internal const string TrainingWeightsRevision = "532edc584eb7d3f127980003462b28f07efb4791";
    internal const string TrainingAudioRevision = "5323010d588a09d917b689e681f5aad424a79673";
    private const string WeightsRepository = "goldhub/YuE2-RS-FTW-4.6B";
    private const string AudioRepository = "goldhub/Ruach_Studio_Models_v2";
    private const string WeightsFile = "comfyui/yue2_rs_ftw_4.6b_bf16.safetensors";
    private const string MertDirectoryName = "MERT-v2-FullSong";
    private const string TokenizerFile = "yue2-mothersuperior-realaudio-tokenizer-v4/tokenizer_head_joint_v4.pt";

    private static ManagedModelArtifactCard[] TrainingCards(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Music.StorageRequired");
        var archive = MusicFtwCatalog.Cards(root, MusicFtwCatalog.Bf16).Single(card => card.ModelArtifactId == MusicFtwCatalog.RuntimeId);
        var weights = Card(TrainingWeightsId, "YuE2 FTW 4.6B · training BF16", WeightsRepository, TrainingWeightsRevision,
            "Safetensors", "CC BY-NC-SA 4.0", [Asset(WeightsRepository, TrainingWeightsRevision, WeightsFile, 9_813_444_948,
                "633e479a34b20e74f6c7ee2729e664f62c0782ce2963e2c0866fba9ddec7beb1")]);
        var audio = Card(TrainingAudioId, "MERT-v2-FullSong · YuE2 audio tokenizer", AudioRepository, TrainingAudioRevision,
            "Safetensors + tokenizer", "CC BY-NC 4.0", [
                Audio("MERT-v2-FullSong/config.json", 882, "f2e194895f58be3ddba327255db129ff0e3bee550cc0ecf08e4d22d79ce3bca3"),
                Audio("MERT-v2-FullSong/preprocessor_config.json", 215, "fc7337f113b71062b8efd03f8a43a07aa769ce85c6a53fdc0b3bb90c299fe63f"),
                Audio("MERT-v2-FullSong/configuration_mert2.py", 3_860, "77b53ec9d7ee31a599d744fb006e812c7eeaf7390deb46e2f460cf8c17b00bd6"),
                Audio("MERT-v2-FullSong/modeling_mert2.py", 17_081, "b1a3174e5649c4b26b0c90d8626f0adacfbbba111a58ed3bb72ad651945a2f5c"),
                Audio("MERT-v2-FullSong/model.safetensors", 2_529_812_848, "e6dd2ab187d6dd62b6521cd7d8f932e237acf0c5757745a7232082e28391350d"),
                Audio("MERT-v2-FullSong/LICENSE", 20_000, "73593d6cad4ca80f3ab1448a4908f92ab802dfffe029561e3b12fa7d07c8b87c"),
                Audio("MERT-v2-FullSong/THIRD_PARTY_NOTICES.md", 541, "ce8fd578969f1bdad9a0be5e20cab0251dc4253bd4dbfaa9abeb1c11d68bafdc"),
                Audio(TokenizerFile, 171_305_291, "d23c4f757a05f031134b8471ec84245ec2338966516e1a9e26a17ff300a5f87e")]);
        return [archive, weights, audio];

        ManagedModelArtifactCard Card(string id, string title, string repo, string revision, string format, string license,
            List<ManagedModelArtifactFile> files) => new()
        {
            ModelArtifactId = id, DisplayName = title, Family = MusicFtwCatalog.Family, Role = ManagedModelRoles.Tool,
            Provider = "Hugging Face", RepositoryId = repo, Revision = revision, Format = format, License = license,
            SourcePage = "https://huggingface.co/" + repo, RuntimeBackend = "Ruach FTW trainer / PyTorch CUDA",
            ModelsRoot = root, InstallDirectory = Path.Combine(root, "Music", id, revision[..12]),
            IsManaged = true, CanRemoveFiles = true, Origin = ManagedModelOrigins.PredefinedScenario,
            Consumers = [new() { Id = "music_lora_training", DisplayName = "Обучение музыкальной LoRA / Music LoRA training", Kind = "scenario" }],
            Files = files
        };
    }

    private static ManagedModelArtifactFile Audio(string name, long size, string hash) =>
        Asset(AudioRepository, TrainingAudioRevision, name, size, hash, "checkpoints/");

    private static ManagedModelArtifactFile Asset(string repo, string revision, string name, long size, string hash, string prefix = "") =>
        new() { RelativePath = name, SizeBytes = size, Sha256 = hash,
            SourceUrl = $"https://huggingface.co/{repo}/resolve/{revision}/{prefix}{name}" };
}
