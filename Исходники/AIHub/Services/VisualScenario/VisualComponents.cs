using System.IO;
using AIHub.Models;
using AIHub.Services.OfficeReader;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VisualScenario;

internal sealed record VisualPair(string Advisor, string Artist, bool Confirmed = false);

internal sealed partial class VisualComponents(StorageSettings settings, int parallel, IModelUsageGuard? usageGuard = null)
{
    internal const string Core = ManagedModelCatalog.CoreArtifactId;
    internal const string Literary = ManagedModelCatalog.OmniGammaArtifactId;
    internal const string Gemma = ManagedModelCatalog.LetItOutArtifactId;
    internal const string Base = "qwen-image-21-base-gguf";
    internal const string Turbo = "qwen-image-21-turbo-int8";
    internal const string Realism = IdeogramSession.ModelId;
    private const string VisionEncoder = "generation-qwen-image-21-vision-gguf";
    private const string Revision = "f982a07559d4a2f6c8744d840bf6fccab30eea96";
    private const string Repository = "Qwen/Qwen3-VL-8B-Instruct-GGUF";
    private const string Projector = "mmproj-Qwen3VL-8B-Instruct-F16.gguf";

    internal static readonly string[] Advisors = [Core, Literary, Gemma, VisualSenseNova.Id];
    internal static readonly string[] Artists = [Base, Turbo, VisualSenseNova.Id, Realism];
    internal string Root { get; } = settings.Models.Locations.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Path))?.Path ?? "";
    private readonly ManagedModelLibraryStore _library = new();

    internal static int ImageLimit(string artist) => artist switch
    {
        Realism => IdeogramReferences.Limit,
        Base => 10,
        _ => 4
    };

    internal static (int Width, int Height) ArtistSize(ImageGenerationModel model, int width, int height, int longest) =>
        model.Id == Realism ? IdeogramSizes.Fit(width, height, longest)
            : ImageGenerationDimensions.Fit(width, height, longest, model.MaximumSide);

    internal static string? ArtistRevision(string artist, IReadOnlyList<ManagedModelArtifactCard> cards)
    {
        if (artist == VisualSenseNova.Id) return VisualSenseNova.Revision;
        var purpose = artist == Realism ? "model" : "diffusion";
        return cards.FirstOrDefault(card => card.Files.Any(file => file.Purpose == purpose))?.Revision;
    }

    internal static bool CanSeeImages(string id) => id is Gemma or VisualSenseNova.Id;
    internal string AdvisorName(string id) => id == Literary ? LiteraryModelLocation.DisplayName : AdvisorCard(id).DisplayName;
    internal OutputModelUse AdvisorUse(string id) => new(id, AdvisorName(id), AdvisorCard(id).Revision, "visual-scenario/advisor");

    private ManagedModelArtifactCard AdvisorCard(string id)
    {
        if (!Advisors.Contains(id)) throw new InvalidDataException("Visual.InvalidProject");
        if (id == VisualSenseNova.Id) return VisualSenseNova.Card(Root);
        return _library.Load(id) is { IsManaged: true } card ? card
            : ManagedModelCatalog.CreatePredefined(settings).Single(item => item.ModelArtifactId == id);
    }

    private string AdvisorPath(string id)
    {
        var card = AdvisorCard(id);
        return Path.Combine(card.InstallDirectory, card.Files.First(file => file.Purpose is "main_model" or "executor_model").RelativePath);
    }

    internal bool AdvisorPresent(string id)
    {
        if (id == VisualSenseNova.Id) return VisualSenseNova.Present(Root);
        if (id == Gemma && !NativeRuntimeReleasePolicy.UsesManagedNative(EngineSetSelection.ActiveId)) return false;
        if (!File.Exists(id == Literary ? LiteraryModelLocation.DownloadPath : AdvisorPath(id))
            && (id != Literary || !File.Exists(AdvisorPath(id)) && !File.Exists(LiteraryModelLocation.ConfigurationPath)))
            return false;
        if (id == Gemma)
        {
            var card = ManagedModelCatalog.CreateLetItOutVision(AdvisorCard(id).ModelsRoot);
            if (!File.Exists(Path.Combine(card.InstallDirectory, card.Files[0].RelativePath))) return false;
        }
        return LlamaRuntimeSelector.InstalledBundles().Count > 0;
    }

    internal bool ArtistPresent(string id) => ArtistPresent(id, images: true);

    internal bool ArtistPresent(string id, bool images)
    {
        if (id == VisualSenseNova.Id) return VisualSenseNova.Present(Root);
        if (string.IsNullOrWhiteSpace(Root) || !Artists.Contains(id)) return false;
        var model = ImageGenerationCatalog.Get(id);
        if (!ImageGenerationCatalog.SupportsEngineSet(model, EngineSetSelection.ActiveId)) return false;
        var cards = ImageGenerationCatalog.CreateCards(Root, _library.Addresses).Where(card => model.Components.Contains(card.ModelArtifactId));
        if (id == Realism)
            return cards.Append(_library.Addresses.Resolve(VideoH3RuntimeCatalog.Card(Root)))
                .Append(_library.Addresses.Resolve(VideoH3RuntimeCatalog.Card(Root, maintenance: true)))
                .All(IdeogramSession.Complete);
        if (SdRuntimeSelector.AvailableExecutable() is null) return false;
        return cards.All(card => card.Files.All(file => File.Exists(Path.Combine(card.InstallDirectory, file.RelativePath))))
            && (!images || id != Base || File.Exists(Path.Combine(VisionDirectory, Projector)));
    }

    internal async Task<string?> PrepareAdvisorAsync(string id, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        if (string.IsNullOrWhiteSpace(Root)) throw new InvalidOperationException("Generation.StorageRequired");
        if (id == VisualSenseNova.Id)
            return (await VisualSenseNova.PrepareAsync(Root, _library, parallel, download, progress, token))?.InstallDirectory;
        if (id == Gemma && !NativeRuntimeReleasePolicy.UsesManagedNative(EngineSetSelection.ActiveId))
            throw new InvalidOperationException("LetItOut.Preparation.EngineRequired");
        string path;
        if (id == Literary)
        {
            await ComponentLicenseGate.EnsureAsync(Literary, token);
            try { path = await LiteraryModelLocation.ResolveAsync(token); }
            catch (Exception error) when (error is FileNotFoundException or InvalidDataException)
            {
                if (!download) return null;
                var destination = LiteraryModelLocation.DownloadPath;
                var report = new Progress<double>(ratio => progress?.Report(new(Literary, LiteraryModelLocation.FileName,
                    (long)(ratio * LiteraryModelLocation.SizeBytes), LiteraryModelLocation.SizeBytes, 0, "downloading")));
                await LiteraryArtifactDownload.GetAsync(new Uri(LiteraryModelLocation.DownloadUrl), destination,
                    LiteraryModelLocation.SizeBytes, LiteraryModelLocation.Sha256, "sha256", report, token);
                path = await LiteraryModelLocation.ResolveAsync(token);
            }
        }
        else
        {
            using var prepare = new ReaderTextPreparation(_library) { ParallelConnections = parallel };
            if (!await prepare.PrepareAsync(AdvisorCard(id), download, progress, token)) return null;
            path = AdvisorPath(id);
            if (id == Gemma && !await LetItOutVision.PrepareAsync(path, download, progress, token)) return null;
        }
        if (LlamaRuntimeSelector.InstalledBundles().Count > 0) return path;
        if (!download) return null;
        if (NativeRuntimeReleasePolicy.UsesManagedNative(EngineSetSelection.ActiveId))
        {
            await DownloadEngineSetAsync(progress, token);
        }
        else
        {
            var report = new Progress<ComponentDownloadProgress>(item => progress?.Report(new(item.ComponentId,
                "llama.cpp", item.DownloadedBytes, item.TotalBytes, item.BytesPerSecond, item.Stage)));
            await new ComponentManager().DownloadAndInstallAsync(HardwareRuntimeCatalog.LlamaCpuId, report, token);
        }
        return LlamaRuntimeSelector.InstalledBundles().Count > 0 ? path : null;
    }

    internal async Task<IReadOnlyList<ManagedModelArtifactCard>?> PrepareArtistAsync(string id, bool images, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        if (!Artists.Contains(id)) throw new InvalidDataException("Visual.InvalidProject");
        if (id == VisualSenseNova.Id)
            return await VisualSenseNova.PrepareAsync(Root, _library, parallel, download, progress, token) is { } sense ? [sense] : null;
        if (!ImageGenerationCatalog.SupportsEngineSet(ImageGenerationCatalog.Get(id), EngineSetSelection.ActiveId))
            throw new InvalidOperationException("Generation.Qwen.EngineSetRequired");
        if (id != Realism && SdRuntimeSelector.AvailableExecutable() is null)
        {
            if (!download) return null;
            await DownloadEngineSetAsync(progress, token);
            if (SdRuntimeSelector.AvailableExecutable() is null) return null;
        }
        using var generation = new ImageGenerationInstallation(_library) { MaximumParallelConnections = parallel };
        IReadOnlyList<ManagedModelArtifactCard> cards;
        try { cards = await generation.PrepareAsync(Root, id, download, progress, token); }
        catch (InvalidOperationException error) when (!download && error.Message == "Generation.DownloadRequired") { return null; }
        if (!images || id != Base) return cards;
        var vision = await PrepareArtistProjectorAsync(download, progress, token);
        return vision is null ? null : [.. cards, vision];
    }

    internal async Task<ManagedModelArtifactCard?> PrepareArtistProjectorAsync(bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        if (!download && !File.Exists(Path.Combine(VisionDirectory, Projector))) return null;
        var vision = ArtistProjectorCard(Root);
        await ComponentLicenseGate.EnsureAsync(VisionEncoder, token);
        _library.Upsert(vision);
        using var acquisition = new ManagedModelAcquisitionService(_library) { MaximumParallelConnections = parallel };
        vision = await acquisition.VerifyAsync(VisionEncoder, progress, token);
        if (vision.Status != ManagedModelStatuses.Installed && download)
            vision = await acquisition.DownloadAsync(VisionEncoder, progress, token);
        return vision.Status == ManagedModelStatuses.Installed ? vision : null;
    }

    internal static ManagedModelArtifactCard ArtistProjectorCard(string root) => new()
        {
            ModelArtifactId = VisionEncoder, DisplayName = "Qwen3-VL-8B image projector",
            RepositoryId = Repository, Revision = Revision, License = "Apache-2.0",
            Provider = "Hugging Face", SourcePage = "https://huggingface.co/" + Repository,
            Role = ManagedModelRoles.Tool, Format = "GGUF", IsManaged = true,
            CanRemoveFiles = true, ModelsRoot = root,
            InstallDirectory = ProjectorDirectory(root),
            Origin = ManagedModelOrigins.PredefinedScenario, RuntimeBackend = "stable-diffusion.cpp",
            Files = [new() { RelativePath = Projector, SourceUrl = $"https://huggingface.co/{Repository}/resolve/{Revision}/{Projector}",
                SizeBytes = 1159029824, Sha256 = "ca524100ebf825c9a870db1c580d03879e0da0ab2541697e2458e64891cf9d38", Purpose = "llm_vision" }]
        };
    private string VisionDirectory => ProjectorDirectory(Root);
    private static string ProjectorDirectory(string root) => Path.Combine(root, "ImageGeneration", VisionEncoder, Revision[..12]);

    internal static async Task DownloadEngineSetAsync(IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        var sets = EngineSetService.Shared;
        var active = EngineSetSelection.ActiveId;
        var id = NativeRuntimeReleasePolicy.UsesManagedNative(active) ? active : EngineSetSelection.RecommendedId;
        var selected = sets.GetCatalog().Single(set => set.Id == id);
        await ComponentLicenseGate.EnsureAsync(selected.LicenseIds, token);
        using var installation = ComponentAudit.Installation();
        await sets.DownloadAsync(selected.Id, progress, token);
    }
}
