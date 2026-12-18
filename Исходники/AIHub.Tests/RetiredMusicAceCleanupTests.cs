using System.IO;
using System.Security.Cryptography;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class RetiredMusicAceCleanupTests
{
    private static readonly byte[] Contents = [1, 2, 3];
    private static IReadOnlyList<ManagedModelArtifactCard> FixtureCards(string root)
    {
        var cards = MusicAceCatalog.PinnedCards(root);
        foreach (var card in cards)
        {
            var sample = card.Files[0];
            sample.SizeBytes = Contents.Length;
            sample.Sha256 = Convert.ToHexStringLower(SHA256.HashData(Contents));
        }
        return cards;
    }

    private static string WriteSample(ManagedModelArtifactCard card)
    {
        var path = Path.Combine(card.InstallDirectory, card.Files[0].RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Contents);
        return path;
    }

    [TestMethod]
    public async Task OnlyAfterUpdateMigrateBeforeRemovalAndDoNotRepeat()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: false);
        var library = new ManagedModelLibraryStore(files.File("library"));
        var root = files.File("models");
        var cards = FixtureCards(root);
        var paths = cards.Select(card => WriteSample(library.Upsert(card))).ToArray();
        var user = Path.Combine(cards[0].InstallDirectory, "user.mp3");
        var partial = paths[1] + ".part";
        File.WriteAllBytes(user, Contents);
        File.WriteAllBytes(partial, Contents);
        var calls = 0;
        (int, int) Migrate()
        {
            Assert.IsTrue(paths.All(File.Exists));
            calls++;
            return (1, 0);
        }
        Task<RetiredMusicAceCleanup.Result?> Run(bool updated) => RetiredMusicAceCleanup.RunAsync(
            library, files.File("app-data"), [root], updated, Migrate, new NullModelUsageGuard(), default, FixtureCards);

        Assert.IsNull(await Run(false));
        Assert.AreEqual(0, calls);
        var result = await Run(true);
        Assert.IsTrue(result is { Complete: true, Migrated: 1, Failed: 0, Bytes: 9 });
        Assert.IsFalse(paths.Any(File.Exists));
        CollectionAssert.AreEqual(Contents, File.ReadAllBytes(user));
        CollectionAssert.AreEqual(Contents, File.ReadAllBytes(partial));
        foreach (var card in cards)
            Assert.AreEqual(ManagedModelStatuses.FilesRemoved, library.Load(card.ModelArtifactId)!.Status);
        Assert.IsNull(await Run(true));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public async Task FailedProjectMigrationAndBusyModelDeferUntilOrdinaryRestart()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: false);
        var library = new ManagedModelLibraryStore(files.File("library"));
        var root = files.File("models");
        var path = WriteSample(library.Upsert(FixtureCards(root)[0]));
        Task<RetiredMusicAceCleanup.Result?> Run(bool updated, bool failed, bool busy) =>
            RetiredMusicAceCleanup.RunAsync(library, files.File("app-data"), [root], updated,
                () => (0, failed ? 1 : 0), new DelegateModelUsageGuard(_ => busy), default, FixtureCards);

        Assert.IsTrue(await Run(true, true, false) is { Complete: false, Failed: 1 });
        Assert.IsTrue(File.Exists(path));
        Assert.IsTrue(await Run(false, false, true) is { Complete: false });
        Assert.IsTrue(File.Exists(path));
        Assert.IsTrue(await Run(false, false, false) is { Complete: true, Bytes: 3 });
        Assert.IsFalse(File.Exists(path));
    }

    [TestMethod]
    public async Task MigrateProjectsEvenWhenTheUserAlreadyRemovedTheModel()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var projects = new MusicProjects(files.File("projects"));
        var project = projects.Fix(projects.CreateDraft(), new MusicProjectSnapshot
        {
            Model = MusicAceCatalog.ModelName, Variation = MusicAceCatalog.Variation,
            ModelRevision = MusicAceCatalog.ModelRevision, Expert = MusicAceCatalog.Defaults(),
            Lyrics = "Текст без готовых треков", DurationSeconds = 120
        });
        var result = await RetiredMusicAceCleanup.RunAsync(new ManagedModelLibraryStore(files.File("library")),
            files.File("app-data"), [], true, projects.MigrateAceToFlash, new NullModelUsageGuard(), default);
        Assert.IsTrue(result is { Complete: true, Migrated: 1, Bytes: 0 });
        Assert.AreEqual(MusicFlashCatalog.Variation, projects.Load(project.Id).Saved.Variation);
    }

    [TestMethod]
    [DataRow("changed")]
    [DataRow("unregistered")]
    [DataRow("other-model")]
    [DataRow("other-consumer")]
    [DataRow("pinned")]
    [DataRow("forged-root")]
    [DataRow("outside-directory")]
    [DataRow("unsafe-path")]
    [DataRow("untrusted-hash")]
    public async Task PreserveAnythingWithoutExclusiveOwnership(string reason)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: false);
        var library = new ManagedModelLibraryStore(files.File("library"));
        var root = files.File("models");
        var card = FixtureCards(reason == "forged-root" ? files.File("outside") : root)[0];
        if (reason == "outside-directory") card.InstallDirectory = files.File("outside");
        if (reason == "unsafe-path") card.Files[0].RelativePath = "../unrelated.txt";
        if (reason == "untrusted-hash") card.Files[0].Sha256 = new string('0', 64);
        if (reason == "other-consumer") card.Consumers.Add(new() { Id = "foreign" });
        if (reason == "pinned") card.IsPinned = true;
        var path = WriteSample(card);
        if (reason == "changed") File.WriteAllBytes(path, [9, 8, 7]);
        var before = File.ReadAllBytes(path);
        if (reason != "unregistered") library.Upsert(card);
        if (reason == "other-model")
            library.Upsert(new() { ModelArtifactId = MusicFlashCatalog.Variation, InstallDirectory = card.InstallDirectory,
                ModelsRoot = root, Files = [card.Files[0]] });
        await RetiredMusicAceCleanup.RunAsync(library, files.File("app-data"), [root], true,
            () => (0, 0), new NullModelUsageGuard(), default, FixtureCards);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(path));
    }

    [TestMethod]
    public async Task CachesRemoveOnlyFilesMatchingEmbeddedManifest()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: false);
        var library = new ManagedModelLibraryStore(files.File("library"));
        var root = files.File("models");
        WriteSample(library.Upsert(FixtureCards(root)[0]));
        var appData = files.File("app-data");
        var cache = Path.Combine(appData, "Music", "Python", MusicAceCatalog.RuntimeRevision, "Lib", "site-packages", "transformers");
        Directory.CreateDirectory(cache);
        var pinned = Path.Combine(cache, "py.typed");
        var changed = Path.Combine(cache, "__init__.py");
        var user = Path.Combine(cache, "notes.txt");
        File.WriteAllBytes(pinned, []);
        File.WriteAllBytes(changed, Contents);
        File.WriteAllBytes(user, Contents);
        await RetiredMusicAceCleanup.RunAsync(library, appData, [root], true, () => (0, 0),
            new NullModelUsageGuard(), default, FixtureCards);
        Assert.IsFalse(File.Exists(pinned));
        CollectionAssert.AreEqual(Contents, File.ReadAllBytes(changed));
        CollectionAssert.AreEqual(Contents, File.ReadAllBytes(user));
    }
}
