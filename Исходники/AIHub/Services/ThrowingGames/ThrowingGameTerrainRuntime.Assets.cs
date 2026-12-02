using System.IO;
using AIHub.Models;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameTerrainRuntime
{
    internal const string MogeId = "model-throwing-games-terrain-moge";
    internal const string SkyId = "model-throwing-games-terrain-sky";
    private const string MogeName = "MoGe-2 ViT-S Normal";
    private const string SkyName = "SegFormer B0 ADE20K";
    private const string MogeRepository = "Ruicheng/moge-2-vits-normal";
    private const string SkyRepository = "nvidia/segformer-b0-finetuned-ade-512-512";
    private const string MogeRevision = "26b477f41595707c5db6770294c0d1721e8ed4ed";
    private const string SkyRevision = "489d5cd81a0b59fab9b7ea758d3548ebe99677da";
    private const string MogeSourceRevision = "74fbce054ebed49800de42d0ad0e83495065719a";
    private const string UtilsSourceRevision = "62f09d58509485564e24d5d9f6aac9ee9ebc0c37";

    internal static OutputModelUse[] ModelUses =>
    [
        new(MogeId, MogeName, MogeRevision, "geometry"),
        new(SkyId, SkyName, SkyRevision, "semantic_segmentation")
    ];

    internal static ManagedModelArtifactCard[] CreateCards(string modelsRoot) =>
    [
        Card(modelsRoot, MogeId, MogeName, MogeRepository, MogeRevision, "MoGe-2-ViT-S-Normal", "PyTorch",
            "MIT (model and code), Apache-2.0 (DINOv2)",
            [
                HuggingFaceFile(MogeRepository, MogeRevision, "model.pt", 140_550_416,
                    "79a16621928c2bf0ed04659218c55c01075e950507f40bb3332fb4c873d3e1dc", "main_model"),
                .. GeometrySourceFiles()
            ]),
        Card(modelsRoot, SkyId, SkyName, SkyRepository, SkyRevision, "SegFormer-B0-ADE20K", "Safetensors",
            "NVIDIA Source Code License for SegFormer (research or evaluation only)",
            [
                SkyFile("model.safetensors", 15_036_944, "6ae39addd01de6b1b8bde2cf677d43a5cd733424b8d186de3f95d1c51fee23f9", "main_model"),
                SkyFile("config.json", 6_884, "209caa9091e4632f7c8883c11170cd08ad29af68b23c09590aa4a5befb1a2a7f", "configuration"),
                SkyFile("preprocessor_config.json", 271, "8039d1d210abaa7117ad78e58cdfd6141a2ec72c03dae891b3cd76737e422c6c", "image_processor")
            ])
    ];

    private static ManagedModelArtifactCard Card(string root, string id, string name, string repository,
        string revision, string folder, string format, string license, List<ManagedModelArtifactFile> files) =>
        ModelStorageAddresses.Current.Resolve(new()
        {
            ModelArtifactId = id,
            Family = name,
            DisplayName = name,
            Role = ManagedModelRoles.Vision,
            Provider = "Hugging Face / GitHub",
            RepositoryId = repository,
            Revision = revision,
            Format = format,
            Architecture = name,
            SourcePage = $"https://huggingface.co/{repository}",
            License = license,
            IsManaged = true,
            CanRemoveFiles = true,
            Origin = ManagedModelOrigins.PredefinedScenario,
            RuntimeBackend = "PyTorch",
            ModelsRoot = root,
            InstallDirectory = string.IsNullOrWhiteSpace(root) ? string.Empty : Path.Combine(root, "Vision", folder, revision[..12]),
            Consumers = [new() { Id = ScenarioNavigationCatalog.ThrowingGames, DisplayName = "Конструктор метательных игр", Kind = "scenario_bundle" }],
            Files = files
        });

    private static ManagedModelArtifactFile SkyFile(string name, long size, string sha, string role) =>
        HuggingFaceFile(SkyRepository, SkyRevision, name, size, sha, role);

    private static ManagedModelArtifactFile HuggingFaceFile(string repository, string revision, string name, long size,
        string sha, string role) => ArtifactFile(name, $"https://huggingface.co/{repository}/resolve/{revision}/{name}", size, sha, role);

    private static ManagedModelArtifactFile ArtifactFile(string local, string url, long size, string sha, string role) => new()
    {
        RelativePath = local, SourceUrl = url, SizeBytes = size, Sha256 = sha, Purpose = role
    };

    private static ManagedModelArtifactFile MogeSource(string path, long size, string sha) =>
        SourceFile("moge-src", "microsoft/MoGe", MogeSourceRevision, path, size, sha);

    private static ManagedModelArtifactFile UtilsSource(string path, long size, string sha) =>
        SourceFile("utils3d-src", "EasternJournalist/utils3d-moge", UtilsSourceRevision, path, size, sha);

    private static ManagedModelArtifactFile SourceFile(string root, string repository, string revision,
        string path, long size, string sha) => ArtifactFile($"{root}/{path}",
        $"https://raw.githubusercontent.com/{repository}/{revision}/{path}", size, sha, path == "LICENSE" ? "notice" : "runtime_source");

    private static ManagedModelArtifactFile[] GeometrySourceFiles() =>
    [
        MogeSource("LICENSE", 12_500, "ad7d951c80c5fc2b2bce035f2041bc0a0dbf9028c8ecc4c9a8e1fba8130b6b59"),
        MogeSource("moge/model/__init__.py", 621, "402d26d194a06b3708a720997c7596721d34fd4f039d893d22a49102ffb37f95"),
        MogeSource("moge/model/modules/conv_stack.py", 8_806, "871c8cacf44814a483948a8ffeb6d58ff7b606fcde043b6737a6a786ec4124c3"),
        MogeSource("moge/model/modules/dinov2/__init__.py", 218, "0d2b87b7e71c7f7279ccc4b4f8b541d26071425284a0ea01a5a435fac4511cfe"),
        MogeSource("moge/model/modules/dinov2/hub/__init__.py", 195, "2932e94a2d67be87b717c49468214c1127be7864aedf37f5891d26be7bc1437f"),
        MogeSource("moge/model/modules/dinov2/hub/backbones.py", 4_991, "11c3b7e3da2a843ba5953191e8fc2027b37490313dfb315c0d4ad1a0ea31d27d"),
        MogeSource("moge/model/modules/dinov2/hub/utils.py", 1_260, "c0533919016531b320bf9aef7cd7001249bc8ef8957cdb29246c15b67d5abdf8"),
        MogeSource("moge/model/modules/dinov2/layers/__init__.py", 393, "fd1e75383af9bf7d44c28f3ba3c58d48598fc16012665d463ff6178c4dcde188"),
        MogeSource("moge/model/modules/dinov2/layers/attention.py", 1_675, "69ac7cc7cbf37f3bc0a9a7808af1ec3d4919341e1d1705f0e962b9ac68a63159"),
        MogeSource("moge/model/modules/dinov2/layers/block.py", 4_124, "62acf7c26453641de811994c4ee03dc7608c3b21b6e22484f09ebd158c12862c"),
        MogeSource("moge/model/modules/dinov2/layers/dino_head.py", 2_007, "9fdb1fa61c0609dc0876f711f9d0d828c33bf9fd972aab3d9c968d44e16b98d1"),
        MogeSource("moge/model/modules/dinov2/layers/drop_path.py", 1_157, "b9f8236e86054b9d9a71275efcad2a9ecaa1f86b529d4b8d6109ddb5e806f67a"),
        MogeSource("moge/model/modules/dinov2/layers/layer_scale.py", 820, "abb7bbfae152a9de2e6d0961ab5e75c79428e849281bfe50dd07b66b54b485d1"),
        MogeSource("moge/model/modules/dinov2/layers/mlp.py", 1_269, "255825c73b60a916dd00eb1e38aacbcdbf316e40d6a005efb46e245b7edb43aa"),
        MogeSource("moge/model/modules/dinov2/layers/patch_embed.py", 2_829, "40da6add3d811198ea3e17cb99cdd4e5cda59e369efbbe3d18d89308618cf142"),
        MogeSource("moge/model/modules/dinov2/layers/swiglu_ffn.py", 2_188, "4c75f68d902cf497cb51e770ab8720057fa9957dd4c93da83aaf4f8893d14538"),
        MogeSource("moge/model/modules/dinov2/models/__init__.py", 1_486, "87b360c71997314f41be1c497cc42326fc32617d3a2840f2f19d3795ca8b85ee"),
        MogeSource("moge/model/modules/dinov2/models/vision_transformer.py", 14_237, "3252299a8de0134f48aa18191ece68092ed62191a5f9589254262f4a6c98ada6"),
        MogeSource("moge/model/modules/dinov2_encoder.py", 3_261, "18db83e4198f6bb46eae483295ed4d58c75f752ba5ac2245672d7d2e180c018e"),
        MogeSource("moge/model/modules/mlp.py", 421, "fa31829198b13f83a5cc89d8854bc9de1bc0c34655631f2a69af94d6fbf80eb3"),
        MogeSource("moge/model/utils.py", 2_449, "efa9338c20543d3b0a736c5d42b846bdcaf3bc5912ffbc594fda71431daf22dd"),
        MogeSource("moge/model/v2.py", 15_372, "d70c1be8c7c62770a98bbf9e7c84e7c6d536eb1cf31ac78fcc136d36a0eaab3f"),
        MogeSource("moge/utils/geometry_numpy.py", 14_906, "1e648d22a4f45392d8fbb25ce8e8287e2f62fd0222df4cfa697eaad4509e935b"),
        MogeSource("moge/utils/geometry_torch.py", 16_850, "1fd013761c30a411dc48b08031925518b980ab53c323a85e9d86e8a95c98c43f"),
        MogeSource("moge/utils/tools.py", 8_682, "06db2d34227318edb6e5319ad677b84cf6a8b3c6a34e698d6620f3fcfb6899ee"),
        UtilsSource("LICENSE", 1_074, "197b6e9eeec3ebf5ff80edc89c0eecc9f33fff0b9074500c042ce67ff6665d3d"),
        UtilsSource("utils3d_moge/__init__.py", 890, "fd78bfc0aef28e2b745aa687bc4c37f307e1873f41967cf80e14f3bbc8d784da"),
        UtilsSource("utils3d_moge/helpers.py", 7_137, "dab38bd7b5b0c3f160abf2a336ac1345b8d3169e048263245afa6160481bdb11"),
        UtilsSource("utils3d_moge/interface/__init__.py", 47_715, "dcffd0e61008a36f1598d0d5001e5f9777bf1f078592b7fe130a0be67ce7a041"),
        UtilsSource("utils3d_moge/torch/__init__.py", 762, "f4622acd5dc6f939f5de06f89399255b3ba3358ad949dcfc5759f4b44c3e23cd"),
        UtilsSource("utils3d_moge/torch/_maps.__all__.py", 515, "bf881fdb66c73d338d815308fea145942b0dbbb45fe73278762fa665addc127c"),
        UtilsSource("utils3d_moge/torch/_mesh.__all__.py", 749, "7fa9ca568a09eeb7b827df8d74597b10176cdfaaab68cf77401721896cb5573c"),
        UtilsSource("utils3d_moge/torch/_pose.__all__.py", 380, "c71b9e87981228a4e222b9ce3d1316766174b514e11af8e028c7a09dbdd13d0d"),
        UtilsSource("utils3d_moge/torch/_rasterization.__all__.py", 184, "2ec86f1377ed8a295ed1dc88a8e678a83985f4717bcf155600077eb865643204"),
        UtilsSource("utils3d_moge/torch/_segment_ops.__all__.py", 466, "ecd717661ad1ef71d2ba602c46cbd2981f1a45e9a9c20a2b1ded18ddd66efe29"),
        UtilsSource("utils3d_moge/torch/_transforms.__all__.py", 1_417, "0755e6bebedf9dba6ad5016d02d643436f90a2f2992130b3a025b7b36a3f9035"),
        UtilsSource("utils3d_moge/torch/_utils.__all__.py", 433, "176b4a67b64e4c3bd740abca6903237b1c8ffd5bbc3ef293d7aa3ad4db48c69d"),
        UtilsSource("utils3d_moge/torch/helpers.py", 4_375, "6b491bcd43b0fc26b60d4ffbb7d6a87e511f07e15e374509cd62722fec9bff48"),
        UtilsSource("utils3d_moge/torch/maps.py", 35_938, "260c0f1369416fd7774a842703f17bd5f2c5bdffa13a2f3aea169b5bd387bf6a"),
        UtilsSource("utils3d_moge/torch/mesh.py", 38_187, "4e04f364e22ace5ae4da04426566ca838ed4cc7a4c46218d1befcb1072a1f715"),
        UtilsSource("utils3d_moge/torch/segment_ops.py", 31_366, "19f7aaddc038c3f8b2920ae6e25376149108f1d5f4f5586c6780184f194f7206"),
        UtilsSource("utils3d_moge/torch/transforms.py", 52_899, "2dcfbf16e037d9afe93656b821eb8b08f90312db6f39125cd4e3c72850f62f77"),
        UtilsSource("utils3d_moge/torch/utils.py", 23_715, "c33b6b3073749bc37202e111713df054ad699a0564d8965d5e8075fef56b1b02"),
    ];
}
