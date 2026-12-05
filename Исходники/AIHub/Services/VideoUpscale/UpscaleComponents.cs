using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.VideoEditor;
using AIHub.Services.SongClip;

namespace AIHub.Services.VideoUpscale;

internal sealed class UpscaleComponents : IDisposable
{
    internal const string VisualEnhancerLegacyId = "video-upscale-visual-enhancer";
    internal const string VisualEnhancerCurrentId = "video-upscale-visual-enhancer-275";
    internal const string VisualEnhancerCurrent = "27.5";

    internal static bool IsVisualEnhancer(string id) => id is VisualEnhancerLegacyId or VisualEnhancerCurrentId;

    internal const string FlashRevision = "ac60d1e3a5dc0a6a24c4057b672e22b588145cce";
    internal const string WeightRevision = "46b79520946ac67dec94d1566490690953c7debc";
    internal const string IntRevision = "56c806f1357d90c8a0b4b054e21bcefe3cb9ac1d";
    private readonly ManagedModelLibraryStore _store = new();
    private readonly ManagedModelAcquisitionService _download;
    internal UpscaleComponents(int parallel = 4)
    {
        _download = new(_store) { MaximumParallelConnections = parallel };
    }
    private sealed record Weight(string Role, string RelativePath, string SourceUrl, long SizeBytes, string Sha256, string Purpose);
    private static T Read<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Tools", "VideoUpscale", file)))!;
    internal static IReadOnlyList<ManagedModelArtifactCard> Cards(string root, UpscaleProject project)
    {
        List<ManagedModelArtifactCard> cards = [];
        var flash = project.Steps.Where(s => s.Enabled && s.Engine == UpscaleEngine.Flash).ToArray();
        if (flash.Length > 0) {
            cards.Add(Card(root, "video-upscale-flash-runtime", "FlashVSR+ · Python CUDA runtime", "python-3.10.18-torch-2.7-cu128-1", Read<List<ManagedModelArtifactFile>>("runtime.json"), "PSF; BSD; Apache-2.0; MIT; NVIDIA CUDA", "https://pytorch.org/"));
            cards.Add(Card(root, "video-upscale-flash-source", "FlashVSR+ · T8 ModelHandle", FlashRevision,
                [new() { RelativePath = "source.zip", SourceUrl = "https://codeload.github.com/T8mars/Comfyui-Flashvsr-Plus-T8/zip/" + FlashRevision, SizeBytes = 17340225, Sha256 = "15804913d2429097a98c22e43b7268d798cc0757febd7752daf513f70fde131c", Purpose = "source" }], "Apache-2.0", "https://github.com/T8mars/Comfyui-Flashvsr-Plus-T8"));
            var weights = Read<List<Weight>>("weights.json");
            foreach (var step in flash.DistinctBy(s => (s.Get("mode", "turbo"), s.Get("precision", "int8_convrot") == "int8_convrot"))) {
                var mode = step.Get("mode", "turbo"); var quant = step.Get("precision", "int8_convrot") == "int8_convrot";
                var roles = new[] { mode + (quant ? "_int8_convrot" : "_dit"), mode + "_lq", "tiny" };
                cards.Add(Card(root, WeightId(step), "FlashVSR+ " + mode + (quant ? " INT8" : " BF16/FP16"), quant ? IntRevision : WeightRevision,
                    weights.Where(w => roles.Contains(w.Role)).Select(w => new ManagedModelArtifactFile { RelativePath = w.RelativePath, SourceUrl = w.SourceUrl, SizeBytes = w.SizeBytes, Sha256 = w.Sha256, Purpose = "model" }).ToList(), "Apache-2.0", "https://huggingface.co/ruchangyao/FlashVSR_plus"));
            }
        }
        if (project.Steps.Any(s => s.Enabled && s.Engine == UpscaleEngine.Deno))
            cards.Add(SongClipDenoComponents.VfxCard(root));
        if (project.Steps.Any(s => s.Enabled && s.Engine == UpscaleEngine.Kandinsky))
            cards.AddRange(KandinskyVsr.Cards(root));
        if (project.Steps.Any(s => s.Enabled && UsesVisualEnhancer(s.Engine)))
        {
            var (id, version, bytes, sha) = project.VisualEnhancerVersion switch
            {
                null or "21.0" => (VisualEnhancerLegacyId, "21.0", 824005214L, "a28ea3ae0f3c3fcaa5100fdc0025b60f26236ac2b30107e7e5fad0cb0d25573d"),
                VisualEnhancerCurrent => (VisualEnhancerCurrentId, VisualEnhancerCurrent, 790356165L, "45907fa5bc39356426363fec88423b26c3e57c9f242c5d9338035da6ba5474d7"),
                _ => throw new InvalidDataException("VideoUpscale.InvalidProject")
            };
            const string page = "https://github.com/Merserk/dlss5-visual-enhancer";
            var file = $"Visual.Enhancer.v{version}.zip";
            cards.Add(Card(root, id, "Visual Enhancer CLI · NVIDIA RTX/VFX/NR", version,
                [new() { RelativePath = file, SourceUrl = $"{page}/releases/download/v{version}/{file}", SizeBytes = bytes, Sha256 = sha, Purpose = "runtime" }],
                "Visual Enhancer custom licence; NVIDIA proprietary components", page));
        }
        return cards;
    }

    internal static bool UsesVisualEnhancer(UpscaleEngine engine) =>
        engine is UpscaleEngine.NeuralRendering or UpscaleEngine.RtxVideo or UpscaleEngine.DlssSr or UpscaleEngine.VfxVsr or UpscaleEngine.VfxUpscale;
    private static ManagedModelArtifactCard Card(string root, string id, string name, string revision, List<ManagedModelArtifactFile> files, string license, string page) => new() {
        ModelArtifactId = id, Family = "Video upscale", DisplayName = name, Role = ManagedModelRoles.Tool, Provider = "Upstream", RepositoryId = page,
        Revision = revision, License = license, SourcePage = page, Format = "Pinned runtime / weights", IsManaged = true, CanRemoveFiles = true,
        ModelsRoot = root, InstallDirectory = Path.Combine(root, "VideoUpscale", id, revision), Origin = ManagedModelOrigins.PredefinedScenario,
        Consumers = [new() { Id = "video_upscale", DisplayName = "Апскейл видео / Video upscale", Kind = "utility" }], Files = files };
    internal static string WeightId(UpscaleStep s) => "video-upscale-flash-" + s.Get("mode", "turbo") + (s.Get("precision", "int8_convrot") == "int8_convrot" ? "-int8" : "-float");
    internal async Task<bool> PrepareAsync(string root, UpscaleProject project, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token, bool includeKandinsky = true)
    {
        using var audit = ComponentAudit.CaptureOperation();
        if (!Path.IsPathFullyQualified(root)) throw new InvalidOperationException("VideoEditor.StorageRequired");
        var cards = Cards(root, project).Where(c => !KandinskyVsr.IsCard(c.ModelArtifactId)).ToArray();
        await ComponentLicenseGate.EnsureAsync(cards.Select(c => c.ModelArtifactId).ToArray(), token);
        var ready = true;
        foreach (var card in cards) {
            var old = _store.Load(card.ModelArtifactId);
            _store.Upsert(old is not null && old.Revision == card.Revision && old.InstallDirectory == card.InstallDirectory ? old : card);
            progress?.Report(new(card.ModelArtifactId, "", 0, 0, 0, "verifying"));
            var actual = await _download.VerifyAsync(card.ModelArtifactId, progress, token);
            var fetched = actual.Status != ManagedModelStatuses.Installed && download;
            if (fetched) actual = await _download.DownloadAsync(card.ModelArtifactId, progress, token);
            if (actual.Status != ManagedModelStatuses.Installed) { ready = false; continue; }
            if (card.ModelArtifactId == SongClipDenoComponents.VfxId) {
                await SongClipDenoComponents.PrepareVfxAsync(actual, token);
            } else if (card.Files.Any(f => f.Purpose != "model")) {
                void Report(string stage) => progress?.Report(new(card.ModelArtifactId, "", 0, 0, 0, stage));
                Task<string> PrepareRuntime(bool reinstall) =>
                    Task.Run(() => UpscaleRuntime.PrepareAsync(actual, token, reinstall, Report), token);
                try { await PrepareRuntime(fetched); }
                catch (Exception error) when (error is IOException or InvalidDataException) {
                    if (!download) ready = false;
                    else if (!fetched) await PrepareRuntime(true);
                    else throw;
                }
            }
        }
        if (includeKandinsky && project.Steps.Any(s => s.Enabled && s.Engine == UpscaleEngine.Kandinsky))
            ready &= await KandinskyVsr.PrepareAsync(root, download, progress, token) is not null;
        return ready;
    }
    public void Dispose() => _download.Dispose();
}
