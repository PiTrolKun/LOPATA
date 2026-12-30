using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipVocalFrame
{
    internal sealed record Window(double Start, double? End, int[][] Voices, bool Chorus);

    internal sealed class Shot(SongClipMontageSlot slot, LightVocalPolicy policy, Window[] windows)
    {
        private readonly int[][] _voices = windows.SelectMany(w => w.Voices).DistinctBy(v => v[0]).ToArray();
        private readonly bool _closer = windows.Any(w => w.Chorus);
        private readonly bool _behind = policy.Placement == "background";
        private static readonly Regex Placed = new(@"\b(?:left|right|cent(?:er|re)(?:ed|d)?|split[- ]screen)\b", Options);
        private static readonly Regex Concealed = new(
            @"\b(?:no (?:visible )?(?:singer|vocalist|performer)|performer-free|(?:lips|face|mouth)\s+(?:is |are |remain[s]? |stay[s]? )?(?:shut|hidden|occluded|obscured|covered|unseen|out of (?:focus|frame))|(?:singer|vocalist|performer)\s+(?:is |stays |remains )?(?:absent|unseen|hidden|invisible|out of (?:focus|frame)))\b",
            Options);

        internal object Requirement => new
        {
            instruction = "This is a binding shot requirement. Keep the assigned singers visible with unobstructed faces and lips. "
                + "Select one portrait per listed identity. Keep other actors and the story action. "
                + "The host supplies the exact vocal windows. Do not prescribe singing throughout the shot.",
            placement = policy.Placement, closer = _closer, alternatePicturesPerVoice = _voices
        };

        private static string Subject(int number) => FormattableString.Invariant($"<Subject {number}>");
        private static int Choose(int[] group, int[] selected) => group.FirstOrDefault(selected.Contains, group[0]);
        private static string Subjects(int[][] voices, int[] selected) =>
            string.Join(" and ", voices.Select(v => Choose(v, selected)).Distinct().Select(Subject));

        private string Camera(int[] selected)
        {
            var people = Subjects(_voices, selected);
            if (_closer) return _behind
                ? $"Frame {people} closer through the foreground action, keeping the singer in the background with face and lips in focus."
                : $"Bring {people} closer, with face and lips in focus and the story action visible in depth.";
            return _behind
                ? $"Keep {people} visible in the background with face and lips in deep focus during vocals."
                : $"Keep {people} in the frame with face and lips clearly visible during vocals.";
        }

        // The planner owns the draft only. Do not select or substitute a new portrait
        // when a user is editing text on an existing shot.
        internal void Stage(JsonObject row, string prompt, bool edit)
        {
            if (Contradicts(prompt)) throw Error(slot, "Conflict", retry: true);
            if (edit || row["referenceIndices"] is not JsonArray list || row["performerVisible"] is not JsonValue flag
                || !flag.TryGetValue<bool>(out _) || row["shotSize"] is not JsonValue size
                || !size.TryGetValue<string>(out var framing) || !SongClipMontageProtocol.ShotSizes.Contains(framing)) return;
            var selected = list.Deserialize<int[]>()!;
            if (!selected.SequenceEqual(selected.Distinct().Order())) return;
            var images = selected.Concat(_voices.Select(group => Choose(group, selected))).Distinct().Order().ToArray();
            if (images.Length > SongClipReferences.MaximumCount) throw Error(slot, "NoRoom");
            row["referenceIndices"] = JsonSerializer.SerializeToNode(images);
            row["performerVisible"] = true;
            if (_closer) row["shotSize"] = "close_up";
            else if (_behind && framing == "close_up") row["shotSize"] = "medium";
            // Put live performance in the action itself. A camera note at the end of
            // a long action often turns the singer into a last-second entrance.
            var people = Subjects(_voices, images);
            // A pan following the story actor can lose a background singer. Anchor
            // the two together only for a sustained phrase without a blocking cue.
            if (_behind && _voices.Length == 1 && images.Length == 2 &&
                windows is [{ Start: < .5, End: double end }] && end >= slot.DurationSeconds - .5 &&
                end - windows[0].Start >= slot.DurationSeconds * .8 && !Placed.IsMatch(prompt) &&
                SongClipSubjectVariants.Markers().Matches(prompt).Select(SongClipSubjectVariants.SourceIndex)
                    .Distinct().ToArray() is [var actor] && images.Contains(actor) && !_voices[0].Contains(actor))
            {
                row["prompt"] = $"A continuous two-plane composition keeps {people} visible in the background throughout the camera movement. "
                    + "Behind the action, the singer stays anchored on the right third, chest up at natural scale, facing the lens. "
                    + "The camera tracks both planes together, keeping the singer's moving lips clearly in focus from the first sung syllable to the last. "
                    + $"The story plays out simultaneously on the left in the foreground. {prompt} "
                    + $"The shot holds both subjects together until the last frame. {people} sings on the right through the last syllable as the foreground action continues on the left.";
                return;
            }
            var entrance = windows[0].Start < .5 ? "From the opening frame" : "As the vocals begin";
            var placement = _behind ? " in the background, clearly visible beyond the foreground action" : " in the frame";
            var performance = _voices.Length == 1
                ? $"{people} faces the camera{placement} and sings along with the audible phrases."
                : $"{people} face the camera{placement} and sing only their own audible phrases.";
            row["prompt"] = $"{entrance}, {performance} {Camera(images)} {prompt}";
        }

        private bool Contradicts(string prompt) => SongClipScoreRender.HidesMouth(prompt) || Concealed.IsMatch(prompt);

        internal void Check(SongClipMontageShot shot)
        {
            if (!shot.PerformerVisible || _voices.Any(v => !v.Any(shot.ReferenceIndices.Contains))
                || Contradicts(shot.Prompt)) throw Error(slot, "Conflict");
            var variantsOnly = SongClipSubjectVariants.Portrayals(shot.Prompt)
                .Where(x => !x.IncludesOriginal).Select(x => x.Source).ToHashSet();
            if (_voices.Any(group => variantsOnly.Contains(Choose(group, shot.ReferenceIndices))))
                throw Error(slot, "Conflict");
        }

        // Render-only guidance. The compositor verifies these words in the final H3
        // request after local picture numbering. Moving a cut recomputes the offsets.
        internal string Command(SongClipMontageShot shot, bool resume)
        {
            if (!resume) Check(shot);
            return Camera(shot.ReferenceIndices) + " " + VoiceCommand(windows, shot.ReferenceIndices);
        }

        internal static string VoiceCommand(Window[] spans, int[] selected)
        {
            var cues = spans.Select(w =>
            {
                var span = w.End is { } end ? FormattableString.Invariant($"{w.Start:0.0000} to {end:0.0000} seconds")
                    : FormattableString.Invariant($"the phrase starting at {w.Start:0.0000} seconds");
                return span + " for " + Subjects(w.Voices, selected);
            });
            return "Follow the audible vocal only at " + string.Join(", ", cues)
                + ". Only the indicated vocalists sing during their own phrases. Match mouth articulation to the syllables.";
        }
    }
}
