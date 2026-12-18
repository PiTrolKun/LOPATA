using AIHub.Models;

namespace AIHub.Services;

/// <summary>One route over existing installations. The route owns no weight files.</summary>
internal static class MusicHybridCatalog
{
    public const string Variation = "music-flash-ftw-hybrid";
    public const string ModelName = "ACE Music V1 Flash + YuE2 FTW · BF16";
    public const string Revision = "flash-ecafd84bdfeb+ftw-32da3a2bec7c-v1";

    public static bool IsHybrid(string? id) => id == Variation;

    public static string[] Components =>
    [
        .. MusicFlashCatalog.Components, MusicFtwCatalog.Bf16, MusicFtwCatalog.DecoderId,
        MusicFtwCatalog.RuntimeId, MusicComponentCatalog.DecoderId
    ];

    public static IReadOnlyList<ManagedModelArtifactCard> Cards(string root) =>
    [
        .. MusicFlashCatalog.Cards(root),
        .. MusicFtwCatalog.Cards(root, MusicFtwCatalog.Bf16),
        MusicComponentCatalog.CreateCards(root).Single(card => card.ModelArtifactId == MusicComponentCatalog.DecoderId)
    ];
}
