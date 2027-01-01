using System.IO;
using AIHub.Models;

namespace AIHub.Services;

public interface IMusicPreparation : IDisposable
{
    bool LyricsComponentsReady => true;
    bool HasRetiredLyricsModel => false;
    Task MigrateLyricsAsync(IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token) => Task.CompletedTask;
    string Variation { get => MusicComponentCatalog.ModelId; set { } }
    int MaximumParallelConnections { get; set; }
    Task<IReadOnlyList<ManagedModelArtifactCard>> CheckAsync(string root,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token);
    Task<IReadOnlyList<ManagedModelArtifactCard>> PrepareAsync(string root, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token);
}

public sealed class MusicPreparationService : IMusicPreparation
{
    public bool LyricsComponentsReady => _lyricsVerified && MusicLyricsComponentCatalog.IsAvailable(new ComponentManager());
    public bool HasRetiredLyricsModel => new ComponentManager().HasRetiredMusicLyrics();
    private bool _lyricsVerified;
    public string Variation { get; set; } = MusicComponentCatalog.ModelId;
    private readonly ManagedModelLibraryStore _store;
    private readonly ManagedModelAcquisitionService _downloads;
    public MusicPreparationService(ManagedModelLibraryStore? store = null)
    { _store = store ?? new(); _downloads = new(_store); }
    public int MaximumParallelConnections
    { get => _downloads.MaximumParallelConnections; set => _downloads.MaximumParallelConnections = value; }

    public async Task MigrateLyricsAsync(IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        var manager = new ComponentManager();
        if (!manager.HasRetiredMusicLyrics()) return;
        await PrepareLyricsAsync(true, progress, token);
        await manager.RemoveRetiredMusicLyricsAsync(token);
    }

    private IReadOnlyList<ManagedModelArtifactCard> Register(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Music.StorageRequired");
        // Upsert applies this library's relocations. Never redirect a private ACE check
        // through a different library's installed model addresses.
        var cards = MusicAceCatalog.IsAce(Variation)
            ? MusicAceCatalog.PinnedCards(root) : MusicModelVariants.Cards(root, Variation);
        return cards.Select(c => _store.Upsert(c)).ToArray();
    }

    public Task<IReadOnlyList<ManagedModelArtifactCard>> CheckAsync(string root,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token) =>
        CheckAsync(root, progress, token, new ComponentManager(), AppDataPaths.BaseDirectory);

    internal async Task<IReadOnlyList<ManagedModelArtifactCard>> CheckAsync(string root,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token, ComponentManager manager, string appData)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        _lyricsVerified = false;
        if (MusicLyricsComponentCatalog.IsAvailable(manager))
        {
            try { await MusicLyricsComponentCatalog.VerifyAsync(manager, token); _lyricsVerified = true; }
            catch (Exception error) when (error is IOException or InvalidDataException)
            { /* The preparation page offers a repair download. Execution never bypasses verification. */ }
        }
        if (Variation == MusicStudioRuntime.Variation) await MusicStudioRuntime.VerifyAsync(token);
        if (MusicFlashCatalog.IsFlash(Variation) || MusicHybridCatalog.IsHybrid(Variation)) await MusicFlashRuntime.VerifyAsync(token);
        if (MusicDiffRhythmCatalog.IsDiff(Variation)) await MusicDiffRhythmSource.VerifyAsync(token);
        if (MusicAceCatalog.IsAce(Variation)) await MusicAceSource.VerifyAsync(appData, token);
        var result = new List<ManagedModelArtifactCard>();
        foreach (var card in Register(root))
        {
            token.ThrowIfCancellationRequested();
            result.Add(await CheckCardAsync(card, false, progress, token));
        }
        return result;
    }

    public async Task<IReadOnlyList<ManagedModelArtifactCard>> PrepareAsync(string root, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        var cards = Register(root);
        await ComponentLicenseGate.EnsureAsync(MusicModelVariants.Components(Variation), token);
        await PrepareLyricsAsync(download, progress, token);
        if (MusicDiffRhythmCatalog.IsDiff(Variation)) await MusicDiffRhythmSource.VerifyAsync(token);
        if (MusicAceCatalog.IsAce(Variation)) await MusicAceSource.VerifyAsync(token);
        if (Variation == MusicStudioRuntime.Variation) await MusicStudioRuntime.VerifyAsync(token);
        if (MusicFlashCatalog.IsFlash(Variation) || MusicHybridCatalog.IsHybrid(Variation)) await MusicFlashRuntime.VerifyAsync(token);
        var result = new List<ManagedModelArtifactCard>();
        foreach (var card in cards)
        {
            token.ThrowIfCancellationRequested();
            result.Add(await CheckCardAsync(card, download, progress, token));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private async Task<ManagedModelArtifactCard> CheckCardAsync(ManagedModelArtifactCard card, bool download,
        IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        var checkedCard = CheckEngine(await _downloads.VerifyAsync(card.ModelArtifactId, progress, token), token);
        if (download && checkedCard.Status != ManagedModelStatuses.Installed
            && !(card.ModelArtifactId == MusicFtwCatalog.RuntimeId && checkedCard.Status == ManagedModelStatuses.RuntimeIncompatible))
            checkedCard = CheckEngine(await _downloads.DownloadAsync(card.ModelArtifactId, progress, token), token);
        return checkedCard;
    }

    internal static ManagedModelArtifactCard CheckEngine(ManagedModelArtifactCard card, CancellationToken token)
    {
        if (card.ModelArtifactId != MusicFtwCatalog.RuntimeId || card.Status != ManagedModelStatuses.Installed) return card;
        try { MusicFtwWorker.VerifyEnginePackage(card, token); }
        catch (PlatformNotSupportedException error)
        {
            card.Status = ManagedModelStatuses.RuntimeIncompatible;
            card.LastError = error.Message;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            card.Status = ManagedModelStatuses.Corrupted;
            card.LastError = error.Message;
            ComponentAudit.Invalidate(card.InstallDirectory);
        }
        return card;
    }

    private async Task PrepareLyricsAsync(bool download, IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        _lyricsVerified = false;
        await MusicLyricsComponentCatalog.PrepareAsync(download, new Progress<ComponentDownloadProgress>(p => progress?.Report(
            new(p.ComponentId, ComponentCatalog.Find(p.ComponentId)?.Name ?? p.ComponentId,
                p.DownloadedBytes, p.TotalBytes, p.BytesPerSecond, p.Stage))), token);
        _lyricsVerified = true;
    }

    public void Dispose() => _downloads.Dispose();
}
