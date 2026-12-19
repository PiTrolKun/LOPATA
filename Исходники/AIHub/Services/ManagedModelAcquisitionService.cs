using System.IO;
using System.Net.Http;
using Lopata.Network;
using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services.SongClip;

namespace AIHub.Services;

public sealed class ManagedModelAcquisitionService : IDisposable
{
    private const long VerificationReserveBytes = 512L * 1024 * 1024;
    private readonly ManagedModelLibraryStore _store;
    private readonly HttpClient _httpClient;
    private readonly SegmentedModelFileDownloader _downloader;
    private readonly bool _ownsClient;

    public ManagedModelAcquisitionService(
        ManagedModelLibraryStore store,
        HttpClient? httpClient = null,
        long segmentedMinimumBytes = 64L * 1024 * 1024)
    {
        _store = store;
        _httpClient = httpClient ?? new HttpClient(NetworkHttp.CreateHandler());
        _downloader = new SegmentedModelFileDownloader(_httpClient, segmentedMinimumBytes);
        _ownsClient = httpClient is null;
    }

    public int MaximumParallelConnections
    {
        get => _downloader.MaximumParallelConnections;
        set => _downloader.MaximumParallelConnections = value;
    }

    public async Task<ManagedModelArtifactCard> DownloadAsync(
        string modelArtifactId,
        IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var work = await ModelStorageWorkGate.Current.EnterWorkAsync(cancellationToken);
        using var auditInstallation = ComponentAudit.Installation();
        var card = _store.Load(modelArtifactId)
            ?? throw new InvalidOperationException("The model card is not registered in the LOPATA library.");
        await ComponentLicenseGate.EnsureAsync(modelArtifactId, cancellationToken);
        card = await RefreshScreenwriterAsync(card, cancellationToken);
        EnsureDownloadable(card);
        var installRoot = Path.GetFullPath(card.InstallDirectory);
        Directory.CreateDirectory(installRoot);
        EnsureEnoughSpace(card, installRoot, forceFullDownload: false);

        card.Status = ManagedModelStatuses.Downloading;
        card.LastError = string.Empty;
        _store.Upsert(card);
        try
        {
            long completedBytes = 0;
            foreach (var file in card.Files.Where(file => file.IsRequired))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var targetPath = GetContainedPath(installRoot, file.RelativePath);
                if (await IsFileValidAsync(targetPath, file, cancellationToken))
                {
                    completedBytes += file.SizeBytes;
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await DownloadFileAsync(card, file, targetPath, completedBytes, progress, cancellationToken);
                completedBytes += file.SizeBytes;
                card.StoredBytes = CountStoredBytes(card, installRoot);
                _store.Upsert(card);
            }

            card = await VerifyAsync(card.ModelArtifactId, progress, cancellationToken);
            if (card.Status == ManagedModelStatuses.NeedsVerification)
            {
                card.FirstInstalledAt ??= DateTimeOffset.Now;
                _store.Upsert(card);
            }
            return card;
        }
        catch (OperationCanceledException)
        {
            card.Status = ManagedModelStatuses.Paused;
            card.StoredBytes = CountStoredBytes(card, installRoot);
            _store.Upsert(card);
            throw;
        }
        catch (HttpRequestException ex)
        {
            card.Status = ManagedModelStatuses.SourceUnavailable;
            card.LastError = ex.Message;
            card.StoredBytes = CountStoredBytes(card, installRoot);
            _store.Upsert(card);
            throw;
        }
        catch (Exception ex)
        {
            card.Status = ManagedModelStatuses.Corrupted;
            card.LastError = ex.Message;
            card.StoredBytes = CountStoredBytes(card, installRoot);
            _store.Upsert(card);
            throw;
        }
    }

    public async Task<ManagedModelArtifactCard> ReinstallAsync(
        string modelArtifactId,
        IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var work = await ModelStorageWorkGate.Current.EnterWorkAsync(cancellationToken);
        using var auditInstallation = ComponentAudit.Installation();
        var original = _store.Load(modelArtifactId)
            ?? throw new InvalidOperationException("The model card is not registered in the LOPATA library.");
        await ComponentLicenseGate.EnsureAsync(modelArtifactId, cancellationToken);
        var card = await RefreshScreenwriterAsync(original, cancellationToken, reinstall: true);
        // Keep the installed revision visible while a replacement is still a partial download.
        var replacing = !ReferenceEquals(card, original) && original.Status == ManagedModelStatuses.Installed;
        EnsureDownloadable(card);
        var installRoot = Path.GetFullPath(card.InstallDirectory);
        Directory.CreateDirectory(installRoot);
        EnsureEnoughSpace(card, installRoot, forceFullDownload: true);
        var previousStatus = card.Status;
        var previousVerifiedAt = card.LastVerifiedAt;
        var previousRuntimeVerifiedAt = card.RuntimeVerifiedAt;
        card.Status = ManagedModelStatuses.Downloading;
        card.LastError = string.Empty;
        if (!replacing) _store.Upsert(card);
        try
        {
            long completedBytes = 0;
            foreach (var file in card.Files.Where(file => file.IsRequired))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var targetPath = GetContainedPath(installRoot, file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await DownloadFileAsync(card, file, targetPath, completedBytes, progress, cancellationToken);
                completedBytes += file.SizeBytes;
            }
            if (replacing) _store.Upsert(card);
            return await VerifyAsync(card.ModelArtifactId, progress, cancellationToken);
        }
        catch (Exception ex) when (replacing)
        {
            if (ex is not OperationCanceledException) original.LastError = ex.Message;
            _store.Upsert(original);
            throw;
        }
        catch (OperationCanceledException)
        {
            card.Status = previousStatus == ManagedModelStatuses.Installed
                ? previousStatus
                : ManagedModelStatuses.Paused;
            card.LastVerifiedAt = previousVerifiedAt;
            card.RuntimeVerifiedAt = previousRuntimeVerifiedAt;
            card.StoredBytes = CountStoredBytes(card, installRoot);
            _store.Upsert(card);
            throw;
        }
        catch (Exception ex)
        {
            card.Status = previousStatus == ManagedModelStatuses.Installed
                ? previousStatus
                : ex is HttpRequestException
                    ? ManagedModelStatuses.SourceUnavailable
                    : ManagedModelStatuses.Corrupted;
            card.LastVerifiedAt = previousVerifiedAt;
            card.RuntimeVerifiedAt = previousRuntimeVerifiedAt;
            card.LastError = ex.Message;
            card.StoredBytes = CountStoredBytes(card, installRoot);
            _store.Upsert(card);
            throw;
        }
    }

    public async Task<ManagedModelArtifactCard> VerifyAsync(
        string modelArtifactId,
        IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var work = await ModelStorageWorkGate.Current.EnterWorkAsync(cancellationToken);
        var card = _store.Load(modelArtifactId)
            ?? throw new InvalidOperationException("The model card is not registered in the LOPATA library.");
        card = await RefreshScreenwriterAsync(card, cancellationToken);
        EnsureManagedPath(card);
        var root = Path.GetFullPath(card.InstallDirectory);
        var identity = RuntimeFileAudit.Revision(card.Revision, card.Files.Where(f => f.IsRequired)
            .Select(f => new PinnedTreeFile(f.RelativePath, f.SizeBytes, f.Sha256)).ToArray());
        ManagedModelArtifactCard? result = null;
        try
        {
            await ComponentAudit.RunAsync(card.ModelArtifactId, root, identity,
                ct => {
                    foreach (var file in card.Files.Where(f => f.IsRequired))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!File.Exists(GetContainedPath(root, file.RelativePath)))
                            throw new FileNotFoundException("Missing component file: " + file.RelativePath);
                    }
                    card.LastError = string.Empty;
                    card.Status = RequiresRuntimeSmokeCheck(card) ? ManagedModelStatuses.NeedsVerification : ManagedModelStatuses.Installed;
                    _store.Upsert(card); result = card;
                    progress?.Report(new(card.ModelArtifactId, string.Empty, card.TotalBytes, card.TotalBytes, 0, "verifying-presence"));
                    return Task.CompletedTask;
                }, async ct => {
                    result = await VerifyFullAsync(modelArtifactId, progress, ct);
                    if (result.Status is ManagedModelStatuses.Corrupted or ManagedModelStatuses.FilesRemoved)
                        throw new InvalidDataException(result.LastError);
                }, cancellationToken);
            return result ?? card;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (result is not null) return result;
            card.Status = error is FileNotFoundException or DirectoryNotFoundException
                ? ManagedModelStatuses.FilesRemoved : ManagedModelStatuses.Corrupted;
            card.LastError = error.Message; _store.Upsert(card); return card;
        }
    }

    private async Task<ManagedModelArtifactCard> VerifyFullAsync(
        string modelArtifactId,
        IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var card = _store.Load(modelArtifactId)
            ?? throw new InvalidOperationException("The model card is not registered in the LOPATA library.");
        EnsureManagedPath(card);
        var installRoot = Path.GetFullPath(card.InstallDirectory);
        var verifiedBytes = 0L;
        foreach (var file in card.Files.Where(file => file.IsRequired))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ManagedModelDownloadProgress(
                card.ModelArtifactId,
                file.RelativePath,
                verifiedBytes,
                card.TotalBytes,
                0,
                "verifying"));
            var path = GetContainedPath(installRoot, file.RelativePath);
            if (!await IsFileValidAsync(path, file, cancellationToken))
            {
                card.StoredBytes = CountStoredBytes(card, installRoot);
                card.Status = card.StoredBytes == 0
                    ? ManagedModelStatuses.FilesRemoved
                    : ManagedModelStatuses.Corrupted;
                card.LastError = $"Integrity verification failed: {file.RelativePath}";
                _store.Upsert(card);
                return card;
            }
            var verifiedInfo = new FileInfo(path);
            file.VerifiedSizeBytes = verifiedInfo.Length;
            file.VerifiedLastWriteTimeUtc = verifiedInfo.LastWriteTimeUtc;
            verifiedBytes += file.SizeBytes;
        }

        card.StoredBytes = verifiedBytes;
        card.LastVerifiedAt = DateTimeOffset.Now;
        card.LastError = string.Empty;
        card.Status = RequiresRuntimeSmokeCheck(card)
            ? ManagedModelStatuses.NeedsVerification
            : ManagedModelStatuses.Installed;
        card.FirstInstalledAt ??= DateTimeOffset.Now;
        _store.Upsert(card);
        progress?.Report(new ManagedModelDownloadProgress(
            card.ModelArtifactId,
            string.Empty,
            verifiedBytes,
            card.TotalBytes,
            0,
            "verified"));
        return card;
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task DownloadFileAsync(
        ManagedModelArtifactCard card,
        ManagedModelArtifactFile file,
        string targetPath,
        long completedBytes,
        IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var mirror = SongClipWaveCutPackage.Mirror(card, file);
        if (mirror is null)
        {
            await DownloadFromAsync(card, file, targetPath, targetPath, completedBytes, progress, cancellationToken);
            return;
        }
        // Never mix byte ranges across origins. Prefer an interrupted backup if the primary has no progress.
        var backupPath = targetPath + ".mirror";
        var resumeBackup = SegmentedModelFileDownloader.GetPartialStoredBytes(backupPath, file.SizeBytes) > 0
            && SegmentedModelFileDownloader.GetPartialStoredBytes(targetPath, file.SizeBytes) == 0;
        var firstPath = resumeBackup ? backupPath : targetPath;
        var secondPath = resumeBackup ? targetPath : backupPath;
        try
        {
            await DownloadFromAsync(card, resumeBackup ? mirror : file, targetPath, firstPath,
                completedBytes, progress, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is HttpRequestException or InvalidDataException or EndOfStreamException or TaskCanceledException)
        {
            OwnedProcessRegistry.Log("wavecut_retry", card.ModelArtifactId,
                detail: $"{file.RelativePath} · {error.GetType().Name} {(error as HttpRequestException)?.StatusCode} · mirror={!resumeBackup}");
            await DownloadFromAsync(card, resumeBackup ? file : mirror, targetPath, secondPath,
                completedBytes, progress, cancellationToken);
            DeletePartialArtifacts(firstPath);
            return;
        }
        DeletePartialArtifacts(secondPath);
    }

    private async Task DownloadFromAsync(ManagedModelArtifactCard card, ManagedModelArtifactFile file,
        string targetPath, string transferPath, long completedBytes, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        EnsureEnoughSpaceForFile(file, transferPath);
        var partialPath = transferPath + ".part";
        progress?.Report(new(card.ModelArtifactId, file.RelativePath,
            completedBytes + SegmentedModelFileDownloader.GetPartialStoredBytes(transferPath, file.SizeBytes),
            card.TotalBytes, 0, "connecting"));
        try
        {
            await _downloader.DownloadAsync(card, file, transferPath, completedBytes, progress, cancellationToken);
        }
        catch (HttpRequestException error)
        {
            var host = new Uri(file.SourceUrl).Host;
            throw new HttpRequestException(error.HttpRequestError,
                $"{card.DisplayName} · {file.RelativePath} · {host}: {error.Message}", error, error.StatusCode);
        }
        if (card.ModelArtifactId is SongClipWaveCutPackage.Id or SongClipWaveCutPackage.EngineId)
            progress?.Report(new(card.ModelArtifactId, file.RelativePath, completedBytes + file.SizeBytes,
                card.TotalBytes, 0, "verifying"));
        if (!await IsFileValidAsync(partialPath, file, cancellationToken))
        {
            DeletePartialArtifacts(transferPath);
            throw new InvalidDataException($"SHA-256 verification failed: {file.RelativePath}");
        }
        File.Move(partialPath, targetPath, overwrite: true);
        ComponentAudit.Invalidate(card.InstallDirectory);
        DeletePartialArtifacts(transferPath);
    }

    private static async Task<bool> IsFileValidAsync(
        string path,
        ManagedModelArtifactFile file,
        CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != file.SizeBytes || string.IsNullOrWhiteSpace(file.Sha256))
        {
            return false;
        }
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
        return string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static long CountStoredBytes(ManagedModelArtifactCard card, string installRoot) => card.Files.Sum(file =>
        StoredBytes(card, file, GetContainedPath(installRoot, file.RelativePath)));

    private static long StoredBytes(ManagedModelArtifactCard card, ManagedModelArtifactFile file, string path)
    {
        var primary = SegmentedModelFileDownloader.GetStoredBytes(path, file.SizeBytes);
        return SongClipWaveCutPackage.Mirror(card, file) is null ? primary : Math.Max(primary,
            SegmentedModelFileDownloader.GetPartialStoredBytes(path + ".mirror", file.SizeBytes));
    }

    private static void DeletePartialArtifacts(string targetPath)
    {
        foreach (var path in SegmentedModelFileDownloader.GetPartialArtifactPaths(targetPath))
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private void EnsureEnoughSpaceForFile(ManagedModelArtifactFile file, string targetPath)
    {
        var storedPartialBytes = SegmentedModelFileDownloader.GetPartialStoredBytes(
            targetPath,
            file.SizeBytes);
        var missingBytes = Math.Max(0, file.SizeBytes - storedPartialBytes);
        var assemblyReserve = _downloader.GetAssemblyReserveBytes(targetPath, file.SizeBytes);
        var driveRoot = Path.GetPathRoot(targetPath);
        if (!string.IsNullOrWhiteSpace(driveRoot)
            && new DriveInfo(driveRoot).AvailableFreeSpace
                < missingBytes + assemblyReserve + VerificationReserveBytes)
        {
            throw new IOException("Not enough free space for the model download, segment assembly and verification reserve.");
        }
    }

    // Dedicated image-layer and terrain models are exercised by their own audited executors.
    // The generic vision compatibility check uses a different inference protocol.
    private static bool RequiresRuntimeSmokeCheck(ManagedModelArtifactCard card) =>
        card.ModelArtifactId is not (ManagedModelCatalog.Qwen25OmniHeavyArtifactId or ManagedModelCatalog.OmniAlphaArtifactId
            or ManagedModelCatalog.OmniBetaArtifactId or ManagedModelCatalog.OmniGammaArtifactId or ManagedModelCatalog.ImageLayerSam2Id
            or ManagedModelCatalog.ImageLayerMediaPipeId or ManagedModelCatalog.ImageLayerModNetId or ManagedModelCatalog.ImageLayerFlorenceId
            or ManagedModelCatalog.ImageLayerTextId or ThrowingGames.ThrowingGameTerrainRuntime.MogeId
            or ThrowingGames.ThrowingGameTerrainRuntime.SkyId)
        && card.Role is (ManagedModelRoles.Vision or ManagedModelRoles.Localizer);

    // A card saved by 0.10.124 can still point to removed repositories. Migrate the pins
    // before contacting the network, including when started from the model library.
    private async Task<ManagedModelArtifactCard> RefreshScreenwriterAsync(ManagedModelArtifactCard card,
        CancellationToken token, bool reinstall = false)
    {
        if (card.ModelArtifactId is not (SongClipWaveCutPackage.Id or SongClipWaveCutPackage.EngineId))
            return card;
        EnsureManagedPath(card);
        var index = card.ModelArtifactId == SongClipWaveCutPackage.Id ? 0 : 1;
        var current = SongClipWaveCutPackage.NewCards(card.ModelsRoot, _store.Addresses)[index];
        if (!reinstall && card.Revision != current.Revision)
            current = (await SongClipWaveCutPackage.ResolveAsync(card.ModelsRoot, token, _store.Addresses)).Cards[index];
        if (current.Revision == card.Revision && current.RepositoryId == card.RepositoryId
            && current.SourcePage == card.SourcePage && ManagedModelPathIdentity.SameDirectory(current.InstallDirectory, card.InstallDirectory)
            && current.Files.Select(f => (f.RelativePath, f.SourceUrl, f.SizeBytes, f.Sha256, f.IsRequired))
                .SequenceEqual(card.Files.Select(f => (f.RelativePath, f.SourceUrl, f.SizeBytes, f.Sha256, f.IsRequired))))
            return card;
        return reinstall ? current : _store.Upsert(current);
    }

    private static void EnsureDownloadable(ManagedModelArtifactCard card)
    {
        EnsureManagedPath(card);
        if (card.Files.Count == 0 || card.Files.Any(file => file.SizeBytes <= 0 || string.IsNullOrWhiteSpace(file.Sha256)))
        {
            throw new InvalidDataException("The exact model artifact manifest is incomplete.");
        }
    }

    private static void EnsureManagedPath(ManagedModelArtifactCard card)
    {
        if (!card.IsManaged || string.IsNullOrWhiteSpace(card.InstallDirectory) || string.IsNullOrWhiteSpace(card.ModelsRoot))
        {
            throw new InvalidOperationException("The model is external or its managed storage is not configured.");
        }
        var root = Path.GetFullPath(card.ModelsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var install = Path.GetFullPath(card.InstallDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!install.StartsWith(root, StringComparison.OrdinalIgnoreCase) || install == root)
        {
            throw new InvalidOperationException("The managed model directory is outside the configured models storage.");
        }
    }

    private static string GetContainedPath(string installRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new InvalidDataException("The model manifest contains an unsafe file path.");
        }
        var root = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The model file path escapes the managed model directory.");
        }
        return path;
    }

    private static void EnsureEnoughSpace(
        ManagedModelArtifactCard card,
        string installRoot,
        bool forceFullDownload)
    {
        var missingBytes = forceFullDownload ? card.TotalBytes : card.Files.Sum(file =>
        {
            var target = GetContainedPath(installRoot, file.RelativePath);
            var existing = StoredBytes(card, file, target);
            return Math.Max(0, file.SizeBytes - existing);
        });
        var driveRoot = Path.GetPathRoot(installRoot);
        if (!string.IsNullOrWhiteSpace(driveRoot)
            && new DriveInfo(driveRoot).AvailableFreeSpace < missingBytes + VerificationReserveBytes)
        {
            throw new IOException("Not enough free space for the model download and verification reserve.");
        }
    }
}
