using System.IO;
using AIHub.Models;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VideoEditor;

internal static class VideoWanAlphaCatalog
{
    internal const string Id = "video-wan-alpha-models";
    internal const string Repository = "Comfy-Org/Wan_2.1_ComfyUI_repackaged";
    internal const string Revision = "d6258323e18f14c60d37899da97ca555f3118259";
    internal const string Diffusion = "wan2.1_t2v_14B_fp8_scaled.safetensors";
    internal const string Encoder = "umt5_xxl_fp8_e4m3fn_scaled.safetensors";
    internal const string RgbVae = "wan_alpha_2.1_vae_rgb_channel.safetensors";
    internal const string AlphaVae = "wan_alpha_2.1_vae_alpha_channel.safetensors";
    internal const string Lora = "wan_alpha_2.1_rgba_lora.safetensors";
    private static readonly VideoVaceCatalog.FilePin[] Files =
    [
        new("split_files/diffusion_models/" + Diffusion, 14_293_896_178, "2e39adde59c5e0e90edbb35873126b0d67928b5c11c501e384e976d6dc597cce"),
        new("split_files/text_encoders/" + Encoder, 6_735_906_897, "c3355d30191f1f066b26d93fba017ae9809dce6c627dda5f6a66eaa651204f68"),
        new("split_files/vae/" + RgbVae, 253_806_246, "a61795bd0cd2ef02074cda8f4898d5efd34d804b7ac6974d8b2975c5678de371"),
        new("split_files/vae/" + AlphaVae, 253_806_246, "5695e8d8abbc5680fe3eefbf6c1885c989df40d1d3c83c29e87ae5b363f0c0a7"),
        new("split_files/loras/" + Lora, 311_648_408, "45d6347c4ff6ea975a43ef447eeb1e73d313224601350899369cc3fec1709931")
    ];

    internal static IReadOnlyList<ManagedModelArtifactCard> Cards(string modelsRoot)
    {
        var root = Path.GetFullPath(modelsRoot);
        var weights = ModelStorageAddresses.Current.Resolve(new()
        {
            ModelArtifactId = Id, Family = "Wan-Alpha", DisplayName = "Wan-Alpha · Wan2.1 14B FP8",
            Role = ManagedModelRoles.Tool, Provider = "ComfyUI", RepositoryId = Repository, Revision = Revision, Format = "safetensors",
            License = "Apache-2.0; upstream notices", SourcePage = "https://huggingface.co/" + Repository + "/tree/" + Revision,
            IsManaged = true, IsPinned = true, IsSystem = false, CanRemoveFiles = true,
            Origin = ManagedModelOrigins.PredefinedScenario, ModelsRoot = root,
            InstallDirectory = Path.Combine(root, "Video", "Wan-Alpha", Id, Revision),
            Consumers = [new() { Id = ScenarioNavigationCatalog.VideoEditor, DisplayName = "Wan-Alpha", Kind = "scenario" }],
            Files = Files.Select(file => new ManagedModelArtifactFile
            {
                RelativePath = file.Path, SizeBytes = file.Bytes, Sha256 = file.Sha256, IsRequired = true,
                Purpose = "wan-alpha",
                SourceUrl = "https://huggingface.co/" + Repository + "/resolve/" + Revision + "/" + file.Path
            }).ToList()
        });
        return VideoVaceRuntime.WithComfyCore(root, [weights]);
    }
}
