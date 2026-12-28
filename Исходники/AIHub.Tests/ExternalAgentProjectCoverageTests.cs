using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.AnimatedAssets;
using AIHub.Services.CharacterCards;
using AIHub.Services.CharacterKnowledge;
using AIHub.Services.ExternalAgents;
using AIHub.Services.GameSounds;
using AIHub.Services.ImageLayers;
using AIHub.Services.NeuroConstructor;
using AIHub.Services.OfficeEditor;
using AIHub.Services.OneC;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.SpeechAssets;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VectorEditor;
using AIHub.Services.VideoConverter;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoRepair;
using AIHub.Services.VideoUpscale;
using AIHub.Services.VisualScenario;
using SkiaSharp;
using static AIHub.Services.ScenarioNavigationCatalog;

namespace AIHub.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ExternalAgentProjectCoverageTests
{
    private const string Phrase = "Первый полёт";
    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32"><path d="M2 2 L20 20" stroke="red"/></svg>""";

    private static async Task<JsonElement> Call(string name, object args) =>
        JsonSerializer.SerializeToElement(await AgentTools.CallAsync(name, JsonSerializer.SerializeToElement(args)), AgentProtocol.Json);

    private static string Text(JsonElement json, string key) => json.GetProperty(key).GetString()!;

    [TestMethod]
    public async Task ProjectInstructionsMatchTheAdvertisedCatalogAndMechanics()
    {
        var catalog = await Call("project_scenarios", new { });
        var info = await Call("lopata_info", new { });
        var all = info.GetProperty("mechanics").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(CloudTags.Select(t => (t.Id, t.TargetId)).ToArray(),
            all.Select(m => (Text(m, "id"), Text(m, "scenario"))).ToArray());
        foreach (var project in catalog.EnumerateArray())
        {
            var scenario = Text(project, "scenario");
            var details = await Call("project_instructions", new { scenario });
            Assert.AreEqual(scenario, Text(details, "scenario"));
            Assert.AreEqual(Text(project, "openIn"), Text(details, "openIn"), scenario);
            Assert.AreEqual(Text(project, "fileExtension"), Text(details, "fileExtension"), scenario);
            Assert.IsFalse(string.IsNullOrWhiteSpace(Text(details, "instructions")), scenario);
            var fields = details.GetProperty("dataSchema").GetProperty("properties");
            var sample = Sample(scenario, "Проверка");
            foreach (var key in sample.Select(pair => pair.Key))
                Assert.IsTrue(fields.TryGetProperty(key, out _), $"{scenario}.{key}");
            var expected = all.Where(m => Text(m, "scenario") == scenario).Select(m => Text(m, "id")).ToArray();
            CollectionAssert.AreEquivalent(expected, project.GetProperty("mechanics").EnumerateArray().Select(m => m.GetString()).ToArray());
            CollectionAssert.AreEquivalent(expected, details.GetProperty("mechanics").EnumerateArray().Select(m => Text(m, "id")).ToArray());
        }
    }

    private static JsonObject Sample(string scenario, string title)
    {
        object draft = scenario switch
        {
            VideoGeneration => new { title, idea = Phrase, form = "imagery", englishIdea = "First flight" },
            Literary => new { title, premise = Phrase, genre = "Сказка", author = "Лиса" },
            Music => new { title, lyrics = Phrase, artist = "Сова", durationSeconds = 60 },
            SongClip => new { title, prompt = Phrase, lyrics = "Старт", timings = "[00:01.00]Старт", introEnabled = true, introAge18 = true, creditsEnabled = true, creditsSpeedPercent = 85, creditsArtists = "Дуэт" },
            Shorts => new { title, prompt = Phrase, seconds = 12 },
            VisualScenario => new { title, prompt = Phrase, imageModelId = VisualComponents.Realism, imageSize = "8192x2048" },
            CharacterCards => new { title, age = 28, beige = true },
            GameSounds => new { title, description = Phrase, loop = true },
            SoundWorkshop => new { title, effects = new[] { new { id = "pitch", value = 1.005 } } },
            ThrowingGames => new { title, imageModelId = VisualComponents.Realism, launcher = new { forceKgf = 30 }, musicVolumePercent = 35 },
            SpeechAssets => new { title, lines = new[] { Phrase, "Пуск" } },
            OneC => new { title, task = Phrase, code = "А = 1;" },
            CharacterKnowledge => new { title, entries = new[] { new { input = "Где?", output = Phrase } } },
            NeuroConstructor => new { title, composition = "trio", cycles = 2, attempts = 3 },
            OfficeEditor => new { title, text = Phrase },
            VectorEditor => new { title, svg = Svg },
            ImageLayers => new { title, imageBase64 = SampleImage() },
            AnimatedAssets => new { title, description = Phrase, reactions = new[] { new { name = "Пуск", description = Phrase, seconds = 3 } } },
            VideoEditor => new { title, narration = new[] { new { text = Phrase, start = 1, end = 3 } } },
            VideoRepair => new { title, prompt = Phrase, method = "detail", lite = true, controlNet = true, expression = true, seed = 891 },
            VideoUpscale => new { title, width = 1280, height = 720 },
            VideoConverter => new { title, options = new { codec = "Avc", container = "Mkv", reduction = 25 } },
            _ => throw new AssertFailedException($"Add a round-trip case for the new scenario {scenario}.")
        };
        return JsonSerializer.SerializeToNode(draft)!.AsObject();
    }

    private static byte[] SampleImage()
    {
        using var bitmap = new SKBitmap(4, 3);
        bitmap.Erase(SKColors.SkyBlue);
        using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return image.ToArray();
    }

    [TestMethod]
    [DataRow(VideoUpscale, """{"width":1281,"height":720}""", "width")]
    [DataRow(VideoRepair, """{"prompt":" "}""", "prompt")]
    [DataRow(VideoRepair, """{"prompt":"Test","seed":-1}""", "seed")]
    [DataRow(VideoRepair, """{"prompt":"Test","method":"auto"}""", "method")]
    [DataRow(VideoRepair, """{"prompt":"Test","expression":true}""", "expression")]
    [DataRow(VideoUpscale, """{"width":4096,"height":2160,"preset":"deno"}""", "Deno")]
    [DataRow(VideoEditor, """{"narration":[{"text":"Start","start":4,"end":2}]}""", "narration.end")]
    [DataRow(CharacterKnowledge, """{"entries":[{"input":"A","output":"B","type":"unknown"}]}""", "entries.type")]
    [DataRow(NeuroConstructor, """{"cycles":0}""", "cycles")]
    [DataRow(AnimatedAssets, """{"description":"Light","reactions":[{"name":"On","description":"Switch","seconds":31}]}""", "seconds")]
    public void InvalidProjectSettingsExplainTheCauseBeforeSaving(string scenario, string json, string expected)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var upscale = UpscaleStore.UseTestRoot(files.File("upscale"));
        var data = JsonNode.Parse(json)!.AsObject();
        data["title"] = Phrase;
        var failure = Assert.Throws<InvalidDataException>(() =>
            AgentProjects.Create(scenario, JsonSerializer.SerializeToElement(data), files.Root));
        StringAssert.Contains(failure.Message, expected);
        Assert.IsFalse(Directory.EnumerateFiles(files.Root, "*", SearchOption.AllDirectories).Any());
    }

    [TestMethod]
    public void VideoRepairCreatesOnlyADraftAndPreservesItAcrossReopen()
    {
        CollectionAssert.AreEquivalent(
            new[] { "minimax-h3", "minimax-h3-w4a8", "minimax-h3/controlnet", "minimax-h3-w4a8/controlnet",
                "minimax-h3/expression", "minimax-h3-w4a8/expression",
                "minimax-h3/controlnet/expression", "minimax-h3-w4a8/controlnet/expression" },
            AgentModelPlan.Operations[VideoRepair]);
        using var files = new VideoPreparationTests.TestFiles();
        var data = Sample(VideoRepair, Phrase);
        data["source"] = "untouched.mp4";
        Assert.Throws<JsonException>(() => AgentProjects.Create(VideoRepair, JsonSerializer.SerializeToElement(data), files.Root));
        Assert.IsEmpty(Directory.GetFiles(files.Root));
        data.Remove("source");
        var result = JsonSerializer.SerializeToElement(AgentProjects.Create(VideoRepair, JsonSerializer.SerializeToElement(data), files.Root));
        Assert.AreEqual("external_agent", Text(result, "origin"));
        var file = Text(result, "path");
        Assert.EndsWith(VrpStore.Extension, file);
        CheckRepairDraft(file, Phrase);
        using (var store = VrpStore.Open(file)) store.Save();
        CheckRepairDraft(file, Phrase);
        Assert.HasCount(1, Directory.GetFiles(files.Root));
    }

    private static void CheckRepairDraft(string file, string title)
    {
        using var store = VrpStore.Open(file);
        var project = store.Project;
        var layer = project.Layers.Single();
        var edit = layer.Edit;
        Assert.IsTrue(project.ExternalAgentProject);
        Assert.AreEqual((title, "", layer.Id), (project.Title, project.SourceId, project.SelectedLayerId));
        Assert.AreEqual((Phrase, "detail", true, true, 891), (edit.Prompt, edit.Method, edit.Lite, edit.ControlNet, edit.Seed));
        Assert.IsTrue(edit.Expression);
        Assert.AreEqual((0, 1, ""), (edit.StartFrame, edit.EndFrame, edit.SampleId));
        Assert.IsNull(project.Job);
        Assert.IsEmpty(layer.Variants);
    }

    [TestMethod]
    [DataRow(VisualComponents.Realism, "1808x1808")]
    [DataRow(VisualComponents.Base, "8192x2048")]
    public void VisualArtistRejectsSizesOutsideItsPresets(string imageModelId, string imageSize)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var data = JsonSerializer.SerializeToElement(new { title = Phrase, prompt = Phrase, imageModelId, imageSize });
        Assert.Throws<InvalidDataException>(() => AgentProjects.Create(VisualScenario, data, files.Root));
    }

    [TestMethod]
    public void ConverterReopensKnownLegacyNumbersAndRejectsUnknownOnes()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var invalid = JsonSerializer.SerializeToElement(new { title = Phrase, options = new { codec = 999 } });
        Assert.Throws<InvalidDataException>(() => AgentProjects.Create(VideoConverter, invalid, files.Root));
        Assert.IsFalse(Directory.EnumerateFiles(files.Root, "*", SearchOption.AllDirectories).Any());
        var data = JsonSerializer.SerializeToElement(new { title = Phrase, options = new { codec = 2, container = 1, executor = 1, mode = 1 } });
        var result = JsonSerializer.SerializeToElement(AgentProjects.Create(VideoConverter, data, files.Root));
        using var input = File.OpenRead(Text(result, "path"));
        var options = JsonSerializer.Deserialize<ConversionDraft>(input, BackgroundOperationStore.Options)!.Options;
        options.Validate();
        Assert.AreEqual((ConversionCodec.Avc, ConversionContainer.Mkv, ConversionExecutor.Cpu, ConversionMode.Size),
            (options.Codec, options.Container, options.Executor, options.Mode));
    }

    [TestMethod]
    public async Task SongShortsCanBePreparedWithoutAFictitiousPrompt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var details = await Call("project_instructions", new { scenario = Shorts });
        var schema = details.GetProperty("dataSchema");
        Assert.AreEqual("prompt", schema.GetProperty("else").GetProperty("required")[0].GetString());
        var fields = schema.GetProperty("properties");
        Assert.AreEqual(ShortsJob.MaximumSeconds, fields.GetProperty("seconds").GetProperty("maximum").GetInt32());
        Assert.IsFalse(fields.GetProperty("fadeEnding").GetProperty("default").GetBoolean());
        var song = JsonSerializer.SerializeToElement(new { title = Phrase, fromSong = true, fadeEnding = true });
        var saved = AgentProjects.Create(Shorts, song, files.Root);
        var draft = new ShortsProjects(files.Root).Load(Text(JsonSerializer.SerializeToElement(saved), "projectId")).Workspace;
        Assert.IsTrue(draft.FromSong && draft.FadeEnding && draft.UseDeno);
        var auto = AgentProjects.Create(Shorts, JsonSerializer.SerializeToElement(new { title = Phrase, prompt = Phrase }), files.Root);
        var promptDraft = new ShortsProjects(files.Root).Load(Text(JsonSerializer.SerializeToElement(auto), "projectId")).Workspace;
        Assert.AreEqual(ShortsTiming.Automatic, promptDraft.Timing);
        Assert.AreEqual("", draft.Prompt);
        var empty = JsonSerializer.SerializeToElement(new { title = Phrase });
        Assert.Throws<InvalidDataException>(() => AgentProjects.Create(Shorts, empty, files.Root));
    }

    [TestMethod]
    [DataRow(12)]
    [DataRow(75)]
    [DataRow(179)]
    public Task ShortsShowExactlyTheDurationSavedByTheAgent(int seconds) => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var saved = AgentProjects.Create(Shorts, JsonSerializer.SerializeToElement(new { title = Phrase, prompt = Phrase, seconds }), files.Root);
        var projects = new ShortsProjects(files.Root);
        var draft = projects.Load(Text(JsonSerializer.SerializeToElement(saved), "projectId")).Workspace;
        var control = new ShortsControl(key => key, draft, projects);
        var duration = ScenarioNavigationTests.LogicalDescendants(control).OfType<ComboBox>()
            .Single(item => AutomationProperties.GetAutomationId(item) == "Shorts.Duration");
        Assert.AreEqual(seconds, ((ComboBoxItem)duration.SelectedItem).Tag);
        Assert.AreEqual(ShortsTiming.Fixed, draft.Timing);
        CollectionAssert.AreEqual(ShortsJob.DurationPresets.Prepend(0).Append(seconds).Distinct().Order().ToArray(),
            duration.Items.OfType<ComboBoxItem>().Select(item => (int)item.Tag).ToArray());
    });

#if UPDATE_STAND
    // Some native readers and libraries use AppDataPaths, regardless of the output folder.
    // Build these cases only when that root is redirected at compile time.
    public static IEnumerable<object[]> Scenarios() => AgentProjects.NavigationEntries().Select(node => new object[] { node.Id });

    [TestMethod]
    [DynamicData(nameof(Scenarios))]
    public async Task EachProjectRejectsInvalidInputAndReopensInItsNativeStore(string scenario)
    {
        _ = AgentProjectTestStand.Open();
        var catalog = await Call("project_scenarios", new { });
        var entry = catalog.EnumerateArray().Single(item => Text(item, "scenario") == scenario);
        var details = await Call("project_instructions", new { scenario });
        var title = $"Проба {Guid.NewGuid():N}";
        var data = Sample(scenario, title);
        var invalid = data.DeepClone().AsObject();
        invalid["unrecognizedField"] = true;
        var unknown = await Assert.ThrowsAsync<JsonException>(() => Call("project_create", new { scenario, data = invalid }));
        StringAssert.Contains(unknown.Message, "unrecognizedField");
        invalid.Remove("unrecognizedField");
        invalid["title"] = 123;
        var wrongType = await Assert.ThrowsAsync<JsonException>(() => Call("project_create", new { scenario, data = invalid }));
        StringAssert.Contains(wrongType.Message, "title");

        var created = await Call("project_create", new { scenario, data });
        Assert.AreEqual(scenario, Text(created, "scenario"));
        Assert.AreEqual(title, Text(created, "title"));
        Assert.AreEqual("external_agent", Text(created, "origin"));
        Assert.AreEqual(Text(entry, "openIn"), Text(created, "openIn"));
        Assert.AreEqual(Text(details, "openIn"), Text(created, "openIn"));
        if (created.TryGetProperty("path", out var path))
        {
            var file = Path.GetFullPath(path.GetString()!);
            Assert.StartsWith(AppDataPaths.BaseDirectory + Path.DirectorySeparatorChar, file);
            Assert.EndsWith(Text(entry, "fileExtension"), file);
            await ReopenFile(scenario, file, title);
        }
        else
        {
            ReopenLibrary(scenario, Text(created, "projectId"), title);
        }
    }

    private static void ReopenLibrary(string scenario, string id, string title)
    {
        Assert.IsFalse(string.IsNullOrWhiteSpace(id));
        switch (scenario)
        {
            case Literary:
                var location = LiteraryProjectStore.Default().Load().Projects.Single(p => p.Id == id);
                var book = LiteraryProjectStore.ReadProject(location.ProjectPath);
                Assert.AreEqual((title, Phrase, "Сказка", "Лиса"), (book.WorkTitle, book.Premise, book.CustomGenres, book.Author));
                break;
            case Music:
                var song = MusicProjects.Default.Load(id).Saved;
                Assert.AreEqual((Phrase, "Сова", (int?)60), (song.Lyrics, song.Artist, song.DurationSeconds));
                break;
            case SongClip:
                var clip = new SongClipStore().Load(id);
                Assert.AreEqual((Phrase, "Старт", "[00:01.00]Старт", true), (clip.Settings.Prompt, clip.Lyrics, clip.Timings, clip.IntroEnabled));
                Assert.IsTrue(clip.IntroAge18 && clip.Credits?.Enabled == true);
                Assert.AreEqual(85, clip.Credits!.SpeedPercent);
                Assert.AreEqual("Дуэт", clip.Credits.Artists);
                break;
            case Shorts:
                var shortClip = ShortsProjects.Default.Load(id).Workspace;
                Assert.AreEqual((Phrase, 12), (shortClip.Prompt, shortClip.Seconds));
                break;
            case VisualScenario:
                var visual = VisualProjects.Default.Load(id);
                Assert.AreEqual(VisualComponents.Realism, visual.Artist);
                Assert.AreEqual(("4:1", 8192), (visual.Aspect, visual.Size));
                Assert.AreEqual((Phrase, Phrase), (visual.PromptDraft, visual.ManualLines.Single()));
                break;
            case CharacterCards:
                var draft = CardDrafts.List().Single(item => item.Id == id);
                Assert.AreEqual((title, 28, true, true), (draft.Name, draft.Age, draft.Beige, draft.ExternalAgentProject));
                break;
            case GameSounds:
                var sound = GameSoundProjects.Default.Load(id);
                Assert.AreEqual((Phrase, true), (sound.Draft, sound.Loop));
                break;
            case SoundWorkshop:
                var preset = SoundWorkshopStore.List<SoundPreset>(out var errors).Single(p => p.Name == title);
                Assert.AreEqual(0, errors);
                var pitch = preset.Effects.Single();
                Assert.AreEqual(("pitch", 1.005), (pitch.Id, pitch.Value));
                break;
            case ThrowingGames:
                var game = new ThrowingGameProjects().Load(id);
                Assert.AreEqual(VisualComponents.Realism, game.ImageModelId);
                Assert.AreEqual(30d, ThrowingGameProjects.ReadLauncher(game).ForceKgf);
                Assert.AreEqual(35, ThrowingGameProjects.ReadMusic(game).Volume);
                break;
            case SpeechAssets:
                var lines = new SpeechAssetStore().Load(id).Rows;
                CollectionAssert.AreEqual(new[] { Phrase, "Пуск" }, lines.Select(line => line.Text).ToArray());
                break;
            case OneC:
                var project = new OneCProjectStore().Load(id);
                Assert.AreEqual(Phrase, project.Task.Prompt);
                Assert.AreEqual(project.OpenFileIds.Single(), project.ActiveFileId);
                break;
            case CharacterKnowledge:
                var fact = new KnowledgeStore().Load(Guid.Parse(id)).Knowledge.Entries.Single();
                Assert.AreEqual(("Где?", Phrase), (fact.Input, fact.Output));
                break;
            case NeuroConstructor:
                var network = NeuroService.OpenProject(id);
                Assert.AreEqual(("trio", 2, 3), (network.Composition, network.Cycles, network.Attempts));
                break;
            default:
                Assert.Fail($"Missing library reader for {scenario}.");
                break;
        }
    }

    private static async Task ReopenFile(string scenario, string file, string title)
    {
        switch (scenario)
        {
            case VideoGeneration:
                var video = VideoPreparationArchive.Load(file, Path.Combine(AppDataPaths.BaseDirectory, "Разбор"));
                Assert.AreEqual((Phrase, "First flight", "imagery"), (video.IdeaText, video.EnglishText, video.Form));
                break;
            case OfficeEditor:
                var manifest = OfficeTextPackage.Inspect(file);
                using (var zip = ZipFile.OpenRead(file))
                using (var payload = zip.GetEntry(OfficeSheets.Payload(manifest.Sheets.Single(s => s.Kind == OfficeSheetKind.Text)))!.Open())
                using (var docx = new ZipArchive(payload))
                using (var reader = new StreamReader(docx.GetEntry("word/document.xml")!.Open()))
                    StringAssert.Contains(await reader.ReadToEndAsync(), Phrase);
                break;
            case VectorEditor:
                Assert.AreEqual(Svg, VectorProjectArchive.Load(file).Sheets.Single().Svg);
                break;
            case ImageLayers:
                CollectionAssert.AreEqual(SampleImage(), LayerProjectArchive.Open(file).Source.Original);
                break;
            case AnimatedAssets:
                var animation = await AnimationProjectStore.LoadAsync(file);
                var card = animation.Cards.Single();
                Assert.AreEqual((Phrase, "Пуск", 3d), (animation.ReferenceDescription, card.Name, card.Duration));
                break;
            case VideoEditor:
                var line = VideoProjectArchive.Load(file).Narration.Single();
                Assert.AreEqual((Phrase, 1d, 3d), (line.Text, line.Start, line.End));
                break;
            case VideoRepair:
                CheckRepairDraft(file, title);
                break;
            case VideoUpscale:
                var scale = UpscaleStore.Load<UpscaleProject>(file);
                var step = scale.Steps.Single();
                Assert.AreEqual((title, 1280, 720), (scale.Name, step.Width, step.Height));
                break;
            case VideoConverter:
                using (var input = File.OpenRead(file))
                {
                    var draft = JsonSerializer.Deserialize<ConversionDraft>(input, BackgroundOperationStore.Options)!;
                    draft.Options.Validate();
                    Assert.AreEqual((ConversionCodec.Avc, ConversionContainer.Mkv, 25),
                        (draft.Options.Codec, draft.Options.Container, draft.Options.Reduction));
                    Assert.IsNull(draft.JobId);
                }
                break;
            default:
                Assert.Fail($"Missing file reader for {scenario}.");
                break;
        }
    }
#endif
}

#if UPDATE_STAND
internal static class AgentProjectTestStand
{
    internal static AIHub.Models.StorageSettings Open()
    {
        var root = Path.GetFullPath(Environment.GetEnvironmentVariable("LOPATA_UPDATE_STAND_ROOT")!);
        Assert.AreEqual(root, AppDataPaths.BaseDirectory);
        Assert.AreNotEqual(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI_HUB"),
            root, true);
        var output = Directory.CreateDirectory(Path.Combine(root, "Выходные файлы")).FullName;
        var models = Directory.CreateDirectory(Path.Combine(root, "Модели")).FullName;
        var storage = new StorageSettingsStore();
        if (!File.Exists(AppDataPaths.StorageSettingsPath))
            storage.Save(new()
            {
                Results = new() { Locations = [new() { Path = output }] },
                Models = new() { Locations = [new() { Path = models }] }
            });
        var saved = storage.Read();
        Assert.AreEqual(output, saved.Results.Locations.Single().Path, "Use a fresh standalone test profile.");
        Assert.AreEqual(models, saved.Models.Locations.Single().Path, "Use a fresh standalone test profile.");
        return saved;
    }
}
#endif
