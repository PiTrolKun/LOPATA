using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VisualScenario;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSceneRefinementTests
{
    [TestMethod]
    public void ReopeningTheSameBasisKeepsEditsAndAnotherBasisKeepsItsOwnScene()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var profile = files.File("profile");
        var basis = files.File("world.png");
        var renamed = files.File("managed-world.png");
        var changed = files.File("another-world.png");
        var objectImage = files.File("object.png");
        WritePng(basis, 40, 32, SKColors.RosyBrown);
        File.Copy(basis, renamed);
        WritePng(changed, 40, 32, SKColors.BurlyWood);
        WritePng(objectImage, 8, 5, SKColors.Orange);

        var work = new ManagedWorkStorage(profile, () => new());
        var games = new ThrowingGameProjects(work);
        var game = games.Create("Остров");
        Assert.IsNull(games.FindSceneRefinement(game, basis));
        var scene = games.OpenSceneRefinement(game, basis);
        var professional = new ProfessionalImageStore(files.File("professional"));
        var changedScene = professional.ImportLayer(scene, objectImage);

        var reopenedGames = new ThrowingGameProjects(work);
        var reopened = reopenedGames.OpenSceneRefinement(reopenedGames.Load(game.Id), renamed);
        Assert.AreEqual(scene.RootFolder, reopened.RootFolder);
        Assert.AreEqual(changedScene.Id, reopened.CurrentVersionId);
        Assert.HasCount(2, ProfessionalImageStore.LayersFor(reopened.CurrentVersion!));
        Assert.IsTrue(reopenedGames.IsSceneRefinementFolder(reopened.RootFolder));
        Assert.AreEqual(game.Id, reopenedGames.FindSceneRefinementOwner(reopened.RootFolder)?.Id);
        Assert.IsEmpty(professional.List());
        Assert.IsNull(professional.Current());

        var other = reopenedGames.OpenSceneRefinement(game, changed);
        Assert.AreNotEqual(scene.RootFolder, other.RootFolder);
        Assert.HasCount(1, other.Versions);
        Assert.AreEqual(changedScene.Id, reopenedGames.FindSceneRefinement(game, basis)?.CurrentVersionId);
        var falseOwner = Path.Combine(files.Root, "outside", game.Id, "scene-refinement",
            Path.GetFileName(Path.GetDirectoryName(scene.RootFolder))!, scene.Id);
        Assert.IsFalse(reopenedGames.IsSceneRefinementFolder(falseOwner));
        Assert.IsNull(reopenedGames.FindSceneRefinementOwner(falseOwner));
    }

    [TestMethod]
    public async Task ConcurrentOpeningFinishesAnInterruptedImportOnce()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var profile = files.File("profile");
        var basis = files.File("source.png");
        WritePng(basis, 32, 27, SKColors.Green);
        var games = new ThrowingGameProjects(new ManagedWorkStorage(profile, () => new()));
        var game = games.Create("Остров");
        var gameFolder = Path.GetDirectoryName(Directory.EnumerateFiles(profile, "*.LOPATAGUN", SearchOption.AllDirectories).Single())!;
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(basis)));
        var sceneRoot = Path.Combine(gameFolder, "scene-refinement", hash);
        Directory.CreateDirectory(Path.Combine(sceneRoot, Guid.NewGuid().ToString("N")));
        var professional = new ProfessionalImageStore(sceneRoot);
        var waitingForImport = professional.Create(game.Title, VisualComponents.Turbo);
        Assert.IsTrue(games.IsSceneRefinementFolder(waitingForImport.RootFolder));
        Assert.IsNull(games.FindSceneRefinement(game, basis));
        Assert.IsNull(games.FindSceneRefinementOwner(waitingForImport.RootFolder));

        var editors = await Task.WhenAll(
            Task.Run(() => games.OpenSceneRefinement(game, basis)),
            Task.Run(() => games.OpenSceneRefinement(game, basis)));
        Assert.AreEqual(waitingForImport.Id, editors[0].Id);
        Assert.AreEqual(editors[0].Id, editors[1].Id);
        Assert.AreEqual(editors[0].CurrentVersionId, editors[1].CurrentVersionId);
        Assert.HasCount(1, editors[0].Versions);
        Assert.HasCount(1, professional.List());
    }

    [STATestMethod]
    public void TheStepUsesTheWorldsFirstFrameAndKeepsItsDimensions()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var source = files.File("frames.tiff");
        var encoder = new TiffBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 2, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 10, 20, 30, 255, 40, 50, 60, 255 }, 4)));
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 3, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 70, 80, 90, 255, 100, 110, 120, 255, 130, 140, 150, 255 }, 4)));
        using (var stream = File.Create(source)) encoder.Save(stream);

        var games = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var game = games.Create("Остров");
        var scene = games.OpenSceneRefinement(game, source);
        Assert.IsNotNull(scene.CurrentVersion);
        Assert.AreEqual(1, scene.CurrentVersion.Width);
        Assert.AreEqual(2, scene.CurrentVersion.Height);
        var professional = new ProfessionalImageStore(files.File("professional"));
        var bitmap = professional.GetBitmap(scene, scene.CurrentVersion);
        var pixels = new byte[8];
        bitmap.CopyPixels(pixels, 4, 0);
        CollectionAssert.AreEqual(new byte[] { 10, 20, 30, 255, 40, 50, 60, 255 }, pixels);
    }

    private static void WritePng(string path, int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        encoded.SaveTo(stream);
    }
}
