using AIHub.Models;
using AIHub.Services.AnimatedAssets;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.SongClip;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentModelPlan
{
    internal static IReadOnlyDictionary<string, string[]> Operations { get; } = Catalog();

    private static Dictionary<string, string[]> Catalog()
    {
        var catalog = new Dictionary<string,string[]>
        {
        [ScenarioNavigationCatalog.VideoGeneration] = [VideoH3Catalog.ModelId, VideoH3LiteCatalog.ModelId, VideoVaceCatalog.ModelId, VideoLtxCatalog.ModelId,
            .. VideoGeneratorPlan.AvailableCandidates.SelectMany(model => new[]
                { model.Id + "/deno", model.Id + "/" + AgentProjects.AcceleratedDenoOperation, model.Id + "/" + AgentProjects.TurboDenoOperation })],
        [ScenarioNavigationCatalog.AnimatedAssets] = ["advisor", "artist",
            .. AnimationModelService.Artists.Select(id => "artist/" + id)],
        [ScenarioNavigationCatalog.ThrowingGames] = [.. ThrowingGameItems(new(), 1).Select(item => item.Id)],
        [ScenarioNavigationCatalog.VisualScenario] = [.. VisualComponents.Advisors.Select(id => "advisor/" + id),
            .. VisualComponents.Artists.Select(id => "artist/" + id)],
        [ScenarioNavigationCatalog.CharacterCards] = ["advisor/" + VisualComponents.Gemma, "artist/" + VisualComponents.Realism],
        [ScenarioNavigationCatalog.SongClip] = [.. SongClipVariantCatalog.VisibleVariants.Where(v => v.Available).Select(v => v.Id),
            AgentProjects.AcceleratedDenoOperation, AgentProjects.TurboDenoOperation, AgentProjects.FilmierOperation]
        };
        AddOtherOperations(catalog);
        AddAssistantOperations(catalog);
        return catalog;
    }

    // Enumerating the desktop requirements does not prepare them. Only the selected
    // Prepare delegate is invoked. The agent has no removal operation.
    private static IEnumerable<ProfessionalImagePreparationItem> ThrowingGameItems(StorageSettings storage, int connections) =>
        ThrowingGamePreparation.Items(storage, connections, new DelegateModelUsageGuard(_ => true),
            () => new ThrowingGameExpansion(new VisualComponents(storage, connections)));

    internal static void Validate(string scenario, string operation)
    {
        if (!Operations.TryGetValue(scenario, out var supported) || !supported.Contains(operation, StringComparer.Ordinal))
            throw new ArgumentException("Unknown model operation for this scenario. See modelOperations in lopata_info.");
    }

    internal static ManagedModelArtifactCard[] SongClipCards(string root, string operation)
    {
        if (operation == AgentProjects.FilmierOperation) return SongClipFilmier.Cards(root);
        var accelerated = operation is AgentProjects.AcceleratedDenoOperation or AgentProjects.TurboDenoOperation;
        return SongClipVariantCatalog.Cards(accelerated ? SongClipDeno.Mode : operation, root, accelerated);
    }

    internal static async Task<bool> PrepareAsync(StorageSettings storage, int connections, string scenario, string operation,
        bool download, IProgress<ManagedModelDownloadProgress> progress, CancellationToken token)
    {
        Validate(scenario, operation);
        var root = storage.Models.Locations.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Path))?.Path;
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Generation.StorageRequired");
        using var audit = ComponentAudit.CaptureOperation();
        switch (scenario)
        {
            case ScenarioNavigationCatalog.ThrowingGames:
                token.ThrowIfCancellationRequested();
                var requirement = ThrowingGameItems(storage, connections).Single(item => item.Id == operation);
                return await requirement.Prepare(download, progress, token) == ProfessionalImagePreparationState.Ready;
            case ScenarioNavigationCatalog.AnimatedAssets:
                var animation = new AnimationModelService(storage, connections, key => key);
                if (operation.StartsWith("artist/", StringComparison.Ordinal))
                    animation.SelectArtist(operation["artist/".Length..]);
                return await animation.PrepareSelectedModelAsync(operation != "advisor", download, progress, token);
            case ScenarioNavigationCatalog.VisualScenario or ScenarioNavigationCatalog.CharacterCards:
                var visual = new VisualComponents(storage, connections);
                var id = operation[(operation.IndexOf('/') + 1)..];
                return operation.StartsWith("artist/", StringComparison.Ordinal)
                    ? await visual.PrepareArtistAsync(id, true, download, progress, token) is not null
                    : await visual.PrepareAdvisorAsync(id, download, progress, token) is not null;
            case ScenarioNavigationCatalog.SongClip:
            {
                var cards = SongClipCards(root, operation);
                var filmier = operation == AgentProjects.FilmierOperation;
                if (filmier && !download) return await SongClipFilmier.ReadyAsync(cards, token);
                using var plan = new VideoH3Preparation(root, cards: cards) { ParallelConnections = connections };
                // Like the desktop downloader, a WaveCut repair must disregard stale library receipts.
                using var repair = filmier ? ComponentAudit.ForceFull() : null;
                return await plan.PrepareAsync(download, progress, token);
            }
            case ScenarioNavigationCatalog.VideoGeneration:
                switch (operation)
                {
                    case VideoVaceCatalog.ModelId:
                        using (var plan = new VideoVacePreparation(root) { ParallelConnections = connections })
                            return await plan.PrepareAsync(download, progress, token);
                    case VideoLtxCatalog.ModelId:
                        using (var plan = new VideoLtxPreparation(root) { ParallelConnections = connections })
                            return await plan.PrepareAsync(download, progress, token);
                    default:
                        var parts = operation.Split('/', 2);
                        var lite = parts[0] == VideoH3LiteCatalog.ModelId;
                        ManagedModelArtifactCard[]? cards = VideoH3RuntimeCatalog.UsesMaintenanceComfy
                            ? VideoH3Catalog.RuntimeCards(root, maintenance: true, lite)
                            : lite ? VideoH3LiteCatalog.Cards(root).ToArray() : null;
                        if (parts.Length == 2)
                        {
                            var profile = new VideoH3DenoProfile(parts[1] == AgentProjects.AcceleratedDenoOperation)
                                { Turbo = parts[1] == AgentProjects.TurboDenoOperation };
                            cards = [.. (cards ?? VideoH3Catalog.Cards(root).ToArray()), .. profile.AdditionalCards(root, lite)];
                        }
                        using (var plan = new VideoH3Preparation(root, cards: cards) { ParallelConnections = connections })
                            return await plan.PrepareAsync(download, progress, token);
                }
            case ScenarioNavigationCatalog.GameSounds or ScenarioNavigationCatalog.OneC or ScenarioNavigationCatalog.CharacterKnowledge or ScenarioNavigationCatalog.NeuroConstructor:
                return await PrepareAssistantAsync(storage, root, connections, scenario, operation, download, progress, token);
            default:
                return await PrepareOtherAsync(storage, root, connections, scenario, operation, download, progress, token);
        }
    }
}
