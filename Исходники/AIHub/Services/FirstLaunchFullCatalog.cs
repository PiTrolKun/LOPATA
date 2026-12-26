using System.IO;
using AIHub.Models;
using AIHub.Services.Books.Smart;
using AIHub.Services.ImageLora;
using AIHub.Services.MusicLora;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;
using AIHub.Services.VisualScenario;

namespace AIHub.Services;

internal static class FirstLaunchFullCatalog
{
    internal const string Reranker = "bge-reranker-v2-m3-tool";
    internal const string EngineSetPrefix = "startup-engine-set-";

    internal static Dictionary<string, FirstLaunchPart> Inspect(ComponentManager manager, CoreModelManager core,
        ToolModelManager tools, StorageSettings settings)
    {
        var root = settings.Models.Locations.First().Path;
        var library = new ManagedModelLibraryStore();
        var parts = FirstLaunchPlan.Inspect(manager, core, settings, [new("Core", null, [], NeedsCore: true)]);
        var statuses = manager.GetStatus().ToDictionary(item => item.Entry.Id);
        var catalog = ComponentCatalog.ResolveDependencies(ComponentCatalog.All.Where(IsDownloadable).Select(entry => entry.Id));
        foreach (var entry in catalog.Where(IsDownloadable))
            parts.TryAdd(entry.Id, FirstLaunchPlan.InspectComponent(manager, entry, statuses.GetValueOrDefault(entry.Id)));

        var kitten = FirstLaunchPlan.InspectKitten(root);
        parts.Add(kitten.Id, kitten);
        var kittenIds = VideoModelPreparation.Cards(root, FirstLaunchPlan.KittenNeed()).Select(card => card.ModelArtifactId).ToHashSet();
        parts.Add(Reranker, new(Reranker, ToolModelManager.RerankerDisplayName, "huggingface.co",
            ToolModelManager.RerankerTotalBytes, ToolModelManager.RerankerTotalBytes, root, root,
            tools.IsRerankerInstalled(settings)));

        var componentIds = catalog.Select(entry => entry.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var card in Models(root, settings).Concat(library.LoadAll()).Where(IsDownloadable)
                     .DistinctBy(card => card.ModelArtifactId, StringComparer.OrdinalIgnoreCase))
        {
            if (kittenIds.Contains(card.ModelArtifactId) || componentIds.Contains(card.ModelArtifactId)
                || card.ModelArtifactId is ManagedModelCatalog.CoreArtifactId or Reranker
                || card.RepositoryId.Equals("BAAI/bge-reranker-v2-m3", StringComparison.OrdinalIgnoreCase))
                continue;
            parts.TryAdd(card.ModelArtifactId, FirstLaunchPlan.InspectManaged(card, library));
        }
        return parts;
    }

    private static bool IsDownloadable(ComponentCatalogEntry entry) => !entry.IsBuiltIn && !entry.IsPlanned
        && (entry.DeliveryKind == ComponentDeliveryKinds.PythonProfile || IsRemote(entry.DownloadUrl));

    private static bool IsDownloadable(ManagedModelArtifactCard card) => card.IsManaged && card.SupportsDirectDownload
        && Path.IsPathFullyQualified(card.InstallDirectory) && card.Files.Any(file => file.IsRequired)
        && card.Files.Where(file => file.IsRequired).All(file => file.SizeBytes > 0 && IsRemote(file.SourceUrl));

    private static bool IsRemote(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https";

    internal static IEnumerable<string> LicenseIds(FirstLaunchPart part)
    {
        if (part.ScenarioAsset is { } scenario)
            return scenario.LicenseIds;
        if (part.Id == FirstLaunchPlan.Kitten)
            return VideoModelPreparation.Cards(part.InstallFolder, FirstLaunchPlan.KittenNeed()).Select(card => card.ModelArtifactId);
        if (part.Id == FirstLaunchPlan.Core)
            return [ManagedModelCatalog.CoreArtifactId];
        if (MusicFlashCatalog.IsFlash(part.Id))
            return MusicFlashCatalog.Components;
        if (part.Id.StartsWith(EngineSetPrefix, StringComparison.Ordinal))
            return EngineSetService.Shared.GetCatalog().Single(set => set.Id == part.Id[EngineSetPrefix.Length..]).LicenseIds;
        if (ComponentCatalog.Find(part.Id) is { LicenseIds.Count: > 0 } component)
            return component.LicenseIds;
        return [part.Id];
    }

    private static IEnumerable<ManagedModelArtifactCard> Models(string root, StorageSettings settings)
    {
        string[] musicVariants =
        [
            MusicComponentCatalog.ModelId, MusicModelVariants.Bf16, MusicStudioRuntime.Variation,
            MusicFlashCatalog.Variation, MusicAceCatalog.Variation, MusicHeartMuLaCatalog.Variation, MusicDiffRhythmCatalog.Variation,
            .. MusicFtwCatalog.Variations
        ];
        var upscale = new UpscaleProject
        {
            VisualEnhancerVersion = UpscaleComponents.VisualEnhancerCurrent,
            Steps =
            [
                new() { Engine = UpscaleEngine.Deno },
                new() { Engine = UpscaleEngine.DlssSr },
                new() { Engine = UpscaleEngine.Kandinsky },
                .. from mode in new[] { "turbo", "base", "v1" }
                    from precision in new[] { "int8_convrot", "float" }
                    select new UpscaleStep { Engine = UpscaleEngine.Flash, Parameters = new() { ["mode"] = mode, ["precision"] = precision } }
            ]
        };
        return
        [
            .. ManagedModelCatalog.CreatePredefined(settings),
            ManagedModelCatalog.CreateQwen36Executor(root),
            VisualSenseNova.Card(root),
            VisualComponents.ArtistProjectorCard(root),
            .. musicVariants.SelectMany(id => MusicModelVariants.Cards(root, id)),
            .. MusicLoraCatalog.All.Select(definition => definition.Card(root)),
            .. ImageLoraCatalog.All.Where(definition => definition.Supported && definition.Kind != "collection")
                .Select(definition => definition.Card(root)),
            .. ImageUtilityAiCatalog.Artifacts.Select(item => item.MethodId).Distinct()
                .SelectMany(id => ImageUtilityAiCatalog.CreateCards(id, root)),
            .. RagBookModels.Cards(root),
            .. BookSmartOcrCatalog.CreateCards(new(), root),
            .. BookSmartOcrCatalog.CreateCards(new("ovis"), root),
            .. VideoH3Catalog.Cards(root),
            .. VideoH3Catalog.RuntimeCards(root, maintenance: true),
            .. VideoH3LiteCatalog.Cards(root),
            .. VideoLtxCatalog.Cards(root),
            .. VideoVaceRuntime.Cards(root),
            .. VideoWanAlphaCatalog.Cards(root),
            .. SongClipVariantCatalog.VisibleVariants.Where(variant => variant.Available)
                .SelectMany(variant => SongClipVariantCatalog.Cards(variant.Id, root, denoAccelerated: true, maintenanceComfy: true)),
            .. SongClipDenoComponents.Cards(root),
            SongClipDenoCodecOpsd.Card(root),
            SongClipUltraComponents.Adapter(root),
            SongClipUltraImprovements.Was(root), SongClipUltraImprovements.Restore(root),
            .. UpscaleComponents.Cards(root, upscale)
        ];
    }
}
