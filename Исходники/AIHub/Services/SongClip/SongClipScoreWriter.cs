using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

// One structured reply for the whole shot. Each action has its own required field.
// The writer can choose the staging, but cannot move the cut or reorder timed events.
internal sealed class SongClipScoreWriter(SongClipScoreContext score)
{
    private static readonly JsonSerializerOptions TextOptions = new(JsonSerializerDefaults.Web)
        { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private SongClipMontageShot[] _revisions = [];

    // When the user has replaced a source scene, its old inferred outcome is no longer proof.
    // Send the latest accepted text instead. Pending drafts never change the working story.
    internal static SongClipScoreWriter For(SongClipDirectionBoard.Prepared board, SongClipMontageSlot slot,
        SongClipMontageShot[]? revised = null)
    {
        var context = SongClipScoreMemory.For(board, slot);
        if (revised is not { Length: > 0 }) return new(context);
        var relevant = new HashSet<int>();
        bool Replaced(int frame)
        {
            var origin = revised.FirstOrDefault(s => frame > SongClipDirectionBoard.Snap(s.StartSeconds)
                && frame <= SongClipDirectionBoard.Snap(s.StartSeconds + s.DurationSeconds));
            if (origin is null) return false;
            relevant.Add(origin.Index);
            return true;
        }

        var effective = context with
        {
            State = context.State.Where(f => !Replaced(f.AtFrame)).ToArray(),
            Prior = context.Prior is { } prior && Replaced(prior.AtFrame) ? null : context.Prior
        };
        return new(effective)
        {
            _revisions = revised.Where(s => s.Index < slot.Index && (relevant.Contains(s.Index) || s.Index >= slot.Index - 2))
                .TakeLast(3).ToArray()
        };
    }

    internal const string Rules = """
        Read score.state as the last known facts at entry. A missing fact is unknown. Ref1 means the first
        reference identity, not a request to show it. Source and frame numbers are bookkeeping only.
        The current author direction, explicit edits and binding choices take priority over inferred facts.
        If a performer appears anywhere in the shot, even as a distant figure or seen from behind,
        set performerVisible=true and select their picture. This does not require singing or a close-up.
        For off-screen voice alone, omit the performer tag and photo and use performerVisible=false.
        Where revisedScenes are supplied, they replace older descriptions of those scenes and their outcomes.
        Where the song is ambiguous, choose a concrete, plausible staging within the brief. Do not invent
        a return to the initial state, a duplicate character, or a new object to bridge a gap.
        Use exactly one required prompt field per supplied score phase, in order. Write plain English sentences
        without headings or numbered paragraphs. Stage each action and its visible result. Describe meaningful
        physical contact, movement, and camera framing. Preserve occluded details without exposing them.
        This is ONE continuous shot. For continuation resume mid-action without restarting it. When completes
        is false, leave the action in progress. Never output phase labels, internal keys or timecodes in prose.
        The host inserts all timing. Do not copy vocal offsets, timestamps, or earlier camera directions.
        Use one to three concise sentences per phase, usually 25 to 70 words. Avoid repeating actions and
        background details. Close each field immediately after its last sentence. Never pad it with quotes.
        """;

    internal SongClipScoreContext Score => score;
    private static string Field(int i) => $"phase{i + 1}";

    internal string Input(string body)
    {
        var root = JsonNode.Parse(body)!.AsObject();
        root["score"] = JsonSerializer.SerializeToNode(score, TextOptions);
        if (_revisions.Length > 0)
            root["revisedScenes"] = JsonSerializer.SerializeToNode(_revisions, TextOptions);
        // Accepted shots contain timing inserted by Assemble. Do not teach the model to
        // reproduce those cues in a later shot. Keep the saved and rendered texts intact.
        foreach (var key in new[] { "acceptedPreviousShots", "context", "revisedScenes" })
            if (root[key] is JsonArray shots)
                foreach (var shot in shots) WithoutLocalCues(shot);
        WithoutLocalCues(root["target"]);
        return root.ToJsonString(TextOptions);

        static void WithoutLocalCues(JsonNode? shot)
        {
            if (shot is JsonObject row && row["prompt"] is JsonValue prompt && prompt.TryGetValue<string>(out var text))
                row["prompt"] = LocalCue.Replace(SongClipGeneratedProse.WithoutQuoteTail(text), "Then, ");
        }
    }

    internal object Schema(object schema, bool edit = false)
    {
        var result = JsonSerializer.SerializeToNode(schema)!;
        var properties = result["json_schema"]!["schema"]!["properties"]!;
        if (!edit) properties = properties["shots"]!["items"]!["properties"]!;
        var fields = new JsonObject();
        for (int i = 0; i < score.Phases.Length; ++i)
            fields[Field(i)] = new JsonObject { ["type"] = "string", ["minLength"] = 20,
                ["maxLength"] = Math.Clamp(4800 / score.Phases.Length, 240, 960) };
        properties["prompt"] = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = fields, ["required"] = JsonSerializer.SerializeToNode(fields.Select(p => p.Key).ToArray())
        };
        return result;
    }

    internal string Assemble(string raw, bool edit = false, SongClipVocalDirection? vocals = null)
    {
        try
        {
            var root = JsonNode.Parse(raw, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject;
            if (root is null) throw BadPhase();
            var row = edit ? root : root["shots"] is JsonArray { Count: 1 } shots ? shots[0] as JsonObject : null;
            if (row?["prompt"] is not JsonObject fields || fields.Count != score.Phases.Length) throw BadPhase();
            var parts = new List<string>();
            for (int i = 0; i < score.Phases.Length; ++i)
            {
                if (fields[Field(i)] is not JsonValue text || !text.TryGetValue<string>(out var value)
                    || value is null) throw BadPhase();
                value = CheckCues(SongClipGeneratedProse.Phase(value, i, score.Phases.Length), i, vocals);
                if (i > 0) value = CueText(PhaseStart(i)) + value;
                if (i + 1 < score.Phases.Length && !".!?…".Contains(value[^1])) value += ".";
                parts.Add(value);
            }
            row["prompt"] = string.Join(" ", parts);
            return root.ToJsonString(TextOptions);
        }
        catch (JsonException) { throw BadPhase(); }
        catch (ArgumentException) { throw BadPhase(); }
    }

    private static readonly Regex LocalCue = new(
        @"\bat\s+(?<time>\d{1,5}(?:[.,]\d{1,3})?)\s+seconds?\s+into\s+this\s+shot,\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private decimal PhaseStart(int i) => Math.Ceiling(score.Phases[i].Frame * 1000m / 24) / 1000;
    private static string CueText(decimal time) => FormattableString.Invariant($"At {time:0.000} seconds into this shot, ");

    private string CheckCues(string text, int phase, SongClipVocalDirection? vocals)
    {
        var start = PhaseStart(phase);
        var stop = phase + 1 < score.Phases.Length ? PhaseStart(phase + 1) : decimal.MaxValue;
        var last = start;
        var prose = LocalCue.Replace(text, "");
        if (prose.Trim().Length < 20 || InternalCue.IsMatch(prose)) throw BadPhase();
        return LocalCue.Replace(text, match =>
        {
            var seconds = decimal.Parse(match.Groups["time"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            // The host will add this same phase prefix once below.
            if (match.Index == 0 && seconds == start) return "";
            if (seconds <= last || seconds >= stop ||
                vocals?.ScoreCues.Contains(seconds.ToString("0.###", CultureInfo.InvariantCulture)) != true)
                throw BadPhase();
            last = seconds;
            return CueText(seconds);
        });
    }

    private static readonly Regex InternalCue = new(
        @"\b(?:ref\d+|phase\s*\d+|at\s+\d+(?:[.,]\d+)?\s*(?:s|seconds?)|\d{1,2}:\d\d(?:\.\d+)?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static InvalidDataException BadPhase()
    {
        var error = new InvalidDataException(SongClipMontageProtocol.InvalidReply);
        error.Data[SongClipPlannerRecovery.RepairInstruction] =
            "Fill each required prompt field with distinct visual prose, at least 20 characters. Use only sentences inside each field. Omit headings, phase labels, timestamps and internal IDs.";
        return error;
    }
}
