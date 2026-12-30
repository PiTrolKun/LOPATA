using System.IO;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private static IEnumerable<SongClipVariant> SongVariants => SongClipVariantCatalog.VisibleVariants.Where(v => v.Available);
    private static readonly string[] Orientations = ["landscape", "portrait"];
    private static readonly int[] DenoResolutions = SongClipDeno.Sizes.Select(s => Math.Min(s.Width, s.Height)).Distinct().ToArray();
    private const string Standard = "standard";
    internal const string DenoOperation = "deno";
    internal const string AcceleratedDenoOperation = "deno-accelerated";
    internal const string TurboDenoOperation = "deno-turbo";
    internal const string FilmierOperation = "filmier";
    private const string TurboDescription = "Enables SOL with 8 + 3 steps. First-pass refinement adds one step. Fast motion may look worse.";
    private static DenoQuality QualityOptions(bool primary, bool kandinsky, bool motion, bool background, bool denseFinish, bool lightDetail)
    {
        if (lightDetail && background)
            throw new InvalidDataException("Select either light performer detail or background detail.");
        return (primary ? DenoQuality.Primary : DenoQuality.None) | (kandinsky ? DenoQuality.Kandinsky : DenoQuality.None)
            | (motion ? DenoQuality.Motion : DenoQuality.None) | (background ? DenoQuality.Background : DenoQuality.None)
            | (denseFinish ? DenoQuality.DenseFinish : DenoQuality.None) | (lightDetail ? DenoQuality.LightDetail : DenoQuality.None);
    }
    internal static readonly IReadOnlyDictionary<string, ShortsGenerationProfile> ShortsOperations =
        new Dictionary<string, ShortsGenerationProfile>(StringComparer.Ordinal)
        {
            ["generate"] = ShortsGenerationProfile.FromDraft(ShortsRoulette.Quick(new() { Timing = ShortsTiming.Automatic })),
            ["generate/from-song"] = ShortsGenerationProfile.FromDraft(ShortsRoulette.Quick(new(FromSong: true))),
            ["generate/deno"] = ShortsProfile(false, DenoOperation, false, false),
            ["generate/deno-accelerated"] = ShortsProfile(false, DenoOperation, true, false),
            ["generate/deno-turbo"] = ShortsGenerationProfile.FromDraft(ShortsRoulette.Quick(new() { Timing = ShortsTiming.Automatic })),
            ["generate/from-song-turbo"] = ShortsGenerationProfile.FromDraft(ShortsRoulette.Quick(new(FromSong: true)))
        };

    private static ShortsGenerationProfile ShortsProfile(bool fromSong, string? variant, bool? accelerate, bool turbo)
    {
        var selected = variant ?? (fromSong ? DenoOperation : Standard);
        if (selected == DenoOperation && (!fromSong || accelerate != false))
            return ShortsGenerationProfile.FromDraft(new ShortsDraft(FromSong: fromSong)
                { UseDeno = true, AccelerateDeno = accelerate == true, TurboDeno = turbo });
        if (selected == Standard && !fromSong && accelerate != true && !turbo) return default;
        throw new InvalidDataException("Use standard or deno for a description. Shorts from a song use deno with acceleration.");
    }

    private class DenoProjectOptions
    {
        private int? _resolution;
        protected bool HasResolution => _resolution.HasValue;
        public int Resolution { get => _resolution ?? 1080; init => _resolution = value; }
        public string Orientation { get; init; } = "landscape";
        public bool Accelerate { get; init; }
        public bool Turbo { get; init; }
        public bool Primary { get; init; }
        public bool Kandinsky { get; init; }
        public bool Motion { get; init; }
        public bool Background { get; init; }
        public bool DenseFinish { get; init; }

        internal virtual SongClipDenoSettings Resolve() => ResolveQuality(false);

        protected SongClipDenoSettings ResolveQuality(bool lightDetail)
        {
            if (!Orientations.Contains(Orientation) || !DenoResolutions.Contains(Resolution))
                throw new InvalidDataException("deno requires a supported resolution and orientation. Read project_instructions.");
            var quality = QualityOptions(Primary, Kandinsky, Motion, Background, DenseFinish, lightDetail);
            return SongClipDeno.Sizes.Single(size => Math.Min(size.Width, size.Height) == (quality == DenoQuality.None ? Resolution : 2160)
                && (size.Width < size.Height) == (Orientation == "portrait")) with { Accelerate = Accelerate, Turbo = Turbo, Quality = quality };
        }
    }

    private sealed class SongClipDenoProjectOptions : DenoProjectOptions
    {
        public string? UltraProfile { get; init; }
        public bool SituationalTurbo { get; init; }
        public string? LipSync { get; init; }
        public bool LightDetail { get; init; }

        internal override SongClipDenoSettings Resolve()
        {
            if (SituationalTurbo && !Turbo)
                throw new InvalidDataException("deno.situationalTurbo requires deno.turbo.");
            SongClipLipSync? lipSync = LipSync switch
            {
                null => null,
                "gentle" => SongClipLipSync.Gentle,
                "enhanced" => SongClipLipSync.Enhanced,
                "maximum" => SongClipLipSync.Maximum,
                _ => throw new InvalidDataException("deno.lipSync must be gentle, enhanced or maximum.")
            };
            var selected = ResolveQuality(LightDetail);
            if (UltraProfile is { } profile)
            {
                if (!SongClipUltra.IsValid(profile) || Accelerate || Turbo || SituationalTurbo || selected.Quality != DenoQuality.None)
                    throw new InvalidDataException("Choose a supported ultraProfile without legacy acceleration, turbo or additional quality options.");
                var vertical = Orientation == "portrait";
                return SongClipUltra.Create(profile, HasResolution ? selected.Width : vertical ? 2160 : 3840,
                    HasResolution ? selected.Height : vertical ? 3840 : 2160, lipSync);
            }
            return selected with { SituationalTurbo = SituationalTurbo, LipSync = lipSync };
        }
    }

    private static void DescribeVideoOptions(string scenario, JsonNode schema)
    {
        var properties = schema["properties"]!;
        switch (scenario)
        {
            case ScenarioNavigationCatalog.SongClip:
                Choices(properties["variant"]!, SongVariants.Select(v => v.Id));
                properties["variant"]!["default"] = SongClipDeno.Mode;
                Numbers(properties["piH3Steps"]!, PiH3Components.StepOptions, allowNull: true);
                properties["piH3Steps"]!["description"] = "Applies only to the pi-h3-dwd variant.";
                DescribeDeno(properties["deno"]!, "Applies only to the deno variant.");
                var ultra = properties["deno"]!["properties"]!["ultraProfile"]!;
                Choices(ultra, SongClipUltra.Profiles, allowNull: true);
                ultra["description"] = "ULTRA LOPATA. SS12 Speed, RV91C Balance (recommended), RG91 Detail, RV91 Detail+. Omit for legacy Deno. ULTRA defaults to 2160, accepts 1080 and lipSync. Omit acceleration, turbo and extra quality options. LOPATA checks the shared components on opening. Saving does not download, measure or render.";
                properties["deno"]!["properties"]!["situationalTurbo"]!["description"] =
                    "With turbo enabled, chooses turbo for calm scenes and uses ordinary acceleration for fast motion or articulation. Defaults to false, which uses turbo for every scene.";
                var lipSync = properties["deno"]!["properties"]!["lipSync"]!;
                Choices(lipSync, Enum.GetValues<SongClipLipSync>().Select(SongClipDeno.LipSyncId), allowNull: true);
                lipSync["default"] = "gentle";
                lipSync["description"] = "Aligns the singer during Deno generation. Enhanced and maximum can change the shot or the cut. Defaults to gentle.";
                // Preserve the wire default for legacy callers. Deno and ULTRA ignore this switch.
                properties["newDirection"]!["default"] = false;
                properties["newDirection"]!["deprecated"] = true;
                properties["newDirection"]!["description"] = $"Omit this legacy field. Deno RTX and ULTRA always use Filmier, a timed storyboard, continuity and a final H3 input check, even for old clients sending false. Set screenwriterModel to review and edit before generation. Use model operation '{FilmierOperation}' in addition to the video model to prepare the story model separately. True is invalid for pi-H3 DWD.";
                var cards = properties["characterDirections"]!;
                cards["description"] = "Optional for Deno RTX and ULTRA. One entry per character, in order. Additional images stay linked to that character. Images are never analyzed on save by the agent.";
                var card = cards["items"]!["properties"]!;
                Choices(card["category"]!, SongClipDirectionReference.Categories);
                Choices(card["layout"]!, SongClipDirectionReference.Layouts);
                Choices(card["fidelity"]!, SongClipDirectionReference.Fidelities);
                Choices(card["gender"]!, SongClipDirectionReference.Genders);
                Choices(card["role"]!, SongClipDirectionReference.Roles);
                Choices(card["groupPart"]!, SongClipDirectionTraits.GroupParts.Skip(1), allowNull: true);
                card["groupPart"]!["description"] = "Optional subject position in a group image. Omit for the entire group.";
                Choices(card["portraitPart"]!, SongClipDirectionTraits.GroupParts.Skip(1), allowNull: true);
                card["portraitPart"]!["description"] = "Position of a different person in this group who has a separate portrait. Set with portraitCharacter and groupPart only when confirmed.";
                card["portraitCharacter"]!["description"] = "One-based character number for portraitPart. The group card supplies only the selected groupPart and its own role. Use a single group image.";
                card["traits"]!["description"] = "Optional per-feature fidelity, e.g. face=strict, clothing=free. Levels: "
                    + string.Join(", ", SongClipDirectionTraits.Levels.Skip(1)) + ". Features vary by category: "
                    + string.Join(", ", SongClipDirectionTraits.Names.Keys) + ".";
                Choices(properties["screenwriterModel"]!, SongClipScreenwriterChoice.All.Select(choice => choice.Id), allowNull: true);
                properties["screenwriterModel"]!["description"] = "Deno RTX and ULTRA. The user can set per-scene references and performer visibility in the LOPATA script editor before approval. Text tags alone do not assign pictures.";
                properties["introAge18"]!["description"] = "Two red neon 18+ blinks with sound for 4 seconds before the intro. Requires introEnabled.";
                properties["creditsEnabled"]!["description"] = "Append animated end credits with sound to MP4 exports, independently of the intro.";
                properties["creditsSpeedPercent"]!["default"] = 100;
                properties["creditsSpeedPercent"]!["minimum"] = 50;
                properties["creditsSpeedPercent"]!["maximum"] = 200;
                properties["creditsSpeedPercent"]!["description"] = "Reading speed in percent. Higher values shorten the hold, without changing the animation.";
                foreach (var field in new[] { "creditsArtists", "creditsSong", "creditsVideo", "creditsComputer" })
                {
                    properties[field]!["maxLength"] = 32000;
                    properties[field]!["description"] = "Optional displayed credit text. Separate groups with a blank line. Omit for automatic data or supply an empty string to hide.";
                }
                properties["introEnabled"]!["default"] = false;
                properties["introEnabled"]!["description"] = "Adds the two LOPATA opening titles and the modem sound to MP4 exports. The user can preview the intro after attaching a song.";
                break;
            case ScenarioNavigationCatalog.Shorts:
                Choices(properties["variant"]!, [Standard, DenoOperation], allowNull: true);
                properties["variant"]!["description"] = "Legacy draft import only. Omit all model and quality options for Shorts Roulette. New spins always use Deno RTX Turbo.";
                properties["accelerate"]!["description"] = "For Deno. The default is on for song shorts and off for a description.";
                properties["turbo"]!["description"] = "For Deno. " + TurboDescription;
                DescribeQuality(properties["denoPrimary"]!, properties["denoKandinsky"]!, properties["denoMotion"]!,
                    properties["denoBackground"]!, properties["denoDenseFinish"]!, properties["denoLightDetail"]!);
                properties["fromSong"]!["description"] = "The user selects the song excerpt in LOPATA. Both modes use Deno RTX Turbo at 1080 x 1920.";
                properties["prompt"]!["description"] = "Describe action in plain text. Put visible lettering in parentheses and speech in double quotes, naming the speaker and delivery. Keep camera directions outside both. Gemma prepares the scene locally. Optional (S1) speaker numbers are independent of photos. Ignored for a song.";
                break;
            case ScenarioNavigationCatalog.VideoGeneration:
                Choices(properties["model"]!, VideoGeneratorPlan.AvailableCandidates.Select(c => c.Id), allowNull: true);
                DescribeDeno(properties["deno"]!, "Selects Deno RTX for the H3 workspace.");
                properties["splitReferenceDescriptions"]!["description"] =
                    "Explicitly allow LOPATA to add variant numbers to identical reference descriptions. Defaults to false, which returns the conflicting references for manual editing.";
                break;
            case ScenarioNavigationCatalog.VideoUpscale:
                Choices(properties["preset"]!, ["manual", DenoOperation, "kandinsky"]);
                Choices(properties["algorithm"]!, UpscaleCatalog.Algorithms, allowNull: true);
                properties["algorithm"]!["description"] = "Applies to the manual preset.";
                break;
            case ScenarioNavigationCatalog.VideoConverter:
                properties["inputs"]!["description"] = "Up to 128 ordinary absolute paths ending in .mp4, .m4v, .mov, .mkv, .webm or .avi.";
                var options = properties["options"]!["properties"]!;
                options["codec"]!["description"] = "Preferred codec per file. Avc is H.264, Hevc is H.265. FFV1 requires lossless video. An incompatible preference falls back to a verified compatible profile.";
                options["container"]!["description"] = "Preferred container. Mp4 for Av1, Hevc and Avc. Mkv for all profiles. WebM for Av1 and Vp9. A compatible alternative may be used to retain streams.";
                options["executor"]!["description"] = "Preferred executor. Auto tries supported hardware and then CPU. If the preferred executor cannot use the profile, the converter tries another available executor. FFV1 uses CPU.";
                options["reduction"]!["description"] = "Target reduction of 0–95 percent per file in Percent mode. A smaller verified file can be kept if it misses the target. Also sets ZIP compression effort in that mode.";
                options["limitMb"]!["description"] = "Upper size limit in decimal MB for each file in Size mode.";
                options["shortEdge"]!["description"] = "0 keeps the source resolution. 144–4320 sets the shorter side in pixels, preserving orientation and proportions.";
                options["framesPerSecond"]!["description"] = "Upper frame-rate preference. A positive value requires motionMayChange and never raises a lower source rate. 0 keeps the source rate unless automatic reduction is authorized.";
                options["outputDirectory"]!["description"] = "Optional absolute destination folder. Empty uses the configured LOPATA workspace.";
                options["pictureMayChange"]!["description"] = "Allows lossy video compression. Default false preserves the decoded picture where supported.";
                options["audioMayChange"]!["description"] = "Allows the converter to re-encode audio when needed for the output container or size target.";
                options["motionMayChange"]!["description"] = "Allows the converter to reduce the frame rate.";
                options["omitIncompatibleTracks"]!["description"] = "Allows omitting incompatible tracks or changing subtitle styling.";
                options["archive"]!["description"] = "Save the verified videos inside a single ZIP in the output folder.";
                break;
        }

        static void Choices(JsonNode property, IEnumerable<string> choices, bool allowNull = false)
        {
            var values = new JsonArray(choices.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            if (allowNull) values.Add((JsonNode?)null);
            property["enum"] = values;
        }
        static void Numbers(JsonNode property, IEnumerable<int> choices, bool allowNull = false)
        {
            var values = new JsonArray(choices.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            if (allowNull) values.Add((JsonNode?)null);
            property["enum"] = values;
        }
        static void DescribeDeno(JsonNode property, string description)
        {
            property["description"] = description;
            var nested = property["properties"]!;
            Numbers(nested["resolution"]!, DenoResolutions);
            Choices(nested["orientation"]!, Orientations);
            nested["accelerate"]!["description"] = "Optional speed-up. Lip movement may shift by one or two frames.";
            nested["turbo"]!["description"] = TurboDescription + " The accelerate field is the preference used when turbo is off.";
            DescribeQuality(nested["primary"]!, nested["kandinsky"]!, nested["motion"]!,
                nested["background"]!, nested["denseFinish"]!, nested["lightDetail"]);
        }
        static void DescribeQuality(JsonNode primary, JsonNode kandinsky, JsonNode motion,
            JsonNode background, JsonNode denseFinish, JsonNode? lightDetail)
        {
            primary["description"] = "Deno only. Adds one first-pass H3 step and sets the output to 4K. May roughly double generation time.";
            kandinsky["description"] = "Deno only. Runs Kandinsky before RTX finishing and sets the output to 4K. The finishing stage checks intermediate FFV1 files and can automatically recover them from verified data. Can be combined with first-pass refinement.";
            motion["default"] = false;
            motion["description"] = "Experimental Deno motion restoration. Sets 4K without enabling acceleration. In SOL shots including Turbo, clear background sliding can trigger one retry without SOL. Only measured improvements are kept. Test time on an RTX 4090 rose 7.14% over three shots and 24% for the retried shot.";
            background["default"] = false;
            background["description"] = "Experimental Deno background detail. Sets 4K without enabling acceleration. Increases resolution on all passes for standard SOL shots only. More GPU memory, possible composition changes. Test time on an RTX 4090 rose 68–71%." +
                (lightDetail is null ? "" : " Incompatible with light performer detail.");
            denseFinish["default"] = false;
            denseFinish["description"] = "Experimental Deno final pass without SOL. Sets 4K without enabling acceleration. Standard SOL shots only. Skips the motion retry on these shots. Slowdown varies by shot and has yet to be measured separately.";
            if (lightDetail is not null)
            {
                lightDetail["default"] = false;
                lightDetail["description"] = "Experimental Deno performer detail for song clips and shorts from songs only. Sets 4K without enabling acceleration. Increases final resolution only for standard SOL shots with a performer. Test time on an RTX 4090 rose 6%. Incompatible with background detail.";
            }
        }
    }
}
