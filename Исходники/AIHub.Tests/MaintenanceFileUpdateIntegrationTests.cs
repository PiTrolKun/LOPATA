using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MaintenanceFileUpdateIntegrationTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow("002")]
    [DataRow("001")]
    public async Task PublishedFilesReceiveTheExactSignedMaintenancePatch(string manualSet)
    {
        var fixturePath = Environment.GetEnvironmentVariable("LOPATA_MAINTENANCE_PATCH_FIXTURE");
        var stand = Environment.GetEnvironmentVariable("LOPATA_UPDATE_STAND_ROOT");
        if (fixturePath is null || stand is null)
        {
            Assert.Inconclusive("The verified release payload and an isolated update profile are required.");
            return;
        }
        stand = Path.GetFullPath(stand);
        Assert.AreEqual(stand, InstalledUpdateState.UserDataDirectory);
        Assert.AreNotEqual(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI_HUB"), stand);
        var fixture = JsonSerializer.Deserialize<PatchFixture>(await File.ReadAllBytesAsync(fixturePath), UpdateManifest.JsonOptions)
            ?? throw new InvalidDataException("Missing release fixture.");
        var keys = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllBytesAsync(fixture.Keys), UpdateManifest.JsonOptions)!;
        var published = SignedManifest.Read(await File.ReadAllBytesAsync(fixture.BaselineManifest));
        var target = SignedManifest.Read(await File.ReadAllBytesAsync(fixture.TargetManifest));
        var old = published.Verify(keys);
        var next = target.Verify(keys);
        Assert.AreEqual("0.10.6-beta", old.Version);
        Assert.AreEqual(fixture.TargetVersion, next.Version);
        var directory = SafeUpdatePath.Resolve(stand, "case-" + manualSet);
        Assert.IsFalse(Directory.Exists(directory), "Use a fresh copy for each patch test.");
        var installation = new InstalledUpdateState(Path.Combine(directory, "app"), Path.Combine(directory, "llama"), Path.Combine(directory, "chatllm"));
        var roots = installation.Roots();
        foreach (var name in new[] { "app", "chatllm", "llama" }) Directory.CreateDirectory(roots.Root(name));
        var source = new UpdateRoots(fixture.BaselineRoots);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(40));
        var ct = deadline.Token;
        foreach (var file in old.Files)
        {
            ct.ThrowIfCancellationRequested();
            Copy(source.Resolve(file), roots.Resolve(file));
        }
        if (manualSet == "001")
        {
            var legacy = SignedManifest.Read(await File.ReadAllBytesAsync(fixture.OptionalManifest, ct)).Verify(keys);
            foreach (var file in legacy.Files)
            {
                ct.ThrowIfCancellationRequested();
                var legacyFile = SafeUpdatePath.Resolve(fixture.OptionalRuntime, file.Path);
                Assert.IsTrue(await UpdatePlanner.MatchesAsync(legacyFile, file, ct));
                Copy(legacyFile, SafeUpdatePath.Resolve(stand, "Runtime/EngineSets/001/" + file.Path));
            }
        }
        var selection = SafeUpdatePath.Resolve(stand, "engine-sets.json");
        Directory.CreateDirectory(Path.GetDirectoryName(selection)!);
        await File.WriteAllBytesAsync(selection, JsonSerializer.SerializeToUtf8Bytes(new { activeId = manualSet, manualSelection = true }), ct);
        var preserved = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [selection] = await Sha(selection, ct),
            [Path.Combine(stand, "Shorts", "Projects", "fixture-" + manualSet, "draft.json")] = await Sha(fixture.ShortProject, ct),
        };
        var project = preserved.Keys.Last();
        Copy(fixture.ShortProject, project);
        var personal = SafeUpdatePath.Resolve(installation.AppDirectory, "personal-test-data.txt");
        await File.WriteAllTextAsync(personal, "A file outside the release manifest.", ct);
        preserved[personal] = await Sha(personal, ct);

        var transaction = new UpdateTransaction(roots, keys, installation.StateDirectory);
        await transaction.RegisterInstalledAsync(published, ct);
        var expected = await UpdatePlanner.CreateAsync(old, next, roots, ct);
        Assert.IsTrue(expected.ChangedFiles > 0);
        using var transport = new SignedPackageTransport(next, fixture.PatchPackages, fixture.BaselinePackages);
        using var http = new HttpClient(transport);
        var preparation = new FileUpdatePreparation(http, keys) { MaximumParallelConnections = 1 };
        var staged = await preparation.StageAsync(installation, target, token: ct);
        CollectionAssert.AreEqual(expected.Packages.Select(row => row.Id).ToArray(), staged.Packages.Select(row => row.Id).ToArray());
        Assert.AreEqual(staged.DownloadBytes, transport.Transferred);

        var stage = installation.StageDirectory(next.Version);
        if (manualSet == "002")
        {
            var attempted = await transaction.PrepareAsync(published, target, stage, ct);
            try
            {
                await transaction.ApplyAsync(attempted, checkpoint => {
                    if (checkpoint.Point == "file-applied" && checkpoint.CompletedFiles == 5)
                        throw new OperationCanceledException("Controlled interruption in the isolated copy.");
                }, ct);
                Assert.Fail("The interruption checkpoint was not reached.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            await transaction.RecoverAsync();
            var recovered = await UpdatePlanner.CreateAsync(old, next, roots, ct);
            CollectionAssert.AreEqual(expected.Operations.Select(row => (row.Action, row.File.Key)).ToArray(),
                recovered.Operations.Select(row => (row.Action, row.File.Key)).ToArray());
        }
        var id = await transaction.PrepareAsync(published, target, stage, ct);
        await transaction.ApplyAsync(id, token: ct);
        await transaction.ConfirmHealthyAsync(id, ct);
        foreach (var file in next.Files) Assert.IsTrue(await UpdatePlanner.MatchesAsync(roots.Resolve(file), file, ct), file.Key);
        var retired = new List<string>();
        foreach (var op in expected.Operations.Where(row => row.Action == UpdateAction.Delete))
        {
            Assert.IsFalse(File.Exists(roots.Resolve(op.File)), op.File.Key);
            retired.Add(op.File.Key);
        }
        var retained = old.Files.Where(EngineSetRetention.PreserveAfterUpdate).Where(file => next.Files.All(row => row.Key != file.Key)).ToArray();
        foreach (var file in retained) Assert.IsTrue(await UpdatePlanner.MatchesAsync(roots.Resolve(file), file, ct), file.Key);
        foreach (var (path, hash) in preserved) Assert.AreEqual(hash, await Sha(path, ct));
        var receipt = await preparation.StageAsync(installation, target, token: ct);
        Assert.AreEqual(0, receipt.ChangedFiles);
        Assert.AreEqual(0, receipt.DownloadBytes);
        await File.WriteAllBytesAsync(SafeUpdatePath.Resolve(directory, "patch-receipt.json"), JsonSerializer.SerializeToUtf8Bytes(new {
            baseline = old.Version, version = next.Version, manualSet, expected.ChangedFiles, expected.DownloadBytes,
            downloaded = transport.Requests, resultingFiles = next.Files.Length, retired,
            retained = retained.Select(file => file.Key), repeatChanged = receipt.ChangedFiles,
        }, UpdateManifest.JsonOptions), ct);
    }

    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination);
    }

    private static async Task<string> Sha(string path, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token));
    }

    private sealed record PatchFixture(string Keys, string BaselineManifest, string TargetManifest,
        Dictionary<string, string> BaselineRoots, string BaselinePackages, string PatchPackages,
        string OptionalManifest, string OptionalRuntime, string ShortProject, string TargetVersion = "0.10.7-beta");

    private sealed class SignedPackageTransport(UpdateManifest manifest, string current, string baseline) : HttpMessageHandler
    {
        public long Transferred { get; private set; }
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = manifest.Packages.Single(row => row.Url == request.RequestUri?.AbsoluteUri);
            var path = SafeUpdatePath.Resolve(current, item.Id);
            if (!File.Exists(path)) path = SafeUpdatePath.Resolve(baseline, item.Id);
            var stream = File.OpenRead(path);
            if (stream.Length != item.Size)
            {
                stream.Dispose();
                throw new InvalidDataException("Signed file transfer has an unexpected length: " + item.Id);
            }
            Requests.Add(item.Id);
            Transferred += stream.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        }
    }
}
