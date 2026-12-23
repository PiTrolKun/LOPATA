using System.IO;
using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services.PhotoNarrator;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VideoRepair;

internal static class VideoRepairCatalog
{
    internal const string ControlId = "video-h3-controlnet-union-2";
    private const string Revision = "4b53a35191437de05370da548e59aeabe2a5a09a";
    private const string Repository = "Comfy-Org/MiniMax-H3";
    private const string ControlFile = "model_patches/minimax_h3_fun_controlnet_union_2.0_pruned_int8_convrot.safetensors";

    // Both profiles need the 0.47.0 H3 editing nodes. Neither uses the generation
    // preview, acceleration or upscaling passes. Keep the existing shared IDs.
    internal static ManagedModelArtifactCard[] Cards(string modelsRoot, bool lite, bool controlNet)
    {
        var addresses = ModelStorageAddresses.Current.Read();
        var cards = VideoH3Catalog.RuntimeCards(modelsRoot, maintenance: true, lite: lite)
            .Where(c => c.ModelArtifactId is "video-h3-models" or "video-h3-source-timeline" or VideoH3Catalog.Comfy047Id
                or VideoH3RuntimeCatalog.Id or VideoH3RuntimeCatalog.MaintenanceId
                || c.ModelArtifactId.StartsWith("video-h3lite-", StringComparison.Ordinal)).ToList();
        if (controlNet) cards.Add(Control(Path.GetFullPath(modelsRoot)));
        foreach (var card in cards)
        {
            ModelStorageAddresses.Apply(card, addresses);
            card.Consumers.Add(new() { Id = "video_repair", DisplayName = "Video Repair", Kind = "scenario" });
        }
        return [.. cards];
    }

    internal static string? ControlPath(IEnumerable<ManagedModelArtifactCard> cards) =>
        cards.SingleOrDefault(c => c.ModelArtifactId == ControlId) is { } card
            ? Path.Combine(card.InstallDirectory, ControlFile) : null;

    private static ManagedModelArtifactCard Control(string root) => new()
    {
        ModelArtifactId = ControlId, DisplayName = "H3 · Fun ControlNet Union 2.0 INT8", Family = "MiniMax H3",
        Provider = "ComfyUI", RepositoryId = Repository, Revision = Revision, Format = "safetensors",
        License = "MiniMax H3 Community License Agreement", Role = ManagedModelRoles.Tool,
        SourcePage = $"https://huggingface.co/{Repository}/tree/{Revision}/model_patches",
        IsManaged = true, IsPinned = true, CanRemoveFiles = false, Origin = ManagedModelOrigins.PredefinedScenario,
        ModelsRoot = root, InstallDirectory = Path.Combine(root, "Video", "H3", ControlId, Revision),
        Files = [new()
        {
            RelativePath = ControlFile, SourceUrl = $"https://huggingface.co/{Repository}/resolve/{Revision}/{ControlFile}",
            SizeBytes = 4_531_220_608L, Sha256 = "890af58bb350f0c2f6c409b1c67ea8f4196654297d037769b72de1e6f504c612",
            Purpose = "h3-acquisition", IsRequired = true
        }]
    };

    internal static Dictionary<string, string> Folders(VideoH3Environment environment, bool lite)
    {
        if (lite) return VideoH3Profile.Folders(environment, true);
        var root = environment.Cards.Single(c => c.ModelArtifactId == "video-h3-models").InstallDirectory;
        return new[] { "diffusion_models", "text_encoders", "vae" }.ToDictionary(name => name, name => Path.Combine(root, name));
    }

    internal static OutputModelUse[] Models(VideoH3Environment environment, bool lite, bool expression)
    {
        var roles = VideoH3Profile.Models(lite).Where(kv => kv.Value.Length > 0)
            .ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.OrdinalIgnoreCase);
        roles.Add(Path.GetFileName(ControlFile), "ControlNet");
        var models = environment.Cards.SelectMany(c => c.Files.Where(f => roles.ContainsKey(Path.GetFileName(f.RelativePath)))
            .Select(f => new OutputModelUse(c.ModelArtifactId + "/" + f.RelativePath, f.RelativePath, c.Revision,
                roles[Path.GetFileName(f.RelativePath)]))).OrderByDescending(model => model.Role == "Diffusion").ToArray();
        return expression ? [.. models, new(PhotoNarratorRuntime.FaceId, PhotoNarratorRuntime.Face.Name,
            PhotoNarratorRuntime.FaceRevision, "face-landmarking")] : models;
    }

    private const string Prefix = "AIHub.VideoRepair.";
    internal static string Tools => Path.Combine(AppContext.BaseDirectory, "Tools", "VideoRepair");
    private static readonly Lazy<PinnedTreeFile[]> Scripts = new(() => typeof(VideoRepairCatalog).Assembly
        .GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal) && n.EndsWith(".py", StringComparison.Ordinal))
        .Select(n => Pin(n[Prefix.Length..], n)).ToArray());

    private static PinnedTreeFile Pin(string name, string resource)
    {
        using var stream = typeof(VideoRepairCatalog).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("VideoEditor.RuntimeMissing");
        return new(name, stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
    }

    internal static string Script(string name)
    {
        if (!Scripts.Value.Any(file => file.Path == name)) throw new InvalidDataException("VideoEditor.RuntimeMissing");
        return Path.Combine(Tools, name);
    }

    internal static async Task VerifyToolsAsync(bool h3, CancellationToken token, Action<string>? log = null)
    {
        _ = Script("media.py");
        _ = Script("vrp_video.py");
        _ = Script("vrp_cut.py");
        _ = Script("vrp_masks.py");
        _ = Script("vrp_surface.py");
        if (h3)
        {
            _ = Script("worker.py");
            _ = Script("repair_frames.py");
            _ = Script("repair_inference.py");
            _ = Script("repair_memory.py");
            _ = Script("repair_detail.py");
            _ = Script("repair_expression.py");
            await RuntimeFileAudit.VerifyAsync("Video.Repair.H3", Path.Combine(AppContext.BaseDirectory, "Tools"),
                ApplicationBuildVersion.Value, [Pin("h3_native.py", "AIHub.H3Native"), Pin("h3_memory.py", "AIHub.H3Memory")], token, log);
        }
        await RuntimeFileAudit.VerifyAsync("Video.Repair.Scripts", Tools, ApplicationBuildVersion.Value, Scripts.Value, token, log);
    }
}
