using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services.CharacterKnowledge;
using AIHub.Services.Characters;
using AIHub.Services.GameSounds;
using AIHub.Services.NeuroConstructor;
using AIHub.Services.OneC;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.SpeechAssets;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private sealed class LiteraryDraft : Draft
    {
        public required string Premise { get; init; }
        public required string Genre { get; init; }
        public string Author { get; init; } = "";
        public string Language { get; init; } = "ru";
        internal override object Create(Scenario scenario)
        {
            RequireText(Premise, "premise");
            RequireText(Genre, "genre");
            if (!LiteraryProjectStore.IsValidProjectName(Title)) throw new InvalidDataException("title is not a valid literary project folder name.");
            var project = new LiteraryProject { ExternalAgentProject = true, WorkTitle = Title, ProjectName = Title, Premise = Premise,
                CustomGenres = Genre, Author = Author, LanguageCode = Language, CreationBrief = Premise };
            var created = LiteraryProjectStore.Default().Create(FileProjectDirectory(), project, []);
            return InLibrary(scenario, created.Id);
        }
    }

    private static readonly string[] MusicProjectVariations = MusicModelSelectionCatalog.ForNewProjects.SelectMany(model => model.Variants)
        .Where(variation => variation.Connected).Select(variation => MusicModelVariants.Normalize(variation.Id))
        .Concat(MusicFtwCatalog.Variations).ToArray();

    internal static string MusicStudioRevisionForAgent()
    {
        // A standalone agent has its own process selection. Read the saved preference shared with the desktop.
        var path = Path.Combine(AppDataPaths.BaseDirectory, "engine-sets.json");
        try
        {
            SafeUpdatePath.RejectLinks(path);
            if (!File.Exists(path)) return MusicStudioRuntime.SelectedProfile.Revision;
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length <= 64 * 1024 &&
                JsonSerializer.Deserialize<EngineSetState>(stream, EngineSetCatalog.JsonOptions)?.ActiveId is { } id)
                return MusicStudioRuntime.ProfileForSet(id).Revision;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            // A damaged or unavailable preference must not advertise the longer Studio contract.
        }
        return MusicStudioRuntime.Legacy.Revision;
    }

    private static void DescribeMusicDuration(JsonNode schema, string studioRevision)
    {
        var properties = schema["properties"]!;
        var variation = properties["variation"]!;
        var studioId = MusicStudioRuntime.Variation;
        variation["default"] = studioId;
        var choices = new JsonArray(MusicProjectVariations.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        choices.Add((JsonNode?)null);
        variation["enum"] = choices;
        var hybrid = properties["hybrid"]!;
        hybrid["description"] = $"Only for {MusicHybridCatalog.Variation}. Select exactly one engine per stage: true = FTW, false = Flash. Defaults: Flash / FTW / FTW. Flash style expands the prompt for FTW. Studio decoder applies to FTW sound only. Preview and flashSteps apply to Flash sound only.";
        hybrid["properties"]!["flashSteps"]!["enum"] = new JsonArray(-1, 8, 16, 32);
        var flash = properties["flash"]!;
        flash["description"] = $"Optional settings for {MusicFlashCatalog.Variation} only. Omit bpm for automatic tempo.";
        var bpm = flash["properties"]!["bpm"]!;
        bpm["minimum"] = 1;
        bpm["maximum"] = MusicFlashCatalog.Parameters.Single(p => p.Key == "bpm").Maximum;
        var limits = MusicProjectVariations.ToDictionary(id => id, id => MusicDurationPolicy.MaximumManualSeconds(id, studioRevision));
        var duration = properties["durationSeconds"]!;
        duration["minimum"] = 1;
        duration["maximum"] = limits.Values.Max();
        duration["description"] = "Omit or send null to use the model’s Automatic mode. Manual limits (seconds): "
            + string.Join(", ", limits.Select(pair => $"{pair.Key}: {pair.Value}")) + ".";
        var modelLimits = new JsonArray();
        foreach (var (id, maximum) in limits)
        {
            var acceptedVariations = new JsonArray(JsonValue.Create(id));
            if (id == studioId) acceptedVariations.Add((JsonNode?)null);
            var appliesTo = new JsonObject { ["properties"] = new JsonObject
                { ["variation"] = new JsonObject { ["enum"] = acceptedVariations } } };
            if (id != studioId) appliesTo["required"] = new JsonArray(JsonValue.Create("variation"));
            var constraints = new JsonObject { ["durationSeconds"] = new JsonObject { ["maximum"] = maximum } };
            if (!MusicHybridCatalog.IsHybrid(id)) constraints["hybrid"] = new JsonObject { ["type"] = "null" };
            if (!MusicFlashCatalog.IsFlash(id)) constraints["flash"] = new JsonObject { ["type"] = "null" };
            modelLimits.Add(new JsonObject { ["if"] = appliesTo, ["then"] = new JsonObject { ["properties"] = constraints } });
        }
        schema["allOf"] = modelLimits;
    }

    private sealed class HybridDraftOptions
    {
        public bool PlanFtw { get; init; }
        public bool PerformanceFtw { get; init; } = true;
        public bool SoundFtw { get; init; } = true;
        public bool ShortIntro { get; init; } = true;
        public bool FlashStyle { get; init; } = true;
        public bool StudioDecoder { get; init; }
        public int FlashSteps { get; init; } = -1;
        public bool Preview { get; init; } = true;
        public bool Instrumental { get; init; }
    }

    private sealed class FlashDraftOptions
    {
        public bool Instrumental { get; init; }
        public bool? GenerateScore { get; init; }
        public bool? Preview { get; init; }
        public int? Bpm { get; init; }
    }

    private sealed class MusicDraft : Draft
    {
        public required string Lyrics { get; init; }
        public string Artist { get; init; } = "";
        public string Comment { get; init; } = "";
        public string? Variation { get; init; }
        public int? DurationSeconds { get; init; }
        public HybridDraftOptions? Hybrid { get; init; }
        public FlashDraftOptions? Flash { get; init; }
        public string[] CharacterIds { get; init; } = [];
        internal override object Create(Scenario scenario)
        {
            var variation = Variation ?? MusicStudioRuntime.Variation;
            if (!MusicProjectVariations.Contains(variation, StringComparer.Ordinal))
                throw new InvalidDataException("Unknown music variation. Read project_instructions for current variations.");
            var maximum = MusicDurationPolicy.MaximumManualSeconds(variation, MusicStudioRevisionForAgent());
            if (DurationSeconds is { } seconds && (seconds < 1 || seconds > maximum))
                throw new InvalidDataException($"durationSeconds must be between 1 and {maximum} for {variation}. Omit it for Automatic.");
            var expert = MusicModelVariants.Defaults(variation);
            var preferences = new MusicPreferences();
            if (Hybrid is { } h)
            {
                if (!MusicHybridCatalog.IsHybrid(variation))
                    throw new InvalidDataException($"hybrid settings require {MusicHybridCatalog.Variation}.");
                expert = expert with { Hybrid = new(h.PlanFtw, h.PerformanceFtw, h.SoundFtw,
                    h.ShortIntro, h.FlashStyle, h.StudioDecoder, h.FlashSteps) };
                expert.Values["preview"] = h.Preview ? 1 : 0;
                preferences.Instrumental = h.Instrumental;
                expert.Validate();
            }
            if (Flash is { } flash)
            {
                if (!MusicFlashCatalog.IsFlash(variation))
                    throw new InvalidDataException($"flash settings require {MusicFlashCatalog.Variation}.");
                if (flash.Bpm is { } bpm)
                {
                    if (bpm < 1 || bpm > MusicFlashCatalog.Parameters.Single(p => p.Key == "bpm").Maximum)
                        throw new InvalidDataException("Invalid Flash tempo. Omit bpm for automatic tempo.");
                    expert.Values["bpm"] = bpm;
                }
                if (flash.GenerateScore is { } score) expert.Values["abc"] = score ? 1 : 0;
                if (flash.Preview is { } preview) expert.Values["preview"] = preview ? 1 : 0;
                preferences.Instrumental = flash.Instrumental;
            }
            foreach (var id in CharacterIds) CharacterSelection.ApplyPerformer(preferences, CharacterLibrary.Default.Load(id));
            var snapshot = new MusicProjectSnapshot { Title = Title, Artist = Artist, Lyrics = Lyrics, Comment = Comment,
                DurationSeconds = DurationSeconds, Model = MusicModelVariants.Family(variation), Variation = variation,
                ModelRevision = MusicModelVariants.Revision(variation), Expert = expert,
                Wishes = MusicWishSnapshot.Capture(preferences) };
            snapshot.Validate();
            var store = MusicProjects.Default;
            var project = store.Fix(store.CreateDraft() with { Name = Title, ExternalAgentProject = true }, snapshot);
            return InLibrary(scenario, project.Id);
        }
    }

    private sealed class SongDraft : Draft
    {
        public required string Prompt { get; init; }
        public string Lyrics { get; init; } = "";
        public string Timings { get; init; } = "";
        public string Variant { get; init; } = SongClipDeno.Mode;
        public int? PiH3Steps { get; init; }
        public SongClipDenoProjectOptions? Deno { get; init; }
        public string? ScreenwriterModel { get; init; }
        public bool NewDirection { get; init; }
        public SongCharacterDirection[] CharacterDirections { get; init; } = [];
        public bool IntroEnabled { get; init; }
        public bool IntroAge18 { get; init; }
        public bool CreditsEnabled { get; init; }
        public int CreditsSpeedPercent { get; init; } = 100;
        public string? CreditsArtists { get; init; }
        public string? CreditsSong { get; init; }
        public string? CreditsVideo { get; init; }
        public string? CreditsComputer { get; init; }
        public CharacterDraft[] Characters { get; init; } = [];
        internal override object Create(Scenario scenario)
        {
            RequireText(Prompt, "prompt");
            var variant = SongVariants.SingleOrDefault(v => v.Id == Variant)
                ?? throw new InvalidDataException("Unknown song clip variant. Read project_instructions for current variants.");
            if (PiH3Steps is { } steps && (Variant != PiH3Components.VariantId || !PiH3Components.SupportsSteps(steps)))
                throw new InvalidDataException("piH3Steps must be 2 or 4 and requires the pi-h3-dwd variant.");
            if (Deno is not null && Variant != SongClipDeno.Mode)
                throw new InvalidDataException("deno settings require the deno variant.");
            if (NewDirection && Variant != SongClipDeno.Mode)
                throw new InvalidDataException("newDirection requires Deno RTX or ULTRA.");
            // Older clients can send newDirection=false. Do not let it switch off the current workflow.
            var useDirection = Variant == SongClipDeno.Mode;
            if (CharacterDirections.Length != 0 && (!useDirection || CharacterDirections.Length != Characters.Length
                || CharacterDirections.Any(value => value is null)))
                throw new InvalidDataException("characterDirections requires Deno RTX or ULTRA and one card per character.");
            if (useDirection && Characters.DistinctBy(c => c?.CharacterId, StringComparer.OrdinalIgnoreCase).Count() != Characters.Length)
                throw new InvalidDataException("List each characterId once. Combine its additional views in additionalImageIds.");
            if (ScreenwriterModel is not null && (Variant != SongClipDeno.Mode
                || !SongClipScreenwriterChoice.All.Any(choice => choice.Id == ScreenwriterModel)))
                throw new InvalidDataException("screenwriterModel requires the deno variant and a model listed in project_instructions.");
            var settings = new SongClipSettings { Prompt = Prompt, Motion = new() { Mode = variant.Mode } };
            if (Variant == PiH3Components.VariantId) settings.Geek = new() { PiH3Steps = PiH3Steps ?? PiH3Components.DefaultSteps };
            if (Variant == SongClipDeno.Mode) settings.Deno = (Deno ?? new()).Resolve();
            var project = new SongClipProject { ExternalAgentProject = true, Name = Title, Lyrics = Lyrics, Timings = Timings,
                NewDirection = useDirection, LibraryVersion = 1,
                Model = variant.Model, Settings = settings, ScreenwriterModel = ScreenwriterModel, IntroEnabled = IntroEnabled,
                IntroAge18 = IntroAge18 };
            if (CreditsEnabled || CreditsSpeedPercent != 100 || CreditsArtists != null || CreditsSong != null ||
                CreditsVideo != null || CreditsComputer != null)
            {
                project.Credits = new(CreditsEnabled, CreditsSpeedPercent, CreditsArtists, CreditsSong,
                    new(CreditsVideo, CreditsComputer));
                project.Credits.Validate();
            }
            if (settings.Deno is { UltraProfile: not null } ultra)
            {
                project.Settings = settings with { Deno = new() };
                SongClipUltraSwitch.Enter(project, ultra);
            }
            var store = new SongClipStore(DestinationDirectory);
            var starts = new List<int>();
            for (var index = 0; index < Characters.Length; index++)
            {
                var selection = ResolveCharacter(Characters[index]);
                var first = project.References?.Length ?? 0;
                starts.Add(first);
                project.References = CharacterProjectImports.SongClipAsync(store, project, selection,
                    SongClipModes.IsMontage(variant.Mode), CharacterLocale(), CancellationToken.None).GetAwaiter().GetResult();
                if (useDirection)
                {
                    var card = CharacterDirections.ElementAtOrDefault(index) ?? SongCharacterDirection.Default;
                    card.Apply(project.References, first);
                }
                project.Reference = project.References.FirstOrDefault()?.File ?? "";
            }
            if (CharacterDirections.Length > 0 && project.References is { } images)
                SongCharacterDirection.LinkPortraits(CharacterDirections, images, starts, index =>
                    H3MontageBinding.HashAsync(store.Resolve(project.Id, images[index].File), CancellationToken.None)
                        .GetAwaiter().GetResult());
            store.Save(project);
            return InLibrary(scenario, project.Id);
        }
    }

    private sealed class ShortDraft : Draft
    {
        public string Prompt { get; init; } = "";
        private int? _seconds;
        public int Seconds { get => _seconds ?? 15; init => _seconds = value; }
        public bool FromSong { get; init; }
        public bool FadeEnding { get; init; }
        public string? Variant { get; init; }
        public bool? Accelerate { get; init; }
        public bool Turbo { get; init; }
        public bool DenoPrimary { get; init; }
        public bool DenoKandinsky { get; init; }
        public bool DenoMotion { get; init; }
        public bool DenoBackground { get; init; }
        public bool DenoDenseFinish { get; init; }
        public bool DenoLightDetail { get; init; }
        public CharacterDraft[] Characters { get; init; } = [];
        internal override object Create(Scenario scenario)
        {
            if (!FromSong) RequireText(Prompt, "prompt");
            if (Seconds is < 1 or > ShortsJob.MaximumSeconds) throw new InvalidDataException("seconds must be 1–179.");
            var store = DestinationDirectory is { } directory ? new ShortsProjects(directory) : ShortsProjects.Default;
            var content = new ShortsDraft(FromSong: FromSong, Seconds: Seconds, Prompt: Prompt, FadeEnding: FadeEnding);
            var quality = QualityOptions(DenoPrimary, DenoKandinsky, DenoMotion, DenoBackground, DenoDenseFinish, DenoLightDetail);
            if (Variant is not null || Accelerate.HasValue || Turbo || quality != DenoQuality.None)
            {
                // Older clients can still save and inspect their original profile. New spins use Quick in the UI.
                var profile = ShortsProfile(FromSong, Variant, Accelerate, Turbo);
                if (DenoLightDetail && !FromSong) throw new InvalidDataException("denoLightDetail requires fromSong.");
                if (!profile.Deno && quality != DenoQuality.None) throw new InvalidDataException("Quality processing requires the deno variant.");
                content = content with
                {
                    UseDeno = profile.Deno, AccelerateDeno = Accelerate ?? FromSong, TurboDeno = profile.Turbo, DenoQuality = quality
                };
            }
            else
            {
                content = ShortsRoulette.Quick(content with
                {
                    Timing = FromSong ? ShortsTiming.Legacy : _seconds.HasValue ? ShortsTiming.Fixed : ShortsTiming.Automatic
                });
            }
            if (!FromSong) ShortsJob.Validate(content);
            var draft = store.New(content) with { ExternalAgentProject = true };
            foreach (var character in Characters)
                content = content with { References = CharacterProjectImports.ShortsAsync(store, draft, content,
                    ResolveCharacter(character), CharacterLocale(), CancellationToken.None).GetAwaiter().GetResult() };
            var project = store.SaveWorkspace(store.Rename(draft, Title), content, manual: true);
            return InLibrary(scenario, project.Id);
        }
    }

    private sealed class VisualDraft : Draft
    {
        public string ImageModelId { get; init; } = VisualComponents.Base;
        public string? ImageSize { get; init; }
        public required string Prompt { get; init; }
        public CharacterDraft[] Characters { get; init; } = [];
        internal override object Create(Scenario scenario)
        {
            RequireText(Prompt, "prompt");
            if (!VisualComponents.Artists.Contains(ImageModelId))
                throw new InvalidDataException("Choose a supported visual artist.");
            var project = new VisualProject { Name = Title, Artist = ImageModelId, Manual = true, Persistent = true, Draft = Prompt,
                PromptDraft = Prompt, ExternalAgentProject = true };
            if (ImageSize is not null)
            {
                if (ImageModelId != VisualComponents.Realism ||
                    VisualDrawingSizes.Realism.FirstOrDefault(p => p.Id == ImageSize) is not { } preset)
                    throw new InvalidDataException("Choose a listed imageSize for Realism Engine only.");
                project.Aspect = preset.Aspect;
                project.Size = preset.Side;
            }
            project.ManualLines.Add(Prompt);
            var store = VisualProjects.Default;
            foreach (var character in Characters.Select(ResolveCharacter))
                project.Images.AddRange(store.PrepareCharacterAsync(project, character, CharacterLocale(), CancellationToken.None)
                    .GetAwaiter().GetResult());
            store.Save(project, current: false);
            return InLibrary(scenario, project.Id);
        }
    }

    private sealed class SoundDraft : Draft
    {
        public required string Description { get; init; }
        public bool Loop { get; init; }
        internal override object Create(Scenario scenario)
        {
            RequireText(Description, "description");
            var store = GameSoundProjects.Default;
            var project = store.Create();
            project.ExternalAgentProject = true;
            project.Name = Title;
            project.Draft = Description;
            project.Loop = Loop;
            store.Save(project);
            return InLibrary(scenario, project.Id);
        }
    }

    private sealed class SpeechDraft : Draft
    {
        public required string[] Lines { get; init; }
        internal override object Create(Scenario scenario)
        {
            if (Lines.Length == 0) throw new InvalidDataException("lines must contain at least one utterance.");
            var rows = new List<SpeechAssetRow>();
            foreach (var line in Lines)
            {
                RequireText(line, "lines");
                rows.Add(new() { SourceText = line, Text = line, FileName = $"line-{rows.Count + 1:D3}" });
            }
            var store = new SpeechAssetStore();
            var session = store.CreateDraft();
            session.ExternalAgentProject = true;
            session.Name = Title;
            session.Rows = rows;
            store.FixProject(session);
            return InLibrary(scenario, session.Id);
        }
    }

    private sealed class OneCDraft : Draft
    {
        public required string Task { get; init; }
        public string Code { get; init; } = "";
        internal override object Create(Scenario scenario)
        {
            RequireText(Task, "task");
            var store = new OneCProjectStore();
            var project = store.Create(Title, p =>
            {
                p.ExternalAgentProject = true;
                p.Task.Prompt = Task;
                if (Code.Length > 0)
                {
                    var file = OneCProjectStore.AttachMaterial(p, "module.bsl", Code);
                    p.OpenFileIds.Add(file.Id);
                    p.ActiveFileId = file.Id;
                }
            });
            return InLibrary(scenario, project.Id);
        }
    }

    private sealed class KnowledgeDraft : Draft
    {
        public required KnowledgeItem[] Entries { get; init; }
        internal override object Create(Scenario scenario)
        {
            foreach (var item in Entries)
            {
                if (item is null) throw new InvalidDataException("entries must contain objects.");
                if (!KnowledgeEntryTypes.Values.Contains(item.Type))
                    throw new InvalidDataException("Unknown entries.type. Read project_instructions for the supported types.");
                RequireText(item.Input, "entries.input");
                RequireText(item.Output, "entries.output");
            }
            var entries = Entries.Select(item => new KnowledgeEntry(Guid.NewGuid(), item.Type, item.Input, item.Output)).ToArray();
            var project = new KnowledgeStore().Create(Title, new(entries, []), externalAgentProject: true);
            return InLibrary(scenario, project.Base.BaseId.ToString("N"));
        }
    }
    private sealed record KnowledgeItem(string Input, string Output, string Type = "knowledge_or_memory");

    private sealed class NeuroDraft : Draft
    {
        public string Composition { get; init; } = "pair";
        public int Cycles { get; init; } = 1;
        public int Attempts { get; init; } = 1;
        internal override object Create(Scenario scenario)
        {
            if (Composition is not ("pair" or "trio")) throw new InvalidDataException("composition must be pair or trio.");
            if (Cycles < 1 || Attempts < 1) throw new InvalidDataException("cycles and attempts must both be at least 1.");
            var project = NeuroService.NewForLibrary(Title, Composition, Cycles, Attempts);
            return InLibrary(scenario, project.Id);
        }
    }
}
