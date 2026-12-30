using System.IO;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

/// <summary>Shot-local vocal cues for the writer. Lyric anchors mark starts only and cannot establish silence.</summary>
internal sealed record SongClipVocalDirection(string Instruction, bool Instrumental = false)
{
    internal const string Rules = """
        performerVisible describes who is in frame. A performer can be silent, even in the opening close-up.
        Follow each vocalDirection over general performance wishes, the singer's role and adjacent shots.
        During instrumental passages describe silent acting with gently closed lips, eyes, hands or movement.
        Never direct singing, speech, mouthing or a lip close-up there. During actual vocals, keep a singing
        performer's mouth visible and in focus. Respect sustained sounds across cuts. For a partial phrase
        describe the change of action in order, without printing timecodes. Keep cutaways performer-free.
        """;

    internal const string ScoreRules = """
        The song's vocal timing describes sound. It does not choose framing or who appears.
        For a rear view, an insert, an occluded face or an off-screen voice, keep that view even
        during vocals. Only animate singing to the audio when the shot calls for a visible singer.
        During instrumental passages describe silent action. Do not add a cut to the performer.
        """;

    // Only the local offsets actually shown to the writer count as timing evidence.
    internal string[] ScoreCues { get; private init; } = [];

    internal string ScoreInstruction => Instrumental
        ? "Instrumental throughout. Keep the directed action silent."
        : Instruction.Replace("Lips gently closed until then.", "Instrumental until then.", StringComparison.Ordinal)
            .Replace("Lips gently closed outside these intervals.", "Instrumental elsewhere.", StringComparison.Ordinal);

    // The score editor records the difference on a fresh draft. Never turn a blocked
    // view into eye contact or apply this to an accepted scene.
    internal string CheckScoreDraft(int index, string prompt, bool retry)
    {
        if (!Instrumental || UncertainVocal.IsMatch(prompt) || !ScoreSinging.IsMatch(prompt)) return prompt;
        if (retry) return ScoreSinging.Replace(prompt, "listens quietly");
        var error = SongClipPlannerIssue.Error(SongClipPlannerRule.VocalConflict, index);
        error.Data[SongClipPlannerRecovery.RepairInstruction] =
            $"Shot {index} is instrumental throughout. Describe silent action. Keep the directed framing and subjects.";
        throw error;
    }

    private const string SilentAction = "Instrumental throughout. From the first frame to the last the performer listens in silence, lips gently closed and still. Expression comes through the eyes, posture and gestures.";
    private const double Epsilon = .000001;
    private static readonly SongClipVocalDirection Silent = new(SilentAction, true);
    private static readonly SongClipVocalDirection Unknown = new(
        "Vocal timing uncertain. Do not prescribe continuous singing. Follow only audible vocals, otherwise use silent acting.");
    private static readonly SongClipVocalDirection Vocal = new(
        "Vocal throughout. If the performer is singing on screen, follow the audible phrase including held notes.");

    internal static SongClipVocalDirection For(SongClipLyricSource source, SongClipMontageSlot slot)
    {
        if (source.Timings.Length == 0) return Unknown;
        var ranges = new List<(double Start, double End)>();
        foreach (var cue in source.Timings)
        {
            if (cue.StartSeconds >= slot.EndSeconds - Epsilon) break;
            // Start-only LRC does not establish when the voice stops.
            if (cue.EndSeconds is not { } end)
            {
                if (source.PartialLyricTiming || cue.StartSeconds <= slot.StartSeconds + Epsilon || ranges.Count != 0) return Unknown;
                var entry = Seconds(cue.StartSeconds - slot.StartSeconds);
                return new($"First vocal cue at {entry}s into the shot. Lips gently closed until then. Follow the audible voice thereafter.")
                    { ScoreCues = [entry] };
            }
            if (end <= slot.StartSeconds + Epsilon) continue;
            var start = Math.Max(0, cue.StartSeconds - slot.StartSeconds);
            var stop = Math.Min(end, slot.EndSeconds) - slot.StartSeconds;
            if (ranges.Count > 0 && start <= ranges[^1].End + Epsilon)
                ranges[^1] = (ranges[^1].Start, Math.Max(stop, ranges[^1].End));
            else ranges.Add((start, stop));
        }
        if (ranges.Count == 0) return source.PartialLyricTiming ? Unknown : Silent;
        if (ranges.Count == 1 && ranges[0].Start <= Epsilon && ranges[0].End >= slot.DurationSeconds - Epsilon)
            return Vocal;

        var intervals = string.Join(", ", ranges.Select(r => $"{Seconds(r.Start)}-{Seconds(r.End)}s"));
        var instruction = source.PartialLyricTiming
            ? $"Known vocals at {intervals} from the start of this shot. Other vocals may be unmarked. Follow the audible voice throughout the shot."
            : $"Vocal only at {intervals} from the start of this shot. Follow the audible voice there. Lips gently closed outside these intervals.";
        return new(instruction)
        {
            ScoreCues = ranges.SelectMany(r => new[] { r.Start, r.End })
                .Where(t => t > Epsilon && t < slot.DurationSeconds - Epsilon).Select(Seconds).Distinct().ToArray()
        };
    }

    private static string Seconds(double value) => FormattableString.Invariant($"{value:0.###}");

    // Ask the writer to restage a conflicting shot before accepting it. Never re-run this check
    // when validating a saved script, a user's manual revision, or a suspended job.
    internal string CheckDraft(int index, string prompt, bool retry)
    {
        if (!Instrumental || !Singing.IsMatch(prompt)) return prompt;
        if (retry) return QuietAction(prompt);
        var error = SongClipPlannerIssue.Error(SongClipPlannerRule.VocalConflict, index);
        error.Data[SongClipPlannerRecovery.RepairInstruction] =
            $"Shot {index} is instrumental throughout. Replace vocal actions with silent acting, lips gently closed. Preserve the subject and setting.";
        throw error;
    }

    // Narrow fallback for explicit English performance verbs. A singer's identity, playing an
    // instrument, negative directions and a naturally closed mouth are all legitimate here.
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string Phrase = @"\s+(?:(?:a|the|her|his|their)\s+)?(?:(?:opening|closing|first|last|final|next)\s+)?(?:verse|chorus|lyrics|song|words|line|phrase|note)";
    // Limit automatic changes to explicit positive actions. "A singing bird",
    // quoted lyrics, a hypothetical performance and a voice-over are not evidence.
    private static readonly Regex UncertainVocal = new(
        @"\b(?:no|not|never|without|avoid\w*|might|could|would|if|seems?|off[- ]?(?:screen|camera)|voice[- ]?over|birds?)\b|[""“”«»]",
        Options, TimeSpan.FromMilliseconds(100));
    private static readonly Regex ScoreSinging = new(
        @"\b(?:sings|lip[- ]?syncs)(?:" + Phrase + @")?(?=$|[.,;!?]|\s+(?:and|as|while|by|in|on|at|under|beside|near|behind|against|with|from)\b)",
        Options, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Singing = new(
        @"(?<!\b(?:no|not|never|without|avoid|avoids|stops?|stopped|doesn't|don't|isn't|refrains from)\s)" +
        @"\b(?:(?<verb>sing(?:s|ing)?|lip[- ]?sync(?:s|ing)?)(?!\s+birds?\b)(?:" + Phrase + @")?" +
        @"|(?<verb>perform(?:s|ing)?|mouth(?:s|ing)?|articulat(?:e|es|ing)|deliver(?:s|ing)?)" + Phrase +
        @"|(?<verb>lets?)" + Phrase + @"\s+trail off)\b(?<direct>\s+directly\b)?", Options, TimeSpan.FromMilliseconds(100));
    private static readonly Regex LipFocus = new(
        @"\b(?:mouth|lips)(?=\s+(?:(?:clearly |fully )?visible|centered|in (?:sharp )?focus)\b)" +
        @"|(?<=\btowards? (?:her|his|their) )lips\b", Options, TimeSpan.FromMilliseconds(100));

    private static string QuietAction(string prompt)
    {
        var text = Singing.Replace(prompt, match =>
        {
            var verb = match.Groups["verb"].Value;
            var ending = verb.EndsWith("ing", StringComparison.OrdinalIgnoreCase) && !verb.Equals("sing", StringComparison.OrdinalIgnoreCase) ? "ing"
                : verb.EndsWith("s", StringComparison.OrdinalIgnoreCase) ? "s" : "";
            return match.Groups["direct"].Success ? $"look{ending} directly" : $"listen{ending} quietly";
        });
        return text == prompt ? text : LipFocus.Replace(text, "eyes");
    }

    // Derive the working copy from the final cut. A merge or a timing edit can change the vocal windows.
    internal static SongClipMontageShot ForRender(SongClipLyricSource source, SongClipMontageShot shot)
    {
        if (!shot.PerformerVisible) return shot;
        var direction = For(source, new(shot.Index, shot.StartSeconds, shot.StartSeconds + shot.DurationSeconds));
        // Time windows guide planning only. H3 receives the source audio and natural stage directions.
        return direction.Instrumental ? shot with { Prompt = SilentAction + " " + QuietAction(shot.Prompt) } : shot;
    }
}
