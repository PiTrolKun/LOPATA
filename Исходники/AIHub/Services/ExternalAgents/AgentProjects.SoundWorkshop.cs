using System.IO;
using System.Text.Json.Nodes;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private sealed class WorkshopEffectDraft
    {
        public required string Id { get; init; }
        public required double Value { get; init; }
        public double? Speed { get; init; }
        public int? Key { get; init; }
        public int[]? Notes { get; init; }
        public double? Bpm { get; init; }
        public double? Beats { get; init; }
        public int? MainsHz { get; init; }
        public bool Enabled { get; init; } = true;
        public bool Locked { get; init; }

        internal SoundEffect Build()
        {
            var tool = SoundTool.All.FirstOrDefault(x => x.Id == Id)
                ?? throw new InvalidDataException("Unknown Sound Workshop effect id.");
            if (!tool.Range.Accepts(Value))
                throw new InvalidDataException(FormattableString.Invariant(
                    $"For {Id} use a value from {tool.Min} to {tool.Max} in steps of {tool.Step}."));
            if (Speed is { } speed && (Id is not ("tune" or "vibrato") || !tool.SpeedRange.Accepts(speed)))
                throw new InvalidDataException("Use speed from 0 to 100 for tune or 0 to 200 for vibrato, step 0.001.");
            if (Key.HasValue && (Id is not ("tune" or "harmony") || Key is < -1 or > 23))
                throw new InvalidDataException("key is available only for tune and harmony and must be -1 to 23.");
            int key = Key ?? -1;
            if (Notes is { } notes)
            {
                if (Id is not ("tune" or "harmony") || Key.HasValue || notes.Length is < 1 or > 12 ||
                    notes.Any(n => n is < 0 or > 11) || notes.Distinct().Count() != notes.Length)
                    throw new InvalidDataException("For tune or harmony, use either key or a nonempty list of distinct notes (0 to 11).");
                key = notes.Aggregate(4096, (mask,n) => mask | (1 << n));
            }
            if ((Bpm.HasValue || Beats.HasValue) && (!tool.Rhythmic || Bpm is { } bpm && !SoundTool.TempoRange.Accepts(bpm) ||
                Beats.HasValue && !tool.Periods.Contains(Beats.Value)))
                throw new InvalidDataException("Use bpm and beats only for rhythmic effects and within the allowed ranges.");
            if (MainsHz.HasValue && (Id != "hum" || MainsHz is not (50 or 60)))
                throw new InvalidDataException("mainsHz is available only for hum and must be 50 or 60.");
            return new(Id, Value, Speed ?? 35, key, Enabled, Locked, Bpm ?? 120, Beats, MainsHz ?? 50);
        }
    }

    private sealed class WorkshopPresetDraft : Draft
    {
        public required WorkshopEffectDraft[] Effects { get; init; }

        internal override object Create(Scenario scenario)
        {
            if (Title.Length > 110 || Title.Trim() != Title)
                throw new InvalidDataException("Use a title up to 110 characters without surrounding spaces.");
            if (Effects.Length == 0 || Effects.Length > SoundTool.All.Length || Effects.Any(e => e is null) ||
                Effects.DistinctBy(e => e.Id).Count() != Effects.Length)
                throw new InvalidDataException("List at least one effect and use each effect id only once.");
            var preset = new SoundPreset(Title, Effects.Select(e => e.Build()).ToArray());
            try {
                return InLibrary(scenario, SoundWorkshopStore.CreatePreset(preset, DestinationDirectory));
            }
            catch (InvalidOperationException error) when (error.Message == "SoundWorkshop.PresetExists") {
                throw new InvalidDataException("A preset with this title already exists. Choose another title.", error);
            }
        }
    }

    private static void DescribeWorkshopPreset(JsonNode schema)
    {
        var fields = schema["properties"]!;
        fields["title"]!["minLength"] = 1;
        fields["title"]!["maxLength"] = 110;
        fields["title"]!["description"] = "New preset name without leading or trailing spaces. Names are compared without regard to case.";
        var effects = fields["effects"]!;
        effects["minItems"] = 1;
        effects["maxItems"] = SoundTool.All.Length;
        effects["description"] = "Playback order. Each effect id may appear only once.";
        var item = effects["items"]!;
        var controls = item["properties"]!;
        controls["id"]!["enum"] = new JsonArray(SoundTool.All.Select(t => (JsonNode?)JsonValue.Create(t.Id)).ToArray());
        controls["enabled"]!["default"] = true;
        controls["enabled"]!["description"] = "False keeps the effect in the chain but bypasses it.";
        controls["locked"]!["default"] = false;
        controls["locked"]!["description"] = "True preserves this setting during randomization.";
        controls["speed"]!["minimum"] = 0;
        controls["speed"]!["maximum"] = 200;
        controls["speed"]!["multipleOf"] = SoundRange.Step;
        controls["speed"]!["description"] = "Only tune and vibrato. Speed in percent, default 35.";
        controls["key"]!["minimum"] = -1;
        controls["key"]!["maximum"] = 23;
        controls["key"]!["description"] = "Only tune and harmony. -1 for chromatic, 0 to 11 for C to B major and 12 to 23 for C to B minor in semitone steps.";
        var notes = controls["notes"]!;
        notes["description"] = "Only tune and harmony. Instead of key, select distinct allowed pitch classes from C (0) to B (11).";
        notes["minItems"] = 1;
        notes["maxItems"] = 12;
        notes["uniqueItems"] = true;
        notes["items"] = new JsonObject { ["type"]="integer", ["minimum"]=0, ["maximum"]=11 };
        item["not"] = JsonNode.Parse("""{"required":["notes","key"],"properties":{"notes":{"type":"array"},"key":{"type":"integer"}}}""");
        controls["bpm"]!["minimum"] = SoundTool.TempoRange.Min;
        controls["bpm"]!["maximum"] = SoundTool.TempoRange.Max;
        controls["bpm"]!["multipleOf"] = SoundRange.Step;
        controls["bpm"]!["default"] = 120;
        controls["beats"]!["description"] = "Beats per cycle or echo tap. Default 0.5 for pingpong and tremolo, 2 for autopan, 4 for phaser and flanger.";
        controls["mainsHz"]!["enum"] = new JsonArray(50,60,null);
        controls["mainsHz"]!["default"] = 50;
        var ranges = new JsonArray();
        foreach (var group in SoundTool.All.GroupBy(t => (t.Min, t.Max, t.Step, Speed: t.Id is "tune" or "vibrato",
            Key: t.Id is "tune" or "harmony", t.Rhythmic, Delay: t.Id == "pingpong", Hum: t.Id == "hum"))) {
            var props = new JsonObject {
                ["id"] = new JsonObject { ["enum"] = new JsonArray(group.Select(t => (JsonNode?)JsonValue.Create(t.Id)).ToArray()) },
                ["value"] = new JsonObject { ["minimum"] = group.Key.Min, ["maximum"] = group.Key.Max, ["multipleOf"] = group.Key.Step }
            };
            if (!group.Key.Speed) props["speed"] = new JsonObject { ["type"] = "null" };
            else props["speed"] = new JsonObject { ["maximum"] = group.First().SpeedRange.Max };
            if (!group.Key.Key) {
                props["key"] = new JsonObject { ["type"] = "null" };
                props["notes"] = new JsonObject { ["type"] = "null" };
            }
            if (!group.Key.Hum) props["mainsHz"] = new JsonObject { ["type"] = "null" };
            if (!group.Key.Rhythmic) {
                props["bpm"] = new JsonObject { ["type"] = "null" };
                props["beats"] = new JsonObject { ["type"] = "null" };
            } else {
                var periods = new JsonArray(group.First().Periods.Select(b => (JsonNode?)JsonValue.Create(b)).ToArray());
                periods.Add((JsonNode?)null);
                props["beats"] = new JsonObject { ["enum"] = periods };
            }
            ranges.Add(new JsonObject { ["properties"] = props });
        }
        item["oneOf"] = ranges;
    }
}
