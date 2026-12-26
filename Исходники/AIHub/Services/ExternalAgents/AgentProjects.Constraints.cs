using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.AnimatedAssets;
using AIHub.Services.CharacterKnowledge;
using AIHub.Services.Shorts;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    // The serializer describes CLR types. Include the restrictions checked by each native store as well.
    private static void DescribeDraftConstraints(string scenario, JsonNode schema)
    {
        var fields = schema["properties"]!;
        var title = fields["title"]!;
        title["minLength"] = 1;
        title["maxLength"] = scenario switch
        {
            ScenarioNavigationCatalog.Literary or ScenarioNavigationCatalog.OneC => 100,
            ScenarioNavigationCatalog.ThrowingGames => ThrowingGameProjects.MaxTitleLength,
            _ => 200
        };
        title["description"] = scenario is ScenarioNavigationCatalog.Literary or ScenarioNavigationCatalog.OneC
            or ScenarioNavigationCatalog.ThrowingGames
            ? "Use a nonempty Windows filename without a trailing period or surrounding spaces."
            : "Nonempty text without control characters.";

        switch (scenario)
        {
            case ScenarioNavigationCatalog.VideoGeneration:
                fields["form"]!["enum"] = new JsonArray("story", "imagery");
                fields["form"]!["default"] = "story";
                break;
            case ScenarioNavigationCatalog.Shorts:
                Range(fields["seconds"]!, 1, ShortsJob.MaximumSeconds);
                // Keep the numeric fallback in the published schema for older clients.
                fields["seconds"]!["default"] = 15;
                fields["seconds"]!["description"] = "Omit for automatic timing with Gemma. Set 1–179 whole seconds for a fixed length. Song excerpts and legacy drafts default to 15 seconds.";
                fields["fadeEnding"]!["description"] = "Fade out the ending. Also fades the audio in song mode.";
                fields["fadeEnding"]!["default"] = false;
                fields["prompt"]!["description"] = "Required for description mode only. Not used in song mode.";
                schema["if"] = JsonNode.Parse("""{"required":["fromSong"],"properties":{"fromSong":{"const":true}}}""");
                schema["else"] = JsonNode.Parse("""{"required":["prompt"],"properties":{"prompt":{"minLength":1}}}""");
                break;
            case ScenarioNavigationCatalog.SpeechAssets:
                fields["lines"]!["minItems"] = 1;
                fields["lines"]!["items"]!["minLength"] = 1;
                break;
            case ScenarioNavigationCatalog.CharacterKnowledge:
                var entry = fields["entries"]!["items"]!["properties"]!;
                entry["type"]!["enum"] = JsonSerializer.SerializeToNode(KnowledgeEntryTypes.Values);
                entry["input"]!["minLength"] = 1;
                entry["output"]!["minLength"] = 1;
                break;
            case ScenarioNavigationCatalog.NeuroConstructor:
                fields["composition"]!["enum"] = new JsonArray("pair", "trio");
                fields["composition"]!["default"] = "pair";
                fields["cycles"]!["minimum"] = 1;
                fields["attempts"]!["minimum"] = 1;
                break;
            case ScenarioNavigationCatalog.VisualScenario:
                fields["imageModelId"]!["enum"] = JsonSerializer.SerializeToNode(VisualComponents.Artists);
                fields["imageModelId"]!["default"] = VisualComponents.Base;
                fields["imageSize"]!["enum"] = JsonSerializer.SerializeToNode(VisualDrawingSizes.Realism.Select(p => p.Id));
                fields["imageSize"]!["description"] = $"Optional generation preset in pixels for {VisualComponents.Realism} only.";
                break;
            case ScenarioNavigationCatalog.CharacterCards:
                title["description"] = "Full character name without surrounding spaces, control characters or path separators.";
                Range(fields["age"]!, 1, 999);
                fields["gender"]!["enum"] = new JsonArray("female", "male");
                fields["gender"]!["default"] = "female";
                fields["beige"]!["description"] = "Defaults on for male and off for female. Men wear plain swim briefs and women a two-piece outfit. Under 18 this is always on, with loose boxer shorts for boys and a T-shirt and knee-length shorts for girls.";
                break;
            case ScenarioNavigationCatalog.ThrowingGames:
                fields["imageModelId"]!["enum"] = new JsonArray(VisualComponents.Turbo, VisualComponents.Realism);
                fields["imageModelId"]!["default"] = VisualComponents.Turbo;
                Range(fields["musicVolumePercent"]!, 0, 100);
                fields["parts"]!["maxItems"] = ThrowingGamePart.MaximumParts;
                var launcher = fields["launcher"]!["properties"]!;
                Range(launcher["forceKgf"]!, 0, 100);
                Range(launcher["runBoostPercent"]!, 0, 30);
                break;
            case ScenarioNavigationCatalog.AnimatedAssets:
                var reactions = fields["reactions"]!;
                reactions["minItems"] = 1;
                var reaction = reactions["items"]!["properties"]!;
                Range(reaction["seconds"]!, AnimationRenderer.MinimumDuration, AnimationRenderer.MaximumDuration);
                reaction["motion"]!["enum"] = new JsonArray("frames", "jump", "sway");
                reaction["poses"]!["description"] = "Only for frames. Use strictly increasing times after zero and before the reaction ends.";
                schema["not"] = JsonNode.Parse("""{"required":["characterId","referenceBase64"],"properties":{"characterId":{"type":"string"},"referenceBase64":{"type":"string"}}}""");
                break;
            case ScenarioNavigationCatalog.VideoEditor:
                Range(fields["width"]!, 16, 16384);
                Range(fields["height"]!, 16, 16384);
                Range(fields["fps"]!, 1, 240);
                var narration = fields["narration"]!["items"]!["properties"]!;
                narration["start"]!["minimum"] = 0;
                narration["end"]!["description"] = "Seconds from the beginning of the timeline. Must be greater than start.";
                narration["language"]!["pattern"] = "^[a-zA-Z0-9-]{1,20}$";
                break;
            case ScenarioNavigationCatalog.VideoRepair:
                fields["prompt"]!["minLength"] = 1;
                fields["prompt"]!["maxLength"] = RepairDraft.PromptLimit;
                fields["method"]!["enum"] = new JsonArray("model", "detail", "surface");
                fields["method"]!["default"] = "model";
                fields["method"]!["description"] = "model edits a scene. detail edits a masked detail. surface corrects texture drift. The last two require a manual selection in LOPATA.";
                fields["lite"]!["default"] = false;
                fields["lite"]!["description"] = "Use H3 Lite for model edits. Otherwise use H3.";
                fields["controlNet"]!["default"] = false;
                fields["controlNet"]!["description"] = "Use Fun ControlNet for model edits.";
                fields["expression"]!["default"] = false;
                fields["expression"]!["description"] = "Transfer facial expressions in detail mode only.";
                Range(fields["seed"]!, 0, int.MaxValue);
                break;
            case ScenarioNavigationCatalog.VideoUpscale:
                foreach (var name in new[] { "width", "height" })
                {
                    Range(fields[name]!, 128, 16384);
                    fields[name]!["multipleOf"] = 2;
                }
                fields["preset"]!["description"] = "For deno the long edge must be at most 3840. The short edge must be at least 288, or 576 if the long edge is above 1920.";
                break;
            case ScenarioNavigationCatalog.VideoConverter:
                fields["inputs"]!["maxItems"] = Models.ImageShellRequest.MaximumPaths;
                fields["inputs"]!["items"]!["maxLength"] = Models.ImageShellRequest.MaximumPathLength;
                var options = fields["options"]!["properties"]!;
                Range(options["reduction"]!, 0, 95);
                Range(options["limitMb"]!, 1, 1_000_000);
                Range(options["quality"]!, 1, 5);
                Range(options["bitrateKbps"]!, 50, 200_000);
                Range(options["framesPerSecond"]!, 0, 120);
                options["shortEdge"]!["anyOf"] = JsonNode.Parse("""[{"const":0},{"minimum":144,"maximum":4320}]""");
                break;
        }

        static void Range(JsonNode field, double min, double max)
        {
            field["minimum"] = min;
            field["maximum"] = max;
        }
    }
}
