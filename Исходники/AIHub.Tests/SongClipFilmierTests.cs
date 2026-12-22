using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipFilmierTests
{
    [TestMethod]
    public async Task RequiresCurrentWaveCutAndSeparateOptionalAdapterLicense()
    {
        using var files = new MusicProjectTests.Files();
        var storage = new ModelStorageAddresses(Path.Combine(files.Root, "library"));
        var moved = Path.Combine(files.Root, "Перенос", "Режиссёр");
        storage.Publish([new(SongClipFilmier.Id, SongClipFilmier.Revision, files.Root, moved, [])]);
        var cards = SongClipFilmier.Cards(files.Root, storage);
        Assert.HasCount(3, cards);
        Assert.AreEqual(SongClipWaveCutPackage.Current, cards[0].Revision);
        Assert.AreEqual("2a09a2a47c81", cards[1].Revision);
        Assert.AreEqual(moved, cards[2].InstallDirectory);
        Assert.AreEqual(SongClipFilmier.Id, cards[2].ModelArtifactId);
        Assert.HasCount(3, SongClipVariantCatalog.Union([..cards, ..SongClipWaveCutPackage.NewCards(files.Root, storage)]));
        var adapter = cards[2].Files.Single();
        Assert.IsTrue(adapter.SourceUrl.Contains(SongClipFilmier.Revision, StringComparison.Ordinal));
        Assert.AreEqual(114653712, adapter.SizeBytes);
        Assert.AreEqual(64, adapter.Sha256.Length);
        Assert.IsFalse(await SongClipFilmier.ReadyAsync(cards, default));
        var license = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(files.Root, "receipts.json"));
        var entry = license.Entries.Single(e => e.Id == SongClipFilmier.Id);
        Assert.IsFalse(entry.Basic);
        Assert.AreEqual("download", entry.Delivery);
        var contents = entry.License + entry.Ru + entry.En + string.Concat(entry.Texts.Select(license.ReadText));
        Assert.AreEqual(entry.Terms, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents))));
        var previous = ComponentLicenseGate.ConfirmAsync;
        try
        {
            string[] requested = [];
            ComponentLicenseGate.ConfirmAsync = (ids, _) =>
            {
                requested = ids.ToArray();
                return Task.FromCanceled(new CancellationToken(true));
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => SongClipFilmier.OpenAsync(files.Root, default));
            CollectionAssert.AreEquivalent(cards.Select(c => c.ModelArtifactId).ToArray(), requested);
        }
        finally { ComponentLicenseGate.ConfirmAsync = previous; }
    }

    [TestMethod]
    public async Task ComponentChecksRespectAuditAndNeverSubstituteBareWeights()
    {
        using var files = new MusicProjectTests.Files();
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), false);
        var cards = SongClipFilmier.Cards(files.Root, new ModelStorageAddresses(files.Root));
        foreach (var card in cards)
            for (var index = 0; index < card.Files.Count; index++)
            {
                var file = card.Files[index];
                var filePath = SongClipWaveCutPackage.PathOf(card, index);
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                file.SizeBytes = 4;
                file.Sha256 = Convert.ToHexStringLower(SHA256.HashData("good"u8));
                await File.WriteAllTextAsync(filePath, "good");
            }
        var path = SongClipWaveCutPackage.PathOf(cards[2]);
        Task<bool> Check() => SongClipFilmier.ReadyAsync(cards, default);
        await File.WriteAllTextAsync(path, "fake");
        Assert.IsFalse(await Check());
        await File.WriteAllTextAsync(path, "good");
        Assert.IsTrue(await Check());
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.IsTrue(await Check());
        var stamp = File.GetLastWriteTimeUtc(path);
        await File.WriteAllTextAsync(path, "fake");
        File.SetLastWriteTimeUtc(path, stamp);
        using (ComponentAudit.ForceFull()) Assert.IsFalse(await Check());
        await File.WriteAllTextAsync(path, "good");
        Assert.IsTrue(await Check());
        ComponentAudit.Invalidate(cards[2].InstallDirectory);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => Check());
        using (var resource = typeof(SongClipFilmierOverlay).Assembly.GetManifestResourceStream("AIHub.FilmierLayout"))
            Assert.IsNotNull(resource);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipFilmierOverlay.Create(cards[2], default));
        Assert.IsEmpty(Directory.GetFiles(cards[2].InstallDirectory, "*.ninfer"));
        File.Delete(path);
        Assert.IsFalse(await Check());
    }

    [TestMethod, DataRow(135), DataRow(259), DataRow(260), DataRow(325)]
    public void DirectorSelectsExactlyTwoPassesWithNativePath(int length)
    {
        using var files = new MusicProjectTests.Files();
        var prefix = Path.GetPathRoot(files.Root)! + @"Мои модели\";
        var suffix = @"\" + new string('я', 75) + @"\Filmier.ninfer";
        var path = prefix + new string('ж', length - prefix.Length - suffix.Length) + suffix;
        var info = new ProcessStartInfo();
        SongClipWaveCut.AddLoopArguments(info, path);
        CollectionAssert.AreEqual(new[] { "--loop-adapter", length < 248 ? path : @"\\?\" + path, "--loop-passes", "2" },
            info.ArgumentList.ToArray());
        var model = SongClipFilmier.Model;
        Assert.AreEqual(SongClipFilmier.Id, model.Id);
        Assert.IsTrue(model.Revision.EndsWith("/T2", StringComparison.Ordinal));
        Assert.IsTrue(model.Revision.Contains(SongClipWaveCutPackage.Current, StringComparison.Ordinal));
    }
}
