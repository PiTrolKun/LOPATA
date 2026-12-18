namespace AIHub.Services;

/// <summary>Discovery cards, not a download manifest. Only explicitly connected variants may launch.</summary>
public sealed record MusicModelVariant(string Id, string LabelKey, bool Connected = false);
public sealed record MusicModelCandidate(string Id, string Name, string DescriptionKey, IReadOnlyList<MusicModelVariant> Variants);

public static class MusicModelSelectionCatalog
{
    public static IReadOnlyList<MusicModelCandidate> All { get; } = Array.AsReadOnly(new[]
    {
        Model("yue2", "YuE2", V("studio-q8", "StudioQ8", true)),
        Model(MusicFlashCatalog.Variation, MusicFlashCatalog.ModelName, V(MusicFlashCatalog.Variation, "FlashBF16", true)),
        Model(MusicHybridCatalog.Variation, MusicHybridCatalog.ModelName, V(MusicHybridCatalog.Variation, "HybridBF16", true)),
        Model("ace-step", "ACE-Step 1.5", V("xl-turbo", "AceXLTurbo4B", true)),
        Model("diffrhythm", "DiffRhythm 2", V("diff2", "DiffRhythm2", true)),
        Model("heartmula", "HeartMuLa", V("heart3b", "Heart3B", true))
    });

    // Keep legacy ACE available for existing projects. The hybrid has a compact row, not a removable package.
    internal static IReadOnlyList<MusicModelCandidate> ForNewProjects { get; } =
        Array.AsReadOnly(All.Where(model => model.Id != "ace-step").ToArray());

    public static IReadOnlyList<MusicModelCandidate> Cards { get; } =
        Array.AsReadOnly(ForNewProjects.Where(model => !MusicHybridCatalog.IsHybrid(model.Id))
            .OrderByDescending(model => MusicFlashCatalog.IsFlash(model.Id)).ToArray());

    public static bool CanOpen(string modelId, string variantId) => modelId == MusicFtwCatalog.SelectionId
        ? MusicFtwCatalog.IsFtw(variantId) : All.Any(model => model.Id == modelId &&
        model.Variants.Any(variant => variant.Id == variantId && variant.Connected));
    private static MusicModelVariant V(string id, string key, bool connected = false) => new(id, key, connected);
    private static MusicModelCandidate Model(string id, string name, params MusicModelVariant[] variants) =>
        new(id, name, "Music.Models.Description." + id, Array.AsReadOnly(variants));
}
