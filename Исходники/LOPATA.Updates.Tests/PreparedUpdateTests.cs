using System.Security.Cryptography;
using System.Text.Json;
using Lopata.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LOPATA.Updates.Tests;

[TestClass]
public sealed class PreparedUpdateTests
{
    [TestMethod]
    public void DirectionStartsUnselectedAndDoesNotChangePendingRelease()
    {
        using var fixture = new UpdateFixture();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, string> { ["test"] = key.ExportSubjectPublicKeyInfoPem() };
        var manifest = UpdateFixture.Manifest("0.2.43-beta", UpdateFixture.Entry("AIHub.exe", "new"));
        var store = new PreparedUpdateStore(fixture.Folder, keys);
        var pending = new PreparedApplicationUpdate(manifest.Version, UpdateDelivery.FilePatch, null, null,
            SignedManifest.Sign(manifest, "test", key), false, manifest.Notes);
        Assert.IsNull(UpdateChannelStore.Read(fixture.Folder));
        store.Save(pending);
        UpdateChannelStore.Save(fixture.Folder, UpdateDelivery.FullInstaller);
        Assert.AreEqual(UpdateDelivery.FullInstaller, UpdateChannelStore.Read(fixture.Folder));
        Assert.AreEqual(pending.Version, store.Read()!.Version);
        Assert.AreEqual(UpdateDelivery.FilePatch, store.Read()!.Delivery);
        Assert.IsFalse(store.Read()!.ApplyOnNextLaunch);
        store.Save(pending with { ApplyOnNextLaunch = true });
        var reopened = new PreparedUpdateStore(fixture.Folder, keys).Read()!;
        Assert.IsTrue(reopened.ApplyOnNextLaunch);
        CollectionAssert.AreEqual(manifest.Notes, reopened.Notes!);
        UpdateChannelStore.Save(fixture.Folder, UpdateDelivery.FilePatch);
        Assert.AreEqual(manifest.Version, store.Read()!.Version);
        store.Clear();
        Assert.IsNull(store.Read());
        Assert.AreEqual(UpdateDelivery.FilePatch, UpdateChannelStore.Read(fixture.Folder));
    }

    [TestMethod]
    public void PendingTargetAndDeliveryCannotBeSubstituted()
    {
        using var fixture = new UpdateFixture();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, string> { ["test"] = key.ExportSubjectPublicKeyInfoPem() };
        var manifest = UpdateFixture.Manifest("0.2.43-beta", UpdateFixture.Entry("AIHub.exe", "new"));
        var pending = new PreparedApplicationUpdate(manifest.Version, UpdateDelivery.FilePatch, null, null,
            SignedManifest.Sign(manifest, "test", key), false);
        var store = new PreparedUpdateStore(fixture.Folder, keys);
        Assert.ThrowsExactly<InvalidDataException>(() => store.Save(pending with { Version = "0.2.44-beta" }));
        Assert.ThrowsExactly<InvalidDataException>(() => store.Save(pending with { Delivery = UpdateDelivery.FullInstaller }));
        Assert.IsNull(store.Read());
    }

    [TestMethod]
    public async Task DiscardAfterRollbackCancelsScheduledPatchAndClearsOnlyItsOwnCache()
    {
        using var fixture = new UpdateFixture();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, string> { ["test"] = key.ExportSubjectPublicKeyInfoPem() };
        var state = Path.Combine(fixture.Folder, "state");
        var profile = Path.Combine(fixture.Folder, "results");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "storage-settings.json"),
            JsonSerializer.Serialize(new { results = new { locations = new[] { new { path = profile } } } }));
        var workspace = ConfiguredUpdateWorkspace.Resolve(profile, state);

        var previous = Sign("0.10.19-beta", UpdateFixture.Entry("AIHub.exe", "installed", "shared.zip"));
        var target = Sign("0.10.21-beta", UpdateFixture.Entry("AIHub.exe", "patch", "patch.zip"),
            UpdateFixture.Entry("Shared.dll", "shared", "shared.zip"));
        var store = new PreparedUpdateStore(state, keys);
        var pending = new PreparedApplicationUpdate("0.10.21-beta", UpdateDelivery.FilePatch, null, null, target, true);
        var engine = new UpdateTransaction(fixture.Roots, keys, state);
        fixture.Put("AIHub.exe", "installed");
        fixture.Put("project.txt", "user project");
        await engine.RegisterInstalledAsync(previous);
        store.Save(pending);
        foreach (var directory in new[] { state, workspace })
        {
            Write(directory, "packages/patch.zip", "patch.zip");
            Write(directory, "packages/shared.zip", "shared.zip");
            Write(directory, "staging/0.10.21/app/AIHub.exe", "patch");
            Write(directory, "staging/0.10.21/app/Shared.dll", "shared");
            Write(directory, "staging/0.10.21/extra.txt", "untouched");
        }

        var transaction = await engine.PrepareAsync(previous, target, Path.Combine(workspace, "staging/0.10.21"));
        await engine.ApplyAsync(transaction);
        await Assert.ThrowsExactlyAsync<IOException>(() => engine.DiscardPreparedPatchAsync(pending, profile));
        Assert.IsTrue(store.Read()!.ApplyOnNextLaunch);
        await engine.RecoverAsync();

        Assert.IsTrue(await engine.DiscardPreparedPatchAsync(pending, profile));
        Assert.IsNull(store.Read());
        Assert.AreEqual(UpdatePhase.RolledBack, engine.ReadJournal()!.Phase);
        Assert.AreEqual("installed", File.ReadAllText(Path.Combine(fixture.App, "AIHub.exe")));
        Assert.AreEqual("user project", File.ReadAllText(Path.Combine(fixture.App, "project.txt")));
        foreach (var directory in new[] { state, workspace })
        {
            Assert.IsFalse(File.Exists(Path.Combine(directory, "packages/patch.zip")));
            Assert.IsFalse(File.Exists(Path.Combine(directory, "staging/0.10.21/app/AIHub.exe")));
            Assert.IsFalse(File.Exists(Path.Combine(directory, "staging/0.10.21/app/Shared.dll")));
            Assert.IsTrue(File.Exists(Path.Combine(directory, "packages/shared.zip")));
            Assert.IsTrue(File.Exists(Path.Combine(directory, "staging/0.10.21/extra.txt")));
        }

        SignedManifest Sign(string version, params UpdateFile[] files)
        {
            var manifest = UpdateFixture.Manifest(version, files);
            return SignedManifest.Sign(manifest with
            {
                Packages = manifest.Packages.Select(package => package with
                    { Size = package.Id.Length, Sha256 = UpdateFixture.Hash(package.Id) }).ToArray(),
            }, "test", key);
        }

        static void Write(string directory, string relative, string contents)
        {
            var path = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
        }
    }

    [TestMethod]
    public async Task DiscardRejectsReplacedPatchAndStillCancelsWhenCacheDriveIsUnavailable()
    {
        using var fixture = new UpdateFixture();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, string> { ["test"] = key.ExportSubjectPublicKeyInfoPem() };
        var state = Path.Combine(fixture.Folder, "state");
        var store = new PreparedUpdateStore(state, keys);
        var engine = new UpdateTransaction(fixture.Roots, keys, state);
        fixture.Put("AIHub.exe", "installed");
        await engine.RegisterInstalledAsync(Release("0.10.19-beta", "installed"));
        var stale = new PreparedApplicationUpdate("0.10.21-beta", UpdateDelivery.FilePatch, null, null,
            Release("0.10.21-beta", "broken"), true);
        var current = stale with { Version = "0.10.22-beta", Files = Release("0.10.22-beta", "fixed") };
        store.Save(current);
        await Assert.ThrowsExactlyAsync<IOException>(() => engine.DiscardPreparedPatchAsync(stale, fixture.Folder));
        Assert.AreEqual(current.Version, store.Read()!.Version);

        File.WriteAllText(Path.Combine(fixture.Folder, "storage-settings.json"),
            JsonSerializer.Serialize(new { results = new { locations = new[] { new { path = Path.Combine(fixture.Folder, "missing") } } } }));
        Assert.IsFalse(await engine.DiscardPreparedPatchAsync(current, fixture.Folder));
        Assert.IsNull(store.Read());

        SignedManifest Release(string version, string contents) => SignedManifest.Sign(
            UpdateFixture.Manifest(version, UpdateFixture.Entry("AIHub.exe", contents)), "test", key);
    }
}
