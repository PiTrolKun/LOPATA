using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipDirectionAgentTests
{
    [TestMethod]
    public void FilmierIsAnOptInSongClipOperationAndDoesNotChangeTheVideoBundles()
    {
        const string scenario = ScenarioNavigationCatalog.SongClip;
        var details = JsonSerializer.SerializeToElement(AgentProjects.Describe(scenario), AgentProtocol.Json);
        Assert.IsTrue(details.GetProperty("modelOperations").EnumerateArray().Any(op => op.ValueEquals("filmier")));
        var properties = details.GetProperty("dataSchema").GetProperty("properties");
        Assert.IsFalse(properties.GetProperty("variant").GetProperty("enum").EnumerateArray().Any(op => op.ValueEquals("filmier")));
        StringAssert.Contains(properties.GetProperty("newDirection").GetProperty("description").GetString()!, "'filmier'");
        AgentModelPlan.Validate(scenario, "filmier");
        Assert.ThrowsExactly<ArgumentException>(() => AgentModelPlan.Validate(ScenarioNavigationCatalog.Shorts, "filmier"));
        var root = Path.GetTempPath();
        var filmier = AgentModelPlan.SongClipCards(root, "filmier");
        CollectionAssert.AreEqual(new[] { SongClipWaveCutPackage.Id, SongClipWaveCutPackage.EngineId, SongClipFilmier.Id },
            filmier.Select(c => c.ModelArtifactId).ToArray());
        Assert.AreEqual(SongClipWaveCutPackage.Latest.Revision, filmier[1].Revision);
        foreach (var operation in new[] { SongClipDeno.Mode, "deno-accelerated", "deno-turbo", PiH3Components.VariantId })
        {
            var accelerated = operation is "deno-accelerated" or "deno-turbo";
            var expected = SongClipVariantCatalog.Cards(accelerated ? SongClipDeno.Mode : operation, root, accelerated);
            CollectionAssert.AreEqual(expected.Select(c => c.ModelArtifactId).ToArray(),
                AgentModelPlan.SongClipCards(root, operation).Select(c => c.ModelArtifactId).ToArray());
        }
    }

#if UPDATE_STAND
    [TestMethod]
    public async Task FilmierCheckInEmptyStandDoesNotDownloadOrInstallModels()
    {
        var storage = AgentProjectTestStand.Open();
        var root = storage.Models.Locations.Single().Path;
        var ready = await AgentModelPlan.PrepareAsync(storage, 1, ScenarioNavigationCatalog.SongClip, "filmier", false,
            new Progress<AIHub.Models.ManagedModelDownloadProgress>(), CancellationToken.None);
        Assert.IsFalse(ready);
        Assert.IsFalse(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
    }
#endif

    [TestMethod]
    public void OmittedCardAllowsTheSingerToPerformAcrossAllViewsAndPreservesExplicitSilentRoles()
    {
        SongClipReference[] images = [
            new("attachments/front.png", "performer", "Singer"),
            new("attachments/profile.png", "performer", "Profile")
        ];
        AgentProjects.SongCharacterDirection.Default.Apply(images, 0);
        Assert.AreEqual("leadVocal", images[0].Direction!.Role);
        Assert.IsTrue(images.All(r => r.Direction!.CanSing));
        Assert.AreEqual(images[0].Direction!.EntityId, images[1].Direction!.EntityId);
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "attachments/song.wav", images[0].File, "Song", "", "", new(), "models", 2)
            { NewDirection = true, References = images, PlanningVersion = SongClipVisualProtocol.Version };
        var shot = new SongClipMontageShot(1, 0, 6, "<Subject 1> singing.", [], "cut", true, [1, 2], "medium", "eye");
        var hints = SongClipDirectionReference.H3(attempt, shot);
        StringAssert.Contains(hints, "<Subject 2> is another view of <Subject 1>");
        Assert.IsFalse(hints.Contains("No speech or singing") || hints.Contains("No singing"));
        SongClipReference[] silent = [new("attachments/guest.png", "performer", "Guest")];
        new AgentProjects.SongCharacterDirection { Category = "support" }.Apply(silent, 0);
        Assert.IsFalse(silent[0].Direction!.CanSing);
    }

    [TestMethod]
    public void RepeatedCharacterIsRejectedBeforeLookingUpOrCopyingItsImages()
    {
        var characterId = Guid.NewGuid().ToString("N");
        var data = JsonSerializer.SerializeToElement(new
        {
            title = "Draft", prompt = "Singer on stage", newDirection = true,
            characters = new object[] { new { characterId }, new { characterId, additionalImageIds = new[] { Guid.NewGuid().ToString("N") } } }
        });
        var folder = Directory.CreateTempSubdirectory("lopata-agent-views-");
        try
        {
            var error = Assert.ThrowsExactly<InvalidDataException>(() => AgentProjects.Create("song_clip", data, folder.FullName));
            StringAssert.Contains(error.Message, "additionalImageIds");
            Assert.IsFalse(folder.EnumerateFileSystemInfos().Any());
        }
        finally { folder.Delete(recursive: true); }
    }
}
