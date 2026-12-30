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
    private SongClipVocalFrame.Shot? _vocal;

    // When the user has replaced a source scene, its old inferred outcome is no longer proof.
    // Send the latest accepted text instead. Pending drafts never change the working story.
    internal static SongClipScoreWriter For(SongClipDirectionBoard.Prepared board, SongClipMontageSlot slot,
        SongClipMontageShot[]? revised = null, SongClipAttempt? attempt = null)
    {
        var context = SongClipScoreMemory.For(board, slot);
        var vocal = attempt == null ? null : SongClipVocalFrame.Create(attempt, board.VocalPolicy)?.At(slot);
        if (revised is not { Length: > 0 }) return new(context) { _vocal = vocal };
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
            _vocal = vocal,
            // Every discarded fact must have its approved replacement, even after several edits.
            _revisions = revised.Where(s => s.Index < slot.Index && (relevant.Contains(s.Index) || s.Index >= slot.Index - 2))
                .OrderBy(s => s.Index).ToArray()
        };
    }

    internal const string Rules = """
        Read score.state as the last known facts at entry. A missing fact is unknown. Ref1 means the first
        picture identity, not a request to show it. Multiple pictures may share an identity. A group
        photo is one picture even when it contains several people. Never repurpose a picture as another
        character. Resolve sameEntityAsPicture before interpreting state. A newer accepted action or
        explicit return overrides an older inconsistent fact. Use the end of the last accepted shot as
        the starting view. Do not replay its outcome at a technical cut, even if a continuing action
        names the same endpoint. An intentional flashback or repetition in the brief is allowed.
        Source and frame numbers are bookkeeping only.
        The current author direction, explicit edits and binding choices take priority over inferred facts.
        If a performer appears anywhere in the shot, even as a distant figure or seen from behind,
        set performerVisible=true and select their picture. This does not require singing or a close-up.
        For off-screen voice alone, omit the performer tag and photo and use performerVisible=false.
        A visibleVocalists requirement from the author overrides that option. In those shots keep the
        identified singer visible alongside the story action, with an unobstructed face and lips.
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
        var timeline = JsonSerializer.SerializeToNode(score, TextOptions)!;
        // The schedule describes the full move, which can span several camera cuts.
        // Mark its unfinished phases without guessing which part of arbitrary prose is an outcome.
        for (int i = 0; i < score.Phases.Length; ++i)
        {
            var phase = score.Phases[i];
            if (!phase.Completes)
                timeline["phases"]![i]!["staging"] = "Show only the ongoing movement. Its endpoint belongs to a later shot.";
            else if (phase.Continuation)
                timeline["phases"]![i]!["staging"] = "Continue from the previous ending. Show only what remains to happen.";
        }
        if (root["slots"] is JsonArray { Count: 1 } slots
            && slots[0]?["approvedScene"]?["action"] is JsonArray actions && actions.Count == score.Phases.Length)
        {
            // The board describes the whole move. It isn't a second instruction to finish
            // that move on BOTH sides of a technical cut. Only change the transient request.
            for (var i = 0; i < score.Phases.Length; ++i)
            {
                var phase = score.Phases[i];
                if (!phase.Continuation && !phase.PendingPictureChange) continue;
                var field = timeline["phases"]![i]!;
                if (phase.Continuation && root["acceptedPreviousShots"] is JsonArray { Count: > 0 } previous
                    && previous[^1]?["prompt"] is JsonValue prompt && prompt.TryGetValue<string>(out var text))
                {
                    var ending = LocalCue.Split(SongClipGeneratedProse.WithoutQuoteTail(text))[^1].Trim();
                    if (ending.Length != 0)
                    {
                        if (timeline.AsObject().Remove("prior", out var prior))
                            timeline["earlierPlannedOutcome"] = prior;
                        timeline["motionAcrossCut"] = phase.Action;
                        field["startFrom"] = ending;
                        timeline["entry"] = JsonSerializer.SerializeToNode(new
                        {
                            rule = "Before writing, fix the FIRST FRAME from startFrom alone. Use its last visible state even if the earlier plan disagrees. "
                                + "Begin phase 1 by showing this state. Then perform only what remains. Choose photos over the entire shot. "
                                + "If any part of an original performer is visible at entry, even a hand or face about to disappear, select their picture and set performerVisible=true. "
                                + "If already gone, show only the aftermath without their tag or picture. Never reverse a completed action unless the author explicitly requests a return."
                        }, TextOptions);
                    }
                }
                if (phase.Completes && (timeline["entry"] is null || string.IsNullOrWhiteSpace(phase.Result))) continue;
                string instruction = phase.Completes
                    ? "Keep the people, visible details and environment described at the end of startFrom. Show the start first. "
                        + "Reach the scheduled result only afterwards if it has not happened yet."
                    : phase.Continuation
                        ? "Continue only the middle of this movement from the last frame. Leave it unfinished at the cut."
                        : "Start this movement. Cut while it is still in progress, strictly before its final state.";
                if (!phase.Continuation || timeline["entry"] is null) field["motionAcrossCut"] = phase.Action;
                field["action"] = instruction;
                actions[i] = instruction;
            }
        }
        root["score"] = timeline;
        if (_vocal != null)
            root["visibleVocalists"] = JsonSerializer.SerializeToNode(_vocal.Requirement, TextOptions);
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
            if (root is null) throw BadPhase(SongClipPlannerRule.WrongType, field: SongClipPlannerField.Reply);
            var row = edit ? root : root["shots"] is JsonArray { Count: 1 } shots ? shots[0] as JsonObject : null;
            if (row is null) throw BadPhase(SongClipPlannerRule.PhaseStructure, field: SongClipPlannerField.Shots);
            if (row["prompt"] is not JsonObject fields || fields.Count != score.Phases.Length) throw BadPhase();
            var parts = new List<string>();
            for (int i = 0; i < score.Phases.Length; ++i)
            {
                if (fields[Field(i)] is not JsonValue text || !text.TryGetValue<string>(out var value)
                    || value is null) throw BadPhase(phase: i + 1);
                value = CheckCues(SongClipGeneratedProse.Phase(value, i, score.Phases.Length), i, vocals);
                if (i > 0) value = CueText(PhaseStart(i)) + value;
                if (i + 1 < score.Phases.Length && !".!?…".Contains(value[^1])) value += ".";
                parts.Add(value);
            }
            var prompt = string.Join(" ", parts);
            row["prompt"] = prompt;
            _vocal?.Stage(row, prompt, edit);
            return root.ToJsonString(TextOptions);
        }
        catch (JsonException) { throw BadPhase(SongClipPlannerRule.InvalidJson, field: SongClipPlannerField.Reply); }
        catch (ArgumentException) { throw BadPhase(SongClipPlannerRule.Schema, field: SongClipPlannerField.Reply); }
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
        if (prose.Trim().Length < 20) throw BadPhase(SongClipPlannerRule.TextLength, phase + 1);
        if (InternalCue.IsMatch(prose)) throw BadPhase(SongClipPlannerRule.PhaseCue, phase + 1);
        return LocalCue.Replace(text, match =>
        {
            var seconds = decimal.Parse(match.Groups["time"].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            // The host will add this same phase prefix once below.
            if (match.Index == 0 && seconds == start) return "";
            if (seconds <= last || seconds >= stop ||
                vocals?.ScoreCues.Contains(seconds.ToString("0.###", CultureInfo.InvariantCulture)) != true)
                throw BadPhase(SongClipPlannerRule.PhaseCue, phase + 1);
            last = seconds;
            return CueText(seconds);
        });
    }

    private static readonly Regex InternalCue = new(
        @"\b(?:ref\d+|phase\s*\d+|at\s+\d+(?:[.,]\d+)?\s*(?:s|seconds?)|\d{1,2}:\d\d(?:\.\d+)?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static InvalidDataException BadPhase(SongClipPlannerRule rule = SongClipPlannerRule.PhaseStructure,
        int? phase = null, SongClipPlannerField field = SongClipPlannerField.Prompt)
    {
        var error = SongClipPlannerIssue.Error(rule, field: field, phase: phase);
        error.Data[SongClipPlannerRecovery.RepairInstruction] =
            "Fill each required prompt field with distinct visual prose, at least 20 characters. Use only sentences inside each field. Omit headings, phase labels, timestamps and internal IDs.";
        return error;
    }
}
