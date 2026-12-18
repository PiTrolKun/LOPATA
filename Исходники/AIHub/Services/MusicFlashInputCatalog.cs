using System.IO;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Optional recording input, independent of the three generation weights.</summary>
internal static class MusicFlashInputCatalog
{
    internal const string Id = "music-ace-flash-input";
    internal const string EncoderFile = "ACE-Music-V1-Flash-encoder-BF16.gguf";
    internal const string TokenizerFile = "ACE-Music-V1-Flash-tokenizer-F32.gguf";

    internal static ManagedModelArtifactCard Card(string modelsRoot)
    {
        if (string.IsNullOrWhiteSpace(modelsRoot) || !Path.IsPathFullyQualified(modelsRoot))
            throw new InvalidOperationException("Music.StorageRequired");
        // The same release supplies these weights, but the library tracks their installation separately.
        var card = MusicFlashCatalog.Cards(modelsRoot).Single();
        card.ModelArtifactId = Id;
        card.DisplayName = MusicFlashCatalog.ModelName + " · Audio encoder + tokenizer";
        card.InstallDirectory = Path.Combine(modelsRoot, "Music", "ace-flash-input", card.Revision[..12]);
        card.Files =
        [
            Weight(EncoderFile, 156_435_712, "9eb002ed36e5c1c58210701e3c8079450ec1abb583deae7d0e5ac25a1b305947", "audio_encoder"),
            Weight(TokenizerFile, 284_742_784, "4582010004cb36e02556042fce51c5e24f4f0c17f3b1786715b32f0a6407a8f8", "audio_tokenizer")
        ];
        return card;

        ManagedModelArtifactFile Weight(string name, long size, string hash, string purpose) => new()
        {
            RelativePath = name, SizeBytes = size, Sha256 = hash, Purpose = purpose,
            SourceUrl = $"https://huggingface.co/{card.RepositoryId}/resolve/{card.Revision}/{name}"
        };
    }

    internal static string DirectoryPath(string modelsRoot) =>
        ModelStorageAddresses.Current.Resolve(Card(modelsRoot)).InstallDirectory;

    internal static Task PrepareAsync(string modelsRoot, bool download, IProgress<ComponentDownloadProgress>? progress,
        CancellationToken token) => PrepareAsync(new ManagedModelLibraryStore(), modelsRoot, download, progress, token);

    internal static async Task PrepareAsync(ManagedModelLibraryStore library, string modelsRoot, bool download,
        IProgress<ComponentDownloadProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var operation = ComponentAudit.CaptureOperation();
        var card = Card(modelsRoot);
        await ComponentLicenseGate.EnsureAsync(Id, token);
        card = library.Upsert(card);
        using var acquisition = new ManagedModelAcquisitionService(library);
        var reports = progress is null ? null : new InlineProgress<ManagedModelDownloadProgress>(p =>
            progress.Report(new(p.ModelArtifactId, p.DownloadedBytes, p.TotalBytes, p.BytesPerSecond, p.Stage)));
        var result = await acquisition.VerifyAsync(card.ModelArtifactId, reports, token);
        if (download && result.Status != ManagedModelStatuses.Installed)
        {
            acquisition.MaximumParallelConnections = new AppSettingsStore().LoadOrCreate().ModelDownloads?.MaximumParallelConnections ?? 0;
            result = await acquisition.DownloadAsync(card.ModelArtifactId, reports, token);
        }
        if (result.Status != ManagedModelStatuses.Installed)
            throw new IOException(card.DisplayName);
    }
}
