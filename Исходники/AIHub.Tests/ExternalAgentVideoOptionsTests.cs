using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;

namespace AIHub.Tests;

[TestClass]
public sealed class ExternalAgentVideoOptionsTests
{
    [TestMethod]
    public async Task AgentCatalogUsesCurrentMechanicsAndNativeVideoChoices()
    {
        var info = JsonSerializer.SerializeToElement(await AgentTools.CallAsync("lopata_info", Parse("{}")), AgentProtocol.Json);
        Assert.AreEqual(64, info.GetProperty("capabilitiesRevision").GetString()!.Length);
        var diagnostics = info.GetProperty("diagnosticChecks");
        Assert.IsTrue(diagnostics.GetProperty("userInitiatedOnly").GetBoolean());
        CollectionAssert.AreEqual(AIHub.Services.Diagnostics.StandService.Cases.Select(c => c.Code).ToArray(),
            diagnostics.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToArray());
        CollectionAssert.AreEquivalent(ScenarioNavigationCatalog.CloudTags.Select(x => x.Id).ToArray(),
            info.GetProperty("mechanics").EnumerateArray().Select(x => x.GetProperty("id").GetString()!).ToArray());
        var song = Description(ScenarioNavigationCatalog.SongClip);
        var options = song.GetProperty("dataSchema").GetProperty("properties");
        CollectionAssert.AreEqual(SongClipVariantCatalog.VisibleVariants.Where(v => v.Available).Select(v => v.Id).ToArray(),
            options.GetProperty("variant").GetProperty("enum").EnumerateArray().Select(v => v.GetString()!).ToArray());
        CollectionAssert.AreEqual(PiH3Components.StepOptions.ToArray(), options.GetProperty("piH3Steps").GetProperty("enum")
            .EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Number).Select(v => v.GetInt32()).ToArray());
        CollectionAssert.AreEqual(SongClipDeno.Sizes.Select(x => Math.Min(x.Height, x.Width)).Distinct().ToArray(),
            options.GetProperty("deno").GetProperty("properties").GetProperty("resolution").GetProperty("enum")
                .EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.IsTrue(song.GetProperty("modelOperations").EnumerateArray().Any(op => op.ValueEquals("deno-accelerated")));
        Assert.IsTrue(song.GetProperty("modelOperations").EnumerateArray().Any(op => op.ValueEquals("deno-turbo")));
        Assert.IsTrue(Description(ScenarioNavigationCatalog.Shorts).GetProperty("modelOperations")
            .EnumerateArray().Any(op => op.ValueEquals("generate/from-song-turbo")));
        Assert.AreEqual("boolean", options.GetProperty("deno").GetProperty("properties").GetProperty("turbo").GetProperty("type").GetString());
    }

    [TestMethod]
    public void DirectionDraftAlwaysUsesCardsAndPublishesTheAllowedInputsOnly()
    {
        using var folder = new ProjectFolder();
        var store = new SongClipStore(folder.Path);
        var options = Description(ScenarioNavigationCatalog.SongClip).GetProperty("dataSchema").GetProperty("properties");
        Assert.IsTrue(options.GetProperty("newDirection").GetProperty("deprecated").GetBoolean());
        Assert.IsFalse(options.GetProperty("newDirection").GetProperty("default").GetBoolean());
        var card = options.GetProperty("characterDirections").GetProperty("items").GetProperty("properties");
        Assert.IsTrue(card.GetProperty("groupPart").GetProperty("enum").EnumerateArray().Any(v => v.ValueEquals("left")));
        Assert.IsTrue(card.GetProperty("portraitPart").GetProperty("enum").EnumerateArray().Any(v => v.ValueEquals("right")));
        Assert.IsTrue(card.TryGetProperty("portraitCharacter", out _));
        Assert.IsFalse(card.TryGetProperty("castReview", out _));
        Assert.IsTrue(card.GetProperty("traits").TryGetProperty("description", out _));
        Assert.IsFalse(card.TryGetProperty("reading", out _));
        var result = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"Test","prompt":"Slow dolly","deno":{"ultraProfile":"SS12"},"newDirection":true}""", folder.Path);
        var project = store.Load(Text(result, "projectId"));
        Assert.AreEqual(true, project.NewDirection);
        Assert.AreEqual(1, project.LibraryVersion);
        Assert.IsFalse(project.HasDirectionCards);
        Assert.IsEmpty(project.PendingAttemptId);
        foreach (var values in new[] {
            """{"title":"Default","prompt":"Slow dolly"}""",
            """{"title":"Old plugin","prompt":"Slow dolly","newDirection":false}""" })
        {
            var created = Save(ScenarioNavigationCatalog.SongClip, values, folder.Path);
            Assert.IsTrue(store.Load(Text(created, "projectId")).NewDirection);
        }
    }

    [TestMethod]
    public void UltraDraftUsesTheSharedSwitchWithoutStartingGeneration()
    {
        using var folder = new ProjectFolder();
        var store = new SongClipStore(folder.Path);
        var options = Description(ScenarioNavigationCatalog.SongClip).GetProperty("dataSchema").GetProperty("properties");
        var values = options.GetProperty("deno").GetProperty("properties").GetProperty("ultraProfile").GetProperty("enum");
        CollectionAssert.AreEqual(SongClipUltra.Profiles, values.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()).ToArray());
        var first = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"Test","prompt":"Slow dolly","deno":{"ultraProfile":"RV91C","orientation":"portrait"}}""", folder.Path);
        var project = store.Load(Text(first, "projectId"));
        Assert.AreEqual(SongClipUltra.Create("RV91C", 2160, 3840), project.Settings.Deno);
        Assert.IsEmpty(project.PendingAttemptId);
        SongClipUltraSwitch.Leave(project);
        Assert.IsNull(project.Settings.Deno!.UltraProfile);
        Assert.AreEqual("Slow dolly", project.Settings.Prompt);
        var second = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"Test","prompt":"Street","deno":{"ultraProfile":"RG91","resolution":1080,"lipSync":"maximum"}}""", folder.Path);
        Assert.AreEqual(SongClipUltra.Create("RG91", 1920, 1080, SongClipLipSync.Maximum), store.Load(Text(second, "projectId")).Settings.Deno);
        Assert.ThrowsExactly<InvalidDataException>(() => Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"Test","prompt":"Tree","deno":{"ultraProfile":"SS12","turbo":true}}""", folder.Path));
    }

    [TestMethod]
    public void SongClipKeepsDefaultAndSavesPiH3AndDenoOptions()
    {
        using var folder = new ProjectFolder();
        var store = new SongClipStore(folder.Path);
        var old = Save(ScenarioNavigationCatalog.SongClip, """{"title":"Legacy","prompt":"Fade in"}""", folder.Path);
        var defaultProject = store.Load(Text(old, "projectId"));
        Assert.AreEqual(H3MusicRunner.ModelId, defaultProject.Model);
        Assert.AreEqual(SongClipDeno.Mode, defaultProject.Settings.Motion.Mode);
        var pi = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"Pi","prompt":"Fade in","variant":"pi-h3-dwd","piH3Steps":2}""", folder.Path);
        var piProject = store.Load(Text(pi, "projectId"));
        Assert.AreEqual(PiH3Components.ModelId, piProject.Model);
        Assert.AreEqual(2, piProject.Settings.Geek!.PiH3Steps);
        var deno = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"Deno","prompt":"Fade in","variant":"deno","deno":{"resolution":2160,"orientation":"portrait","accelerate":true}}""", folder.Path);
        var denoProject = store.Load(Text(deno, "projectId"));
        Assert.AreEqual(SongClipDeno.Mode, denoProject.Settings.Motion.Mode);
        Assert.AreEqual(new SongClipDenoSettings(2160, 3840) { Accelerate = true }, denoProject.Settings.Deno);
        Assert.IsTrue(denoProject.ExternalAgentProject);
        var turbo = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"Turbo","prompt":"Fade in","variant":"deno","deno":{"turbo":true}}""", folder.Path);
        Assert.AreEqual(new SongClipDenoSettings { Turbo = true }, store.Load(Text(turbo, "projectId")).Settings.Deno);
        var enhanced = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"4K","prompt":"Fade in","variant":"deno","deno":{"orientation":"portrait","primary":true,"kandinsky":true}}""", folder.Path);
        Assert.AreEqual(new SongClipDenoSettings(2160, 3840) { Quality = DenoQuality.Primary | DenoQuality.Kandinsky },
            store.Load(Text(enhanced, "projectId")).Settings.Deno);
    }

    [TestMethod]
    public void ExperimentalDenoOptionsRoundTripWithoutEnablingAcceleration()
    {
        var song = Description(ScenarioNavigationCatalog.SongClip).GetProperty("dataSchema").GetProperty("properties")
            .GetProperty("deno").GetProperty("properties");
        var shorts = Description(ScenarioNavigationCatalog.Shorts).GetProperty("dataSchema").GetProperty("properties");
        var video = Description(ScenarioNavigationCatalog.VideoGeneration).GetProperty("dataSchema").GetProperty("properties")
            .GetProperty("deno").GetProperty("properties");
        foreach (var name in new[] { "motion", "background", "denseFinish", "lightDetail" })
        {
            Assert.IsFalse(song.GetProperty(name).GetProperty("default").GetBoolean());
            Assert.IsFalse(shorts.GetProperty("deno" + char.ToUpperInvariant(name[0]) + name[1..]).GetProperty("default").GetBoolean());
            Assert.AreEqual(name != "lightDetail", video.TryGetProperty(name, out _));
        }
        using var folder = new ProjectFolder();
        var clip = Save(ScenarioNavigationCatalog.SongClip,
            """{"title":"SOL","prompt":"A singer","deno":{"orientation":"portrait","motion":true,"lightDetail":true,"denseFinish":true,"primary":true}}""", folder.Path);
        var settings = new SongClipStore(folder.Path).Load(Text(clip, "projectId")).Settings.Deno!;
        Assert.AreEqual(DenoQuality.Motion | DenoQuality.DenseFinish | DenoQuality.LightDetail | DenoQuality.Primary, settings.Quality);
        Assert.AreEqual((2160, 3840), (settings.Width, settings.Height));
        Assert.IsFalse(settings.UsesAcceleration);
        var fromSong = Save(ScenarioNavigationCatalog.Shorts,
            """{"title":"Song","prompt":"A singer","fromSong":true,"denoLightDetail":true,"denoMotion":true}""", folder.Path);
        var store = new ShortsProjects(folder.Path);
        Assert.AreEqual(DenoQuality.Motion | DenoQuality.LightDetail, store.Load(Text(fromSong, "projectId")).Workspace.DenoQuality);
        var description = Save(ScenarioNavigationCatalog.Shorts,
            """{"title":"Description","prompt":"A forest","variant":"deno","denoBackground":true,"denoDenseFinish":true}""", folder.Path);
        var draft = store.Load(Text(description, "projectId")).Workspace;
        Assert.AreEqual(DenoQuality.Background | DenoQuality.DenseFinish, draft.DenoQuality);
        Assert.IsFalse(draft.AccelerateDeno);
        var workspace = Save(ScenarioNavigationCatalog.VideoGeneration,
            """{"title":"Video","idea":"A forest","deno":{"background":true,"motion":true,"denseFinish":true,"kandinsky":true}}""", folder.Path);
        var project = VideoPreparationArchive.Load(Text(workspace, "path"), Path.Combine(folder.Path, "video"));
        var profile = VideoH3WorkspaceState.Get(project, VideoH3Catalog.ModelId)!.Settings;
        Assert.AreEqual(DenoQuality.Background | DenoQuality.Motion | DenoQuality.DenseFinish | DenoQuality.Kandinsky, profile.DenoQuality);
        Assert.AreEqual(2160, profile.DenoOutput);
        Assert.IsFalse(profile.DenoAccelerate);
    }

    [TestMethod]
    public void ShortsLegacyRequestsKeepProfilesAndComponentPlans()
    {
        using var folder = new ProjectFolder();
        var store = new ShortsProjects(folder.Path);
        foreach (var accelerated in new[] { false, true })
        {
            var result = Save(ScenarioNavigationCatalog.Shorts, JsonSerializer.Serialize(new
                { title = "Legacy", prompt = "A desk", variant = "deno", accelerate = accelerated }), folder.Path);
            var draft = store.Load(Text(result, "projectId")).Workspace;
            Assert.AreEqual(ShortsTiming.Legacy, draft.Timing);
            Assert.AreEqual(15, draft.Seconds);
            Assert.AreEqual(AgentProjects.ShortsOperations[accelerated ? "generate/deno-accelerated" : "generate/deno"],
                ShortsGenerationProfile.FromDraft(draft));
            Assert.IsFalse(draft.TurboDeno);
            Assert.IsTrue(ShortsRoulette.Quick(draft).TurboDeno);
        }
        var standard = Save(ScenarioNavigationCatalog.Shorts,
            """{"title":"Classic","prompt":"A desk","variant":"standard","seconds":11}""", folder.Path);
        var saved = store.Load(Text(standard, "projectId")).Workspace;
        Assert.IsFalse(saved.UseDeno);
        Assert.AreEqual(11, saved.Seconds);
    }

    [TestMethod]
    public void ShortsSaveTheSameProfileAsTheDesktop()
    {
        using var folder = new ProjectFolder();
        var store = new ShortsProjects(folder.Path);
        foreach (var fromSong in new[] { false, true })
        {
            var result = Save(ScenarioNavigationCatalog.Shorts, JsonSerializer.Serialize(new { title = "Draft", prompt = "A desk", fromSong }), folder.Path);
            var project = store.Load(Text(result, "projectId"));
            var expected = AgentProjects.ShortsOperations[fromSong ? "generate/from-song" : "generate"];
            Assert.AreEqual(expected, ShortsGenerationProfile.FromDraft(project.Workspace));
            Assert.AreEqual(fromSong ? ShortsTiming.Legacy : ShortsTiming.Automatic, project.Workspace.Timing);
            Assert.AreEqual(!fromSong, expected.Gemma);
            Assert.IsTrue(expected is { Deno: true, Accelerate: true, Turbo: true });
            Assert.AreEqual(DenoQuality.None, project.Workspace.DenoQuality);
            Assert.IsTrue(project.ExternalAgentProject);
        }
    }

    [TestMethod]
    public void WorkshopAndUpscaleSaveDenoInTheirNativeDocuments()
    {
        using var folder = new ProjectFolder();
        var video = Save(ScenarioNavigationCatalog.VideoGeneration,
            """{"title":"Draft","idea":"A desk","model":"minimax-h3-w4a8","deno":{"resolution":1080,"orientation":"portrait","accelerate":true}}""", folder.Path);
        var project = VideoPreparationArchive.Load(Text(video, "path"), Path.Combine(folder.Path, "opened"));
        Assert.AreEqual(VideoH3LiteCatalog.ModelId, VideoGeneratorPlan.Selected(project)!.Settings.ModelId);
        var settings = VideoH3WorkspaceState.Get(project, VideoH3LiteCatalog.ModelId)!.Settings;
        Assert.AreEqual("9:16", settings.Aspect);
        Assert.AreEqual(1080, settings.OutputHeight);
        Assert.AreEqual(1080, settings.DenoOutput);
        Assert.IsTrue(settings.DenoAccelerate);
        using var storage = UpscaleStore.UseTestRoot(folder.Path);
        var upscale = Save(ScenarioNavigationCatalog.VideoUpscale,
            """{"title":"Draft","width":2160,"height":3840,"preset":"deno"}""", folder.Path);
        var saved = UpscaleStore.Load<UpscaleProject>(Text(upscale, "path"));
        Assert.AreEqual(UpscaleMode.Deno, saved.Mode);
        Assert.AreEqual(UpscaleEngine.Deno, saved.Steps.Single().Engine);
        Assert.AreEqual((2160, 3840), (saved.Steps[0].Width, saved.Steps[0].Height));
        var enhanced = Save(ScenarioNavigationCatalog.VideoUpscale,
            """{"title":"Kandinsky","width":1920,"height":1080,"preset":"kandinsky"}""", folder.Path);
        var candidate = UpscaleStore.Load<UpscaleProject>(Text(enhanced, "path"));
        Assert.AreEqual(UpscaleEngine.Kandinsky, candidate.Steps.Single().Engine);
        var cards = UpscaleComponents.Cards(folder.Path, candidate);
        Assert.AreEqual(3, cards.Count);
        Assert.IsTrue(cards.Any(card => card.ModelArtifactId == KandinskyVsr.Id && card.Revision == KandinskyVsr.Revision));
        var sdk = cards.SelectMany(card => card.Files).Single(file => file.Purpose == "python-nuget");
        Assert.AreEqual("python.3.12.10.nupkg", sdk.RelativePath);
        Assert.IsTrue(sdk.IsRequired);
    }

    [TestMethod]
    [DataRow("song_clip", "\"variant\":\"pi-h3-dwd\",\"piH3Steps\":3")]
    [DataRow("song_clip", "\"variant\":\"pi-h3-dwd\",\"newDirection\":true")]
    [DataRow("song_clip", "\"characterDirections\":[{}]")]
    [DataRow("song_clip", "\"newDirection\":true,\"characterDirections\":[{}]")]
    [DataRow("song_clip", "\"variant\":\"deno\",\"deno\":{\"resolution\":720}")]
    [DataRow("song_clip", "\"variant\":\"montage\",\"deno\":{}")]
    [DataRow("shorts", "\"variant\":\"standard\",\"accelerate\":true")]
    [DataRow("shorts", "\"variant\":\"standard\",\"turbo\":true")]
    [DataRow("shorts", "\"fromSong\":true,\"accelerate\":false")]
    [DataRow("song_clip", "\"deno\":{\"lightDetail\":true,\"background\":true}")]
    [DataRow("shorts", "\"fromSong\":true,\"denoLightDetail\":true,\"denoBackground\":true")]
    [DataRow("shorts", "\"variant\":\"deno\",\"denoLightDetail\":true")]
    [DataRow("shorts", "\"variant\":\"standard\",\"denoMotion\":true")]
    public void UnsupportedCombinationsAreRejectedBeforeSaving(string scenario, string options)
    {
        using var folder = new ProjectFolder();
        Assert.ThrowsExactly<InvalidDataException>(() => Save(scenario, "{\"title\":\"Draft\",\"prompt\":\"A desk\"," + options + "}", folder.Path));
        Assert.IsFalse(Directory.EnumerateFileSystemEntries(folder.Path).Any());
    }

    [TestMethod]
    public void H3WorkspaceOffersAndSavesDenoTurbo()
    {
        var description = Description(ScenarioNavigationCatalog.VideoGeneration);
        Assert.IsTrue(description.GetProperty("modelOperations").EnumerateArray()
            .Any(op => op.ValueEquals(VideoH3Catalog.ModelId + "/deno-turbo")));
        var options = description.GetProperty("dataSchema").GetProperty("properties");
        Assert.AreEqual("boolean", options.GetProperty("deno").GetProperty("properties").GetProperty("turbo").GetProperty("type").GetString());
        using var folder = new ProjectFolder();
        var saved = Save(ScenarioNavigationCatalog.VideoGeneration,
            """{"title":"Draft","idea":"A desk","deno":{"turbo":true}}""", folder.Path);
        var project = VideoPreparationArchive.Load(Text(saved, "path"), Path.Combine(folder.Path, "opened"));
        var settings = VideoH3WorkspaceState.Get(project, VideoH3Catalog.ModelId)!.Settings;
        Assert.IsTrue(settings.DenoTurbo);
        Assert.IsFalse(settings.DenoAccelerate);
        var cards = VideoH3DenoProfile.FromSettings(settings)!.AdditionalCards(folder.Path, lite: false);
        Assert.IsTrue(cards.Any(card => card.ModelArtifactId == SongClipDenoComponents.SolTorchId));
        Assert.IsTrue(cards.Any(card => card.ModelArtifactId == SongClipDenoComponents.SolSageId));
        Assert.IsTrue(SongClipAutomaticPreparation.NeedsDownload(cards));
    }

    private static JsonElement Description(string scenario) => JsonSerializer.SerializeToElement(AgentProjects.Describe(scenario), AgentProtocol.Json);
    private static JsonElement Save(string scenario, string json, string path) =>
        JsonSerializer.SerializeToElement(AgentProjects.Create(scenario, Parse(json), path), AgentProtocol.Json);
    private static JsonElement Parse(string json) => JsonSerializer.Deserialize<JsonElement>(json);
    private static string Text(JsonElement json, string name) => json.GetProperty(name).GetString()!;

    private sealed class ProjectFolder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lopata-agent-options-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
