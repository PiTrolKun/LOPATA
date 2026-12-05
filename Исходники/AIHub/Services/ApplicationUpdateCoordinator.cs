using System.IO;
using System.Net.Http;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>Connects delivery selection and durable consent to the UI without changing installed files.</summary>
public sealed class ApplicationUpdateCoordinator
{
    internal static readonly TimeSpan CheckTimeout = TimeSpan.FromMinutes(3);

    private readonly HttpClient _http;
    private readonly string _updatesDirectory;
    private readonly PreparedUpdateStore _prepared;
    public InstalledUpdateState? Installation { get; }
    public bool CanSchedule => Installation is not null && File.Exists(InstalledUpdateState.LauncherPath);

    public ApplicationUpdateCoordinator(HttpClient http, string updatesDirectory)
    {
        _http = http; _updatesDirectory = updatesDirectory;
        var registered = InstalledUpdateState.Read();
        if (AppDataPaths.ProjectRoot is null && registered is not null
            && Path.GetFullPath(registered.AppDirectory).TrimEnd(Path.DirectorySeparatorChar)
                .Equals(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            Installation = registered;
        _prepared = new(Installation?.StateDirectory ?? Path.Combine(updatesDirectory, "Unregistered"), UpdateReleaseKeys.Trusted);
    }

    public UpdateDelivery? ReadDirection() => UpdateChannelStore.Read(_updatesDirectory);
    public void SaveDirection(UpdateDelivery delivery) => UpdateChannelStore.Save(_updatesDirectory, delivery);
    public PreparedApplicationUpdate? ReadPrepared() => _prepared.Read();
    public void Schedule(bool nextLaunch)
    {
        if (nextLaunch && !CanSchedule) throw new InvalidOperationException("Install the transition release before scheduling updates.");
        var prepared = _prepared.Read() ?? throw new InvalidOperationException("No verified update is prepared.");
        _prepared.Save(prepared with { ApplyOnNextLaunch = nextLaunch });
    }
    public Task<bool> DiscardPreparedPatchAsync(PreparedApplicationUpdate prepared)
    {
        var installation = Installation ?? throw new InvalidOperationException("No installed copy is registered.");
        var transaction = new UpdateTransaction(installation.Roots(), UpdateReleaseKeys.Trusted, installation.StateDirectory);
        return Task.Run(() => transaction.DiscardPreparedPatchAsync(prepared, InstalledUpdateState.UserDataDirectory));
    }

    public Task<PublishedUpdateCandidate?> CheckAsync(string current, UpdateDelivery delivery, CancellationToken token,
        Action<PublishedUpdateCandidate> onFirstCandidate) =>
        new PublishedUpdateCatalog(_http, UpdateReleaseKeys.Trusted).DiscoverAsync(current, delivery, token,
            preferFreshManifest: true, onFirstCandidate: onFirstCandidate);

    public async Task<UpdateOffer> VerifyAsync(PublishedUpdateCandidate candidate, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(CheckTimeout);
        try
        {
            return await new PublishedUpdateCatalog(_http, UpdateReleaseKeys.Trusted).ResolveAsync(candidate, timeout.Token);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out reading signed release metadata.", error);
        }
    }

    public static UpdateOffer PreparedOffer(PreparedApplicationUpdate prepared)
    {
        var manifest = prepared.Files?.Verify(UpdateReleaseKeys.Trusted);
        return new(prepared.Version, prepared.Delivery, prepared.Notes ?? manifest?.Notes ?? [],
            prepared.Installer, prepared.Files, manifest, prepared.NotesIncomplete);
    }

    public async Task PrepareAsync(UpdateOffer offer, int connections, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken token)
    {
        if (_prepared.Read() is not null) throw new InvalidOperationException("Decide what to do with the prepared release first.");
        PreparedApplicationUpdate prepared;
        if (offer.Installer is { } installer && offer.Delivery == UpdateDelivery.FullInstaller)
        {
            var legacy = ToInstallerUpdate(offer);
            var directory = Installation is null ? _updatesDirectory
                : ConfiguredUpdateWorkspace.Resolve(InstalledUpdateState.UserDataDirectory, _updatesDirectory);
            var path = await new ApplicationUpdateService(_http, directory).DownloadAsync(legacy, connections, progress, token);
            prepared = new(offer.Version, offer.Delivery, installer, path, null, false, offer.Notes, offer.NotesIncomplete);
        }
        else
        {
            var installation = Installation ?? throw new InvalidOperationException("A transition installer is required.");
            var signed = offer.SignedFiles ?? throw new InvalidDataException("The verified release has no signed manifest.");
            UpdateBatchProgress? completed = null;
            long downloadBytes = 0;
            var transfer = new InlineProgress<UpdateTransferProgress>(p =>
            {
                var batch = completed!.Accept(p);
                progress?.Report(new("application-update", p.Package, batch.Bytes, downloadBytes, 0, batch.Stage));
            });
            await Task.Run(() => new FileUpdatePreparation(_http, UpdateReleaseKeys.Trusted)
                { MaximumParallelConnections = connections }
                .StageAsync(installation, signed, transfer, token, planReady: plan =>
                {
                    completed = new UpdateBatchProgress(plan.Packages);
                    downloadBytes = plan.DownloadBytes;
                }), token);
            prepared = new(offer.Version, offer.Delivery, null, null, signed, false, offer.Notes, offer.NotesIncomplete);
        }
        _prepared.Save(prepared);
    }

    public static ApplicationUpdate ToInstallerUpdate(UpdateOffer offer)
    {
        var file = offer.Installer ?? throw new InvalidOperationException("Not an installer update.");
        return new(offer.Version, file.FileName, file.Url, file.Size, file.Sha256, "");
    }
}
