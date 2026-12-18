using System.IO;
using System.Text.Json.Nodes;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicAceProjectMigrationTests
{
    private static MusicProjectSnapshot Ace() => new() {
        Model = MusicAceCatalog.ModelName, Variation = MusicAceCatalog.Variation, ModelRevision = MusicAceCatalog.ModelRevision,
        Expert = MusicAceCatalog.Defaults(), ModelSettings = new() { [MusicAceCatalog.Variation] = MusicAceCatalog.Defaults() },
        Lyrics = "Песня без записи", Artist = "Автор", Title = "Название", Comment = "Заметка", DurationSeconds = 120
    };

    [TestMethod]
    public Task ProjectWithoutResultsOpensInFlashWithoutInstalledModels() => ScenarioNavigationTests.Sta(() => {
        using var files = new MusicProjectTests.Files();
        var projects = new MusicProjects(Path.Combine(files.Root, "projects"));
        Assert.AreEqual((0, 0), projects.MigrateAceToFlash());
        var snapshot = Ace() with { OutputFolder = files.Root };
        var project = projects.Fix(projects.CreateDraft(), snapshot);
        Assert.AreEqual((1, 0), projects.MigrateAceToFlash());

        using var view = new MusicWorkspaceControl(projects, new MusicGenerationJobs(Path.Combine(files.Root, "jobs")),
            new MusicOutputPreferences(Path.Combine(files.Root, "output.json")));
        var l = new LocalizationService(); l.Load("ru"); view.Localize(l.T); view.ConfigureOutput(files.Root, _ => { });
        view.Projects.Open(project.Id);
        Assert.AreEqual(MusicFlashCatalog.Variation, view.Generation.Variation);
        Assert.AreEqual(MusicFlashCatalog.Variation, view.Generation.ExpertSettings.Variation);
        Assert.AreEqual(snapshot.Title, view.Generation.Options.Title);
        Assert.AreEqual(snapshot.Lyrics, view.Editor.Lyrics);
        Assert.HasCount(0, view.Projects.Current.Steps);
    });

    [TestMethod]
    public void MigrationChangesOnlyOpeningModelAndKeepsHistoryWhenJobIsMissing()
    {
        using var files = new MusicProjectTests.Files();
        var store = new MusicProjects(files.Root);
        var snapshot = Ace();
        var flash = MusicFlashCatalog.Defaults();
        flash.Values["seed"] = 185;
        snapshot.ModelSettings[MusicFlashCatalog.Variation] = flash;
        var project = store.AddRequest(store.CreateDraft(), Guid.NewGuid().ToString("N"), snapshot);
        var path = Path.Combine(files.Root, project.Id + ".project.json");
        var original = JsonNode.Parse(File.ReadAllText(path))!;
        original["Schema"] = 1;
        original["Saved"]!["ExtraField"] = "untouched";
        original["Steps"]![0]!["ExtraField"] = 123;
        var raw = original.ToJsonString();
        File.WriteAllText(path, raw);

        Assert.AreEqual((1, 0), store.MigrateAceToFlash());
        var migrated = store.Load(project.Id);
        Assert.AreEqual(MusicFlashCatalog.Variation, migrated.Saved.Variation);
        Assert.AreEqual(MusicFlashCatalog.ModelName, migrated.Saved.Model);
        Assert.AreEqual(MusicFlashCatalog.ModelRevision, migrated.Saved.ModelRevision);
        Assert.AreEqual(185, migrated.Saved.Expert.Integer("seed"));
        Assert.AreEqual(MusicAceCatalog.Variation, migrated.Steps.Single().Snapshot.Variation);
        var once = File.ReadAllText(path);
        var result = JsonNode.Parse(once)!;
        foreach (var key in new[] { "Model", "Variation", "ModelRevision", "Expert" })
            original["Saved"]![key] = result["Saved"]![key]!.DeepClone();
        Assert.IsTrue(JsonNode.DeepEquals(original, result));
        Assert.AreEqual((0, 0), store.MigrateAceToFlash());
        Assert.AreEqual(once, File.ReadAllText(path));
        Assert.AreEqual(raw, File.ReadAllText(path + ".ace-flash.bak"));
    }

    [TestMethod]
    public void CorruptProjectDoesNotBlockOthersAndUnrelatedProjectsAreUntouched()
    {
        using var files = new MusicProjectTests.Files();
        var store = new MusicProjects(files.Root);
        var other = store.AddRequest(store.CreateDraft(), Guid.NewGuid().ToString("N"), Ace());
        store.Fix(other, new MusicProjectSnapshot());
        var otherPath = Path.Combine(files.Root, other.Id + ".project.json");
        var raw = File.ReadAllText(otherPath);
        var badPath = Path.Combine(files.Root, Guid.NewGuid().ToString("N") + ".project.json");
        File.WriteAllText(badPath, "{");
        var project = store.Fix(store.CreateDraft(), Ace());

        Assert.AreEqual((1, 1), store.MigrateAceToFlash());
        Assert.AreEqual(MusicFlashCatalog.Variation, store.Load(project.Id).Saved.Variation);
        Assert.AreEqual("{", File.ReadAllText(badPath));
        Assert.AreEqual(raw, File.ReadAllText(otherPath));
        Assert.IsFalse(File.Exists(otherPath + ".ace-flash.bak"));
    }
}
