using System.IO;
using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using AIHub.Services.ThrowingGames;
using Lopata.Updates;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private const string ExternalOrigin = "external_agent";
    private sealed record Scenario(string Id, string Title, string OpenIn);

    private sealed record ProjectType(string Id, string[] OpenActions, string Instructions, Type Input, string? FileExtension = null)
    {
        public Scenario Locate(LocalizationService language)
        {
            var node = ScenarioNavigationCatalog.Get(Id);
            var title = language.T(node.TitleKey);
            var path = new Stack<string>();
            path.Push(title);
            while (node.ParentId is { } parent)
            {
                node = ScenarioNavigationCatalog.Get(parent);
                path.Push(language.T(node.TitleKey));
            }
            return new(Id, title, string.Join(" › ", path.Concat(OpenActions.Select(language.T))));
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { DescribePartPrimitiveDraft } },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
        AllowDuplicateProperties = false,
        Converters =
        {
            new JsonStringEnumConverter<ThrowingGamePartShape>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<ThrowingGameMusicEra>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<ThrowingGameEffect>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
        }
    };

    private static readonly ProjectType[] Scenarios = [
        new(ScenarioNavigationCatalog.VideoGeneration, ["VideoPrep.Open"],
            "Provide an idea and a title. Form is story or imagery. Scenes, shots, development, translations and reference prompts may be supplied as drafts. Optional characters copy the selected character images and descriptions into the project archive.", typeof(VideoDraft), ".lopataAIVid"),
        new(ScenarioNavigationCatalog.Literary, ["Literary.Select"], "Provide a premise and genre. The title becomes the work title and project folder name (up to 100 valid filename characters).", typeof(LiteraryDraft)),
        new(ScenarioNavigationCatalog.Music, ["Music.Projects.Title"], "Prepare lyrics, artist and comments. Let the model choose the duration or request a number of seconds supported by the selected variation and engine. Optional characterIds copy the performers selected by the user from the local character library. " +
            $"For ACE Music V1 Flash select {MusicFlashCatalog.Variation}. Its optional flash settings control tempo (bpm), score generation (generateScore), listening during generation (preview) and instrumental mode (instrumental, with empty lyrics). For Flash + FTW select {MusicHybridCatalog.Variation} and use hybrid.planFtw, performanceFtw and soundFtw to select each stage independently.", typeof(MusicDraft)),
        new(ScenarioNavigationCatalog.SongClip, ["SongClip.Projects"], "Prepare the lyrics, timings and visual prompt. The user can attach audio before generating. Optional characters copy the main image and any selected additional images from a user-selected character.", typeof(SongDraft)),
        new(ScenarioNavigationCatalog.Shorts, ["Shorts.Projects.Manage"], "Prepare a Shorts Roulette project. For a vertical meme, describe the action, quote spoken words and put visible lettering in parentheses. Omit seconds for automatic timing with Gemma. Or set fromSong to true and select the song later in LOPATA. Each new take uses six dice and Deno RTX Turbo. Omit variant, accelerate, turbo and deno options for new drafts. These fields preserve older project settings for compatibility. In song mode a prompt is not used. Optional characters copy the main image and selected additional images from the local character library.", typeof(ShortDraft)),
        new(ScenarioNavigationCatalog.VisualScenario, ["Visual.Projects"], "Provide the final image prompt for review before drawing. Set imageModelId to choose the artist. Optional characters add the selected reference images and descriptions. For Realism Engine use at most two reference images and optionally select a listed imageSize. Omit imageSize for other artists.", typeof(VisualDraft)),
        new(ScenarioNavigationCatalog.CharacterCards, ["Cards.Library"],
            "Save a local draft in the 2D character library. Use title for the character's full name, age in years, optional gender (female or male) and optional beige for the beige outfit. The outfit is always enabled below age 18. The user adds images and starts creation in LOPATA. This command accepts no files, runs no models and creates no images.",
            typeof(CharacterCardDraft)),
        new(ScenarioNavigationCatalog.GameSounds, ["GameSounds.Projects"], "Describe a sound effect and whether it loops.", typeof(SoundDraft)),
        new(ScenarioNavigationCatalog.SoundWorkshop, ["SoundWorkshop.Voices"],
            "Create a new named effect preset in My Voices. Use a unique title and list effects in playback order, once per id. " +
            "Values are percentages except pitch (semitones) and gain (dB). Use up to three decimals for value, speed and bpm. Speed applies to tune and vibrato. Key applies to tune and harmony. " +
            "The user opens a recording and applies the preset in Sound Workshop. This command accepts no files and performs no generation, processing or export.",
            typeof(WorkshopPresetDraft)),
        new(ScenarioNavigationCatalog.ThrowingGames, ["ThrowingGames.Start.ContinueProject"],
            "Prepare a throwing-game project with optional projectile, top-view thrower, round target and assembled parts. Set imageModelId for world artwork and textures. Target diameter uses shovel lengths, center softness is a percentage, and points are per hit. Supply up to 64 parts with 1–64 primitives each. Part mass is in kilograms. Primitive dimensions and offsets within the part are in metres and rotation is in degrees. Part and primitive softness use percentages. A null primitive softness inherits the part's softness. Place and decorate the target in LOPATA. Set the optional music volume to 0–100 percent and choose a music era. Add or generate tracks in LOPATA. Sound effects use defaults unless a procedural recipe is supplied. Optional effects flyby, aimLock and domino can be disabled. Import sound files in LOPATA.", typeof(ThrowingGameDraft), ".LOPATAGUN"),
        new(ScenarioNavigationCatalog.SpeechAssets, ["SpeechAssets.Projects"], "Provide one utterance per line. Takes are generated on user request.", typeof(SpeechDraft)),
        new(ScenarioNavigationCatalog.OneC, ["OneC.Projects", "OneC.OpenProject"], "Provide a task description. Optional source code is a reference material.", typeof(OneCDraft)),
        new(ScenarioNavigationCatalog.CharacterKnowledge, ["CharacterKnowledge.Base"], "Each entry needs an input and an output. Type is chat_example, thought, character_trait, knowledge_or_memory or habit.", typeof(KnowledgeDraft)),
        new(ScenarioNavigationCatalog.NeuroConstructor, ["Neuro.ProMode", "Neuro.OpenProject"], "Choose pair or trio, cycles and attempts. Open the project in Pro mode to inspect the configuration.", typeof(NeuroDraft)),
        new(ScenarioNavigationCatalog.OfficeEditor, ["OfficeEditor.Open"], "Provide plain document text. Paragraphs and tabs are preserved in an editable workbook.", typeof(OfficeDraft), ".LOPATAdoxAI"),
        new(ScenarioNavigationCatalog.VectorEditor, ["Vector.Editor.Open"], "Provide a static, self-contained SVG using the editor's supported elements.", typeof(VectorDraft), ".lopataSVG"),
        new(ScenarioNavigationCatalog.ImageLayers, ["ImageLayers.Open"], "Provide an encoded source image (PNG, JPEG or WebP) in imageBase64.", typeof(LayersDraft), ".lopataIMGp"),
        new(ScenarioNavigationCatalog.AnimatedAssets, ["Animation.Projects", "Animation.OpenProject"], "Describe the reference image and each requested reaction. Supply referenceBase64 for a custom image, or characterId for the main image of a character selected by the user.", typeof(AnimationDraft), ".lopatazipP"),
        new(ScenarioNavigationCatalog.VideoEditor, ["VideoEditor.OpenProject"],
            "Provide timed narration segments on the timeline, with start and end in seconds. Optional particleEffect saves an Effekseer prompt and time. Optional glTransition saves a preset (Fade, FlashFade, WaterDrop or MotionSmooth), a cut time in seconds and a duration between 0.2 and 3 seconds. Use MotionSmooth for a short motion-based transition between similar shots. Optional wanAlpha saves a prompt, timeline position and generation settings for an RGBA overlay. Duration is 0.5–4 seconds and dimensions are multiples of 16 from 256 to 1024. Render drafts in AI Effects in LOPATA.", typeof(EditorDraft), ".lopataVideo"),
        new(ScenarioNavigationCatalog.VideoRepair, ["VideoRepair.OpenProject"],
            "Prepare an edit prompt and settings for one video layer. The user imports the video, selects the interval and draws the mask in LOPATA. No files are read or generated by the model when preparing a project.",
            typeof(RepairDraft), VideoRepair.VrpStore.Extension),
        new(ScenarioNavigationCatalog.VideoUpscale, ["VideoUpscale.OpenProject"], "Prepare a scaling pipeline for a source the user selects later. Dimensions must be even and between 128 and 16384.", typeof(UpscaleDraft), ".lopataUpscale"),
        new(ScenarioNavigationCatalog.VideoConverter, ["VideoConverter.Advanced", "VideoConverter.OpenSettings"],
            "Prepare a local conversion queue. Defaults are MP4 + AV1, Auto processor, 10% target reduction and original resolution. Provide paths only for videos the user selected. Processing starts in LOPATA after review. The prepared queue cannot request deletion of originals.",
            typeof(ConverterDraft), ".lopata-converter.json"),
    ];

    public static object List(LocalizationService? language = null)
    {
        language ??= LocalizationService.ForCurrentInterface();
        return Scenarios.Select(type =>
        {
            var location = type.Locate(language);
            return new { scenario = location.Id, title = location.Title, openIn = location.OpenIn, fileExtension = type.FileExtension,
                mechanics = ScenarioMechanics(location.Id).Select(tag => tag.Id) };
        }).ToArray();
    }

    internal static IEnumerable<ScenarioNavigationNode> NavigationEntries() =>
        Scenarios.Select(s => ScenarioNavigationCatalog.Get(s.Id));

    public static object Describe(string scenario)
    {
        var type = Find(scenario);
        var language = LocalizationService.ForCurrentInterface();
        var location = type.Locate(language);
        return new { scenario = location.Id, title = location.Title, openIn = location.OpenIn, fileExtension = type.FileExtension,
            instructions = type.Instructions, dataSchema = Schema(type),
            modelOperations = AgentModelPlan.Operations.GetValueOrDefault(scenario, []),
            mechanics = ScenarioMechanics(scenario).Select(tag => new { tag.Id, title = language.T(tag.TitleKey), description = language.T(tag.DescriptionKey) }) };
    }

    internal static object Contracts(string musicStudioRevision) => Scenarios.Select(type => new { type.Id, type.Instructions, schema = Schema(type, musicStudioRevision) });

    private static IEnumerable<ScenarioNavigationTag> ScenarioMechanics(string scenario) =>
        ScenarioNavigationCatalog.CloudTags.Where(tag => tag.TargetId == scenario);

    private static JsonNode Schema(ProjectType type, string? musicStudioRevision = null)
    {
        var schema = Json.GetJsonSchemaAsNode(type.Input, new() { TreatNullObliviousAsNonNullable = true });
        DescribeDraftConstraints(type.Id, schema);
        if (type.Id == ScenarioNavigationCatalog.Music)
            DescribeMusicDuration(schema, musicStudioRevision ?? MusicStudioRevisionForAgent());
        else if (type.Id == ScenarioNavigationCatalog.SoundWorkshop)
            DescribeWorkshopPreset(schema);
        else
            DescribeVideoOptions(type.Id, schema);
        return schema;
    }

    public static object Create(string scenario, JsonElement data, string? projectDirectory = null)
    {
        var type = Find(scenario);
        var draft = (Draft?)data.Deserialize(type.Input, Json) ?? throw new InvalidDataException("data must be an object.");
        if (string.IsNullOrWhiteSpace(draft.Title) || draft.Title.Length > 200 || draft.Title.Any(char.IsControl))
            throw new InvalidDataException("title must contain 1 to 200 printable characters.");
        draft.DestinationDirectory = projectDirectory;
        return draft.Create(type.Locate(LocalizationService.ForCurrentInterface()));
    }

    private static ProjectType Find(string id) => Scenarios.FirstOrDefault(s => s.Id == id)
        ?? throw new InvalidDataException("Unknown scenario. Use the scenario list to select an available project type.");

    private abstract class Draft
    {
        public required string Title { get; init; }
        internal string? DestinationDirectory { get; set; }
        internal abstract object Create(Scenario scenario);
        protected object SaveFile(Scenario scenario, string extension, Action<string> save)
        {
            var directory = FileProjectDirectory();
            var stem = string.Concat(Title.Take(64).Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            var file = Path.Combine(directory, $"Project-{stem}-{Guid.NewGuid():N}{extension}");
            SafeUpdatePath.RejectLinks(file);
            save(file);
            CollectionExportJournal.Record(file, scenario.Id);
            return new { scenario = scenario.Id, title = Title, origin = ExternalOrigin, path = file, openIn = scenario.OpenIn };
        }
        protected object InLibrary(Scenario scenario, string projectId) =>
            new { scenario = scenario.Id, title = Title, origin = ExternalOrigin, projectId, openIn = scenario.OpenIn };
        protected string FileProjectDirectory()
        {
            if (DestinationDirectory is not null) return DestinationDirectory;
            var settings = new StorageSettingsStore().LoadOrCreate();
            var location = settings.Results.Locations.Select(x => x.Path).FirstOrDefault(Path.IsPathFullyQualified)
                ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(location)) throw new IOException("Configure a results folder in LOPATA.");
            var directory = Path.Combine(location, "LOPATA", "Projects");
            SafeUpdatePath.RejectLinks(directory);
            Directory.CreateDirectory(directory);
            return directory;
        }
        protected static void RequireText(string? value, string field)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException($"{field} must contain text.");
        }
    }
}
