using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameExampleTests
{
    [TestMethod]
    public async Task BundledExampleKeepsEditableSideGeometryAndCanRestoreTheSameProject()
    {
        var archive = ThrowingGameExample.ArchivePath;
        if (!File.Exists(archive)) Assert.Inconclusive("The author-approved demo payload was not staged for this build.");
        using var fixture = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(fixture.File("profile"), () => new());
        using var scope = ManagedWorkStorage.Use(storage);
        var store = new ThrowingGameProjects(storage);
        var token = CancellationToken.None;
        var archiveHash = Hash(archive);
        var example = store.CreateExample(archive, token);
        var other = store.CreateExample(archive, token);
        Assert.AreNotEqual(example.Id, other.Id);
        Assert.AreEqual(ThrowingGameExample.Id, example.ExampleId);
        Assert.AreEqual(example.Id, store.Load(example.Id).Id);
        Assert.IsTrue(File.Exists(store.GetWorldImagePath(example)));
        var scene = await store.GetCollisionSceneAsync(example, token);
        Assert.AreEqual(ThrowingGamePerspective.Side, scene.Camera.View);
        Assert.IsNotNull(await store.LoadSideCollisionAsync(scene, token));
        Assert.IsNotNull(await store.LoadObjectZonesAsync(scene, token));
        Assert.IsNotNull(await new ThrowingGameTerrainWork()
            .FindSideGeometryAsync(example.Id, scene.SourcePath, scene.Layout, scene.Camera, token));
        Assert.IsTrue(store.LoadMusic(example.Id).Tracks.All(track => File.Exists(store.GetMusicPath(example.Id, track.Id))));

        var camera = ThrowingGameProjects.ReadCamera(example, side: true)!;
        var alteredSpeed = camera.SpeedPercent == 200 ? 25 : 200;
        store.SaveCamera(example, camera with { SpeedPercent = alteredSpeed }, side: true);
        var soundPath = store.GetMusicPath(example.Id, store.LoadMusic(example.Id).Tracks[0].Id)!;
        File.Delete(soundPath);
        Assert.AreEqual(alteredSpeed, ThrowingGameProjects.ReadCamera(store.Load(example.Id), side: true)!.SpeedPercent);
        Assert.ThrowsExactly<FileNotFoundException>(() => store.ResetExample(example.Id, fixture.File("missing.zip"), token));
        Assert.AreEqual(alteredSpeed, ThrowingGameProjects.ReadCamera(store.Load(example.Id), side: true)!.SpeedPercent);

        var restored = store.ResetExample(example.Id, archive, token);
        Assert.AreEqual(example.Id, restored.Id);
        Assert.AreEqual(example.CreatedUtc, restored.CreatedUtc);
        Assert.AreEqual(camera, ThrowingGameProjects.ReadCamera(store.Load(example.Id), side: true));
        Assert.IsTrue(File.Exists(soundPath));
        Assert.IsNotNull(await store.LoadSideCollisionAsync(await store.GetCollisionSceneAsync(restored, token), token));
        Assert.AreEqual(camera, ThrowingGameProjects.ReadCamera(store.Load(other.Id), side: true));
        Assert.AreEqual(archiveHash, Hash(archive));

        var folder = storage.LegacyJob("ThrowingGames/Projects", restored.Id);
        Directory.Move(folder, folder + ".example-reset-previous");
        Assert.IsTrue(store.List().Any(project => project.Id == restored.Id));
        Assert.IsTrue(Directory.Exists(folder));
        Assert.AreEqual(camera, ThrowingGameProjects.ReadCamera(store.Load(restored.Id), side: true));
    }

    [TestMethod]
    public void ReplacingANormalProjectIsRejected()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(fixture.File("profile"), () => new());
        var store = new ThrowingGameProjects(storage);
        var project = store.Create("Independent project");
        var root = Path.Combine(fixture.File("profile"), "ThrowingGames", "Projects", project.Id);
        var archive = fixture.File("sample.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            zip.CreateEntryFromFile(Path.Combine(root, project.Title + ThrowingGameProjects.Extension), "game.LOPATAGUN");

        Assert.ThrowsExactly<InvalidDataException>(() => store.ResetExample(project.Id, archive, CancellationToken.None));
        Assert.AreEqual(project.Title, store.Load(project.Id).Title);
        Assert.IsNull(store.Load(project.Id).ExampleId);
    }

    private static string Hash(string path)
    {
        using var source = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(source));
    }
}
