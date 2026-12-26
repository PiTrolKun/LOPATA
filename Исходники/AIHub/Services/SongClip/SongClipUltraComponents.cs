using System.IO;
using AIHub.Models;

namespace AIHub.Services.SongClip;

/// <summary>One complete kit at mode entry. Only the models used by a shot belong in its execution record.</summary>
internal static class SongClipUltraComponents
{
    internal const string AdapterId = "song-clip-ultra-regenerate-2k";
    private const string Repository = "DrakenZA/Open-H3-Regenerate-2K-ComfyUI";
    private const string Revision = "f81f29e4daed980eaf70ca3c653257911f780d6d";
    private const string AdapterFile = "minimax_h3_open_regenerate_2k_r128_comfyui_bf16_swiglu_fixed.safetensors";
    private const string Source = "https://huggingface.co/" + Repository;

    internal static ManagedModelArtifactCard Adapter(string root)
    {
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("VideoEditor.StorageRequired");
        return ModelStorageAddresses.Current.Resolve(new ManagedModelArtifactCard
        {
            ModelArtifactId = AdapterId, Family = "MiniMax H3", DisplayName = "Open H3 Regenerate-2K · r128",
            Role = ManagedModelRoles.Tool, Provider = "DrakenZA / Efficient-Large-Model", RepositoryId = Repository,
            Revision = Revision, License = "MiniMax H3 Community License / upstream adapter terms",
            SourcePage = Source + "/tree/" + Revision, IsManaged = true, IsPinned = true,
            Origin = ManagedModelOrigins.PredefinedScenario, ModelsRoot = root,
            InstallDirectory = Path.Combine(root, "Video", "SongClip", AdapterId, Revision),
            Files = [new()
            {
                RelativePath = AdapterFile, SourceUrl = Source + "/resolve/" + Revision + "/" + AdapterFile,
                SizeBytes = 1956195288, Sha256 = "25f9af42427b4301ebb4eadf8a67f862e79b98ca7408fd87ceb22b2eae92cf51"
            }],
            Consumers = [new() { Id = "song_clip", DisplayName = SongClipUltra.Title, Kind = "scenario" }]
        });
    }

    private static ManagedModelArtifactCard Fl2va(string root)
    {
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("VideoEditor.StorageRequired");
        return ModelStorageAddresses.Current.Resolve(GeekatplayComponents.Fl2va(root));
    }

    internal static string AdapterPath(string root) => SongClipVariantCatalog.Files([Adapter(root)]).Single().Path;
    internal static string Fl2vaPath(string root) => SongClipVariantCatalog.Files([Fl2va(root)]).Single().Path;

    internal static ManagedModelArtifactCard[] Extras(string root, string profile, int improvements = 0) => profile switch
    {
        "SS12" => [],
        "RV91C" => [Fl2va(root)],
        "RG91" when improvements == 1 => [Fl2va(root), Adapter(root), SongClipUltraImprovements.Was(root)],
        "RV91" when improvements == 1 => [Fl2va(root), Adapter(root), SongClipUltraImprovements.Was(root),
            SongClipUltraImprovements.Restore(root)],
        "RG91" or "RV91" => [Fl2va(root), Adapter(root)],
        _ => throw new InvalidDataException("SongClip.InvalidSettings")
    };

    internal static ManagedModelArtifactCard[] Cards(string root) =>
        SongClipVariantCatalog.Union(SongClipVariantCatalog.Cards(SongClipDeno.Mode, root, denoAccelerated: true)
            .Concat([Fl2va(root), Adapter(root)]));

    internal sealed class Damaged(ManagedModelArtifactCard card) : IOException("SongClip.DownloadRequired")
    {
        internal ManagedModelArtifactCard Card { get; } = card;
        // Acquisition reports the first failed file. Keep the complete manifest during repair.
        internal ManagedModelArtifactFile? File { get; } = card.Files.FirstOrDefault(file =>
            card.LastError.EndsWith(": " + file.RelativePath, StringComparison.Ordinal));
    }

    internal static Task VerifyAsync(string root, int connections, CancellationToken token) =>
        VerifyCardsAsync(Cards(root), connections, token);

    internal static async Task VerifyCardsAsync(ManagedModelArtifactCard[] cards, int connections,
        CancellationToken token, ManagedModelLibraryStore? store = null)
    {
        if (cards.Length == 0) return;
        using var audit = ComponentAudit.CaptureOperation();
        token.ThrowIfCancellationRequested();
        _ = SongClipVariantCatalog.Files(cards);
        await ComponentLicenseGate.EnsureAsync(cards.Select(card => card.ModelArtifactId).ToArray(), token);
        store ??= new ManagedModelLibraryStore();
        using var acquisition = new ManagedModelAcquisitionService(store) { MaximumParallelConnections = connections };
        foreach (var card in cards)
        {
            token.ThrowIfCancellationRequested();
            store.Upsert(card);
            var result = await acquisition.VerifyAsync(card.ModelArtifactId, null, token);
            if (result.Status != ManagedModelStatuses.Installed) throw new Damaged(result);
        }
    }
}
