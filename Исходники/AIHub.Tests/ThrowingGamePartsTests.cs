using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGamePartsTests
{
    [TestMethod]
    public void PartsRoundTripWithoutDiscardingTheLatestSceneSettings()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Part library");
        Assert.HasCount(0, ThrowingGameProjects.ReadParts(project));

        var launcher = new ThrowingGameLauncherSettings(45, 20);
        store.SaveLauncher(project, launcher);
        var part = new ThrowingGamePart(Guid.NewGuid(), "Планка с накладкой", .65, 20,
            [new(ThrowingGamePartShape.Box, SizeY: .8), new(ThrowingGamePartShape.Wedge, X: .2, RotateZ: -45, Softness: 82)]);
        store.SaveParts(project, [part]);
        var reopened = store.Load(project.Id);
        Assert.AreEqual(launcher, ThrowingGameProjects.ReadLauncher(reopened));
        var saved = ThrowingGameProjects.ReadParts(reopened).Single();
        Assert.AreEqual(part, saved with { Primitives = part.Primitives });
        CollectionAssert.AreEqual(part.Primitives, saved.Primitives);
        Assert.IsNull(saved.Primitives[0].TextureFile);
        Assert.IsFalse(saved.Primitives[0].TexturePerFace);

        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveParts(reopened, [part, part]));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveParts(reopened, [part with { MassKg = 0 }]));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveParts(reopened, [part with { Primitives = [new(Softness: 110)] }]));
        Assert.AreEqual(part.Id, ThrowingGameProjects.ReadParts(store.Load(project.Id)).Single().Id);
        store.SaveParts(reopened, []);
        Assert.IsNull(store.Load(project.Id).Scene["parts"]);
    }

    [STATestMethod]
    public void PartArtworkSurvivesItsSourceAndOnlyReferencedFilesAreImported()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Part artwork");
        var original = files.File("selected.data");
        var unused = files.File("unused.png");
        WriteTexture(original, 25);
        WriteTexture(unused, 75);
        var name = ThrowingGameProjects.InspectPartTexture(original);
        var unrelatedName = ThrowingGameProjects.InspectPartTexture(unused);
        StringAssert.EndsWith(name, ".png");
        var primitive = new ThrowingGamePartPrimitive(ThrowingGamePartShape.Wedge) { TextureFile = name, TexturePerFace = true };
        var part = new ThrowingGamePart(Guid.NewGuid(), "Клин", .1, 25, [primitive]);
        var originalBytes = File.ReadAllBytes(original);

        store.SaveParts(project, [part], new Dictionary<string, string> { [name] = original, [unrelatedName] = unused });
        File.Delete(original);
        var reopened = store.Load(project.Id);
        var restored = ThrowingGameProjects.ReadParts(reopened).Single().Primitives.Single();
        Assert.AreEqual(primitive, restored);
        var projectCopy = store.ResolvePartTexture(reopened, restored.TextureFile!);
        CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(projectCopy));
        Assert.ThrowsExactly<FileNotFoundException>(() => store.ResolvePartTexture(reopened, unrelatedName));
        Assert.ThrowsExactly<InvalidDataException>(() => store.ResolvePartTexture(reopened, "../selected.png"));
        store.SaveParts(reopened, [part]);
    }

    [STATestMethod]
    public void ArtworkChangedAfterInspectionLeavesSavedPartsIntact()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Stale artwork");
        var part = new ThrowingGamePart(Guid.NewGuid(), "Брусок", 1, 50, [new()]);
        var saved = store.SaveParts(project, [part]);
        var image = files.File("changing.png");
        WriteTexture(image, 20);
        var name = ThrowingGameProjects.InspectPartTexture(image);
        WriteTexture(image, 90);
        var differentName = ThrowingGameProjects.InspectPartTexture(image);
        var edited = part with { Primitives = [new() { TextureFile = name }] };

        var failure = Assert.ThrowsExactly<InvalidDataException>(() =>
            store.SaveParts(saved, [edited], new Dictionary<string, string> { [name] = image }));
        Assert.AreEqual("ThrowingGames.Parts.TextureFailed", failure.Message);
        Assert.IsNull(ThrowingGameProjects.ReadParts(store.Load(project.Id)).Single().Primitives.Single().TextureFile);
        Assert.ThrowsExactly<FileNotFoundException>(() => store.ResolvePartTexture(saved, differentName));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveParts(saved,
            [part with { Primitives = [new(ThrowingGamePartShape.Sphere) { TextureFile = name, TexturePerFace = true }] }]));
        File.WriteAllBytes(image, [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
        Assert.ThrowsExactly<InvalidDataException>(() => ThrowingGameProjects.InspectPartTexture(image));
    }

    [TestMethod]
    public void SaveEnforcesAssemblySizeIncludingRotationWhenALimitIsKnown()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Size limit");
        var part = new ThrowingGamePart(Guid.NewGuid(), "Куб", 1, 50, [new(SizeX: .8, SizeY: .8, SizeZ: .8)]);
        var saved = store.SaveParts(project, [part], maximumPartSize: 1);
        var rotated = part with { Primitives = [part.Primitives[0] with { RotateZ = 45 }] };

        var failure = Assert.ThrowsExactly<InvalidDataException>(() => store.SaveParts(saved, [rotated], maximumPartSize: 1));
        Assert.AreEqual("ThrowingGames.Parts.SizeExceeded", failure.Message);
        Assert.AreEqual(part.Primitives[0], ThrowingGameProjects.ReadParts(store.Load(project.Id)).Single().Primitives.Single());
        store.SaveParts(saved, [rotated], maximumPartSize: 1.2);
    }

    [TestMethod]
    public void ProjectReopensAtTheSupportedPartAndPrimitiveCounts()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Full part library");
        var primitive = new ThrowingGamePartPrimitive(ThrowingGamePartShape.Cylinder,
            19.999999999999996, .010000000000000002, 19.999999999999996,
            -49.99999999999999, 49.99999999999999, -49.99999999999999,
            179.99999999999997, -179.99999999999997, 179.99999999999997, 99.99999999999999);
        var primitives = Enumerable.Repeat(primitive, ThrowingGamePart.MaximumPrimitives).ToArray();
        var parts = Enumerable.Range(0, ThrowingGamePart.MaximumParts)
            .Select(_ => new ThrowingGamePart(Guid.NewGuid(), new string('Я', ThrowingGamePart.MaximumNameLength), 10, 50, primitives))
            .ToArray();

        store.SaveParts(project, parts);
        var saved = ThrowingGameProjects.ReadParts(store.Load(project.Id));

        Assert.HasCount(ThrowingGamePart.MaximumParts, saved);
        CollectionAssert.AreEqual(parts.Select(part => part.Id).ToArray(), saved.Select(part => part.Id).ToArray());
        foreach (var part in saved) CollectionAssert.AreEqual(primitives, part.Primitives);
    }

    [TestMethod]
    public void AgentPartDraftUsesDiskSettingsAndRejectsInvalidAssemblyBeforeCreatingProject()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var scenario = ScenarioNavigationCatalog.ThrowingGames;
        var schema = JsonSerializer.SerializeToElement(AgentProjects.Describe(scenario)).GetProperty("dataSchema");
        Assert.IsTrue(schema.GetProperty("properties").TryGetProperty("parts", out var partsSchema));
        StringAssert.Contains(partsSchema.GetRawText(), "\"cylinder\"");
        Assert.IsFalse(partsSchema.GetRawText().Contains("\"textureFile\"", StringComparison.Ordinal));
        Assert.IsFalse(partsSchema.GetRawText().Contains("\"texturePerFace\"", StringComparison.Ordinal));

        using var input = JsonDocument.Parse("""
            { "title": "Part draft", "parts": [{
                "name": "Планка",
                "massKg": 2.5,
                "softness": 20,
                "primitives": [
                    { "shape": "box", "sizeY": 1.2 },
                    { "shape": "cylinder", "x": 0.1, "rotateZ": 90, "softness": 80 }
                ]
            }] }
            """);
        var store = new ThrowingGameProjects();
        var response = JsonSerializer.SerializeToElement(AgentProjects.Create(scenario, input.RootElement));
        var project = store.Load(response.GetProperty("projectId").GetString()!);
        var part = ThrowingGameProjects.ReadParts(project).Single();
        Assert.AreNotEqual(Guid.Empty, part.Id);
        Assert.AreEqual("Планка", part.Name);
        Assert.AreEqual(2.5d, part.MassKg);
        Assert.AreEqual(20d, part.Softness);
        CollectionAssert.AreEqual(new ThrowingGamePartPrimitive[]
        {
            new(SizeY: 1.2),
            new(ThrowingGamePartShape.Cylinder, X: .1, RotateZ: 90, Softness: 80)
        }, part.Primitives);

        using var invalid = JsonDocument.Parse("""
            { "title": "Empty part draft", "parts": [{ "name": "Пустая", "primitives": [] }] }
            """);
        Assert.ThrowsExactly<InvalidDataException>(() => AgentProjects.Create(scenario, invalid.RootElement));
        using var localTexture = JsonDocument.Parse("""
            { "title": "Requested local texture", "parts": [{ "name": "Куб", "primitives": [
                { "textureFile": "../../image.png" }
            ] }] }
            """);
        Assert.ThrowsExactly<JsonException>(() => AgentProjects.Create(scenario, localTexture.RootElement));
        Assert.HasCount(1, store.List());
    }

    private static void WriteTexture(string path, byte shade)
    {
        var raster = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr24, null, new[] { shade, shade, shade }, 3);
        var image = new PngBitmapEncoder();
        image.Frames.Add(BitmapFrame.Create(raster));
        using var stream = File.Create(path);
        image.Save(stream);
    }
}
