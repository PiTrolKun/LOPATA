using System.IO;
using System.Text.RegularExpressions;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.Shorts;

// H3 samples 5 + 17*n frames and holds the tail of the previous shot in every extension.
// Keep each item within one sampling pass so its speech is never fed back to another pass.
internal sealed record ShortsPassPlan(int Seconds, double ClipSeconds, VideoH3Item[] Items)
{
    internal bool AllowActionTail { get; init; }
    private const int Fps = ShortsJob.Fps;
    private sealed record Slot(ShortsBeat Beat, int First, int End, int VoiceEnd);

    private sealed record Pass(int Start, int End, double Seconds);

    internal static ShortsPassPlan Build(ShortsScriptText source, ShortsScript script, VideoH3Item template,
        int? fixedSeconds, bool longPass, int overlap)
    {
        var natural = script.Beats.Sum(b => b.Seconds);
        if (!double.IsFinite(natural) || natural <= 0) throw ShortsScript.Invalid();
        if (fixedSeconds is null && natural > ShortsJob.MaximumSeconds)
            throw new InvalidDataException("Shorts.ScriptTooLong");
        var seconds = fixedSeconds ?? Math.Max(1, (int)Math.Ceiling(natural - 1e-8));
        if (seconds is < 1 or > ShortsJob.MaximumSeconds) throw new InvalidDataException("Shorts.InvalidDuration");
        var frames = seconds * Fps;
        var slots = Place(script, frames, natural);
        var lines = slots.Where(s => s.Beat.LineId.Length > 0).ToArray();
        var passes = new List<Pass>();
        var minimum = VideoH3WorkspaceState.RawFrames(5);
        var extension = minimum - overlap;
        var cursor = 0;
        // A quiet interval can be between two speakers or after the final line.
        // Leave the native minimum both for it and for the next speaker. A very
        // short opening line shares its first pass with some of the action.
        for (var n = 0; n < lines.Length; n++)
        {
            var speechEnd = lines[n].VoiceEnd;
            var cut = Math.Max(speechEnd, cursor + (cursor == 0 ? minimum : extension));
            var resume = n + 1 == lines.Length ? frames : Math.Min(lines[n + 1].First, frames - extension);
            if (resume - cut < extension) continue;
            AddPasses(passes, slots, cursor, cut, longPass, overlap);
            if (cut == speechEnd)
            {
                // Use spare grid frames for the last syllable. Never drop an
                // action or borrow any frames from the following speaker.
                var last = passes[^1];
                var spare = VideoH3WorkspaceState.RawFrames(last.Seconds) - (last.Start == 0 ? 0 : overlap) - (cut - last.Start);
                var pad = Math.Min(Math.Min(spare, Fps / 2), resume - cut - extension);
                var following = slots.FindIndex(s => s.First == cut);
                if (following >= 0)
                {
                    var next = slots[following];
                    pad = Math.Min(pad, next.End - next.First - 1);
                    slots[following] = next with { First = next.First + pad };
                }
                cut += pad;
                passes[^1] = last with { End = cut };
            }
            AddPasses(passes, slots, cut, resume, longPass, overlap);
            cursor = resume;
        }
        if (cursor < frames) AddPasses(passes, slots, cursor, frames, longPass, overlap);

        bool HasSpeech(Pass p) => lines.Any(s => s.First < p.End && s.VoiceEnd > p.Start);
        var clip = passes.Max(p => p.Seconds);
        List<VideoH3Item> items = [];
        var offsets = new Dictionary<string, int>();
        var previousSpeech = false;
        foreach (var pass in passes)
        {
            var (start, end, secondsPerPass) = pass;
            var next = items.Count + 1;
            var lastInPass = lines.LastOrDefault(s => s.First < end && s.VoiceEnd > start);
            var endsHere = lastInPass is not null && lastInPass.VoiceEnd <= end &&
                (lastInPass == lines[^1] || next < passes.Count && !HasSpeech(passes[next]));
            var spoken = false;
            var parts = new List<string>();
            foreach (var slot in slots.Where(s => s.First < end && s.End > start))
            {
                var b = slot.Beat;
                var first = slot.First >= start;
                if (first) parts.Add(b.Action);
                else if (b.MotionSeconds > 0)
                    // The original action can contain "says" or "whispers". Do not reissue that
                    // instruction once its words have ended, even if the movement is longer.
                    parts.Add(b.LineId.Length > 0 && slot.VoiceEnd <= start
                        ? "The same physical movement continues smoothly in silence."
                        : "Continue the ongoing movement smoothly. " + b.Action);
                if (b.TextId.Length > 0)
                    parts.Add($"Visible lettering {b.Surface.TrimEnd('.')}: \"{source.Fragments[b.TextId].Text}\".");
                if (b.LineId.Length > 0 && slot.VoiceEnd > start)
                {
                    var line = source.Fragments[b.LineId];
                    var from = offsets.GetValueOrDefault(b.LineId);
                    var upto = end >= slot.VoiceEnd ? line.Text.Length :
                        WordBoundary(line.Text, from, (end - slot.First) / (double)(slot.VoiceEnd - slot.First), b.Rate);
                    if (upto > from)
                    {
                        spoken = true;
                        if (from > 0) parts.Add("In the same voice:");
                        parts.Add(line.Dialogue(b.Speaker, line.Text[from..upto].Trim()));
                        if (endsHere && slot == lastInPass && upto == line.Text.Length)
                            parts.Add("The voice stops here. Only the sounds of the scene remain.");
                        offsets[b.LineId] = upto;
                    }
                }
                if (b.Sound.Length > 0 && slot.End <= end) parts.Add("Sound: " + b.Sound);
            }
            if (parts.Count == 0) parts.Add("Hold the final composition with natural ambient motion.");
            var release = previousSpeech && !spoken;
            previousSpeech = spoken;
            var soundscape = !spoken && offsets.Count > 0
                ? "Unbroken low location ambience, only the sounds of the visible actions and the specified effects. Everyone remains silent. No added soundtrack."
                : endsHere && spoken
                    ? "The written dialogue is spoken once. After the last word only ambience and sound effects remain."
                    : null;
            var prompt = ShortsDirection.Compose(new(string.Join(" ", parts), script.Roles), soundscape: soundscape);
            items.Add(template with
            {
                Id = start == 0 ? template.Id : Guid.NewGuid().ToString("N"),
                Seconds = (end - start) / (double)Fps, Prompt = prompt,
                // The native timeline interprets zero as the full video window. One frame
                // keeps the seam without replaying the previous 39 frames of dialogue.
                Window = release || secondsPerPass != clip ? new(secondsPerPass, release ? 1 : null) : null
            });
        }
        if (source.Fragments.Any(p => !p.Key.StartsWith('T') && offsets.GetValueOrDefault(p.Key) != p.Value.Text.Length))
            throw ShortsScript.Invalid();
        // A short final action may share H3's last pass with the end of a line.
        // In that case only a separate, explicitly scored action may extend the cut.
        var closingSound = script.Beats[^1] is { LineId.Length: 0, Sound.Length: > 0 };
        return new(seconds, clip, [.. items])
        {
            AllowActionTail = fixedSeconds is null && lines.Length > 0 && (!previousSpeech || closingSound)
        };
    }

    private static void AddPasses(List<Pass> passes, List<Slot> slots, int start, int end,
        bool longPass, int overlap)
    {
        var limit = longPass ? 15 : 5;
        var capacity = VideoH3WorkspaceState.RawFrames(limit) - overlap;
        var needed = end - start - (start == 0 ? overlap : 0);
        var count = Math.Max(1, (int)Math.Ceiling(needed / (double)capacity));
        var clip = Math.Clamp((needed / (double)count + overlap) / Fps, 5, limit);
        var raw = VideoH3WorkspaceState.RawFrames(clip);
        for (var left = count - 1; left >= 0; left--)
        {
            // A line just beyond the grid (e.g. 124 + 85 + 1 frames) must
            // not leave one frame for the last word. Share the remaining
            // time, reserving at least half an extension whenever possible.
            var reserve = Math.Min((end - start) / (left + 1), (raw - overlap) / 2);
            var high = Math.Min(end - left * reserve, start + raw - (start == 0 ? 0 : overlap));
            var low = Math.Max(start + Math.Max(2, reserve), end - left * (raw - overlap));
            var cut = left == 0 ? end : Cut(slots, low, high);
            if (cut < low || cut > high) throw ShortsScript.Invalid();
            passes.Add(new(start, cut, clip));
            start = cut;
        }
    }

    private static List<Slot> Place(ShortsScript script, int frames, double natural)
    {
        var speech = script.Beats.Sum(b => b.SpeechSeconds);
        var available = frames / (double)Fps - speech;
        if (available < -1e-8) throw new InvalidDataException("Shorts.ScriptTooShort");
        // Preserve the spoken time even when the user has selected a manual duration.
        var scale = natural > speech ? Math.Min(1, available / (natural - speech)) : 1;
        var elapsed = 0d;
        var first = 0;
        List<Slot> slots = [];
        foreach (var beat in script.Beats)
        {
            var voiceEnd = (int)Math.Round((elapsed + beat.SpeechSeconds) * Fps, MidpointRounding.AwayFromZero);
            elapsed += beat.SpeechSeconds + (beat.Seconds - beat.SpeechSeconds) * scale;
            var end = (int)Math.Round(elapsed * Fps, MidpointRounding.AwayFromZero);
            if (end <= first || beat.LineId.Length > 0 && voiceEnd <= first)
                throw new InvalidDataException("Shorts.ScriptTooShort");
            slots.Add(new(beat, first, end, voiceEnd));
            first = end;
        }
        return slots;
    }

    private static int Cut(List<Slot> slots, int low, int high)
    {
        var ideal = (low + high) / 2;
        // If a line spans several passes, keep the full speech budget until a natural
        // break fits. Cutting each pass in the middle of its slack can orphan the last word.
        var speaking = slots.Any(s => s.First < high && high < s.VoiceEnd);
        return slots.SelectMany(s => new[] { s.End, s.VoiceEnd }).Where(x => x >= low && x <= high)
            .OrderBy(x => Math.Abs(x - ideal)).DefaultIfEmpty(speaking ? high : ideal).First();
    }

    // Only split a long utterance on word boundaries. Prefer nearby clause endings.
    private static int WordBoundary(string text, int from, double fraction, double rate)
    {
        if (from >= text.Length) return from;
        // Prefer breathing points close to the estimated speaking time. A long word
        // or a number should not push the next sentence into a much shorter pass.
        var words = Regex.Matches(text, @"\S+");
        if (words.Count == 1) return fraction >= .5 ? text.Length : from;
        var weights = new double[words.Count];
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i].Value;
            var syllables = Regex.Matches(word, "[аеёиоуыэюя]", RegexOptions.IgnoreCase).Count;
            var pause = ".?!…".Contains(word[^1]) ? .18 : 0;
            weights[i] = Math.Max(1 / 2.8, syllables / 5.5) + pause + (i == 0 ? 0 : weights[i - 1]);
        }
        var target = fraction * weights[^1];
        var best = double.PositiveInfinity;
        var cut = from;
        for (var i = 0; i < words.Count - 1; i++)
        {
            var boundary = words[i + 1].Index;
            if (boundary <= from || words[i].Index < from) continue;
            var last = words[i].Value[^1];
            var bonus = ".?!…".Contains(last) ? .55 : ",;:".Contains(last) ? .25 : 0;
            var score = Math.Abs(weights[i] - target) / rate - bonus;
            if (score >= best) continue;
            best = score;
            cut = boundary;
        }
        return cut;
    }
}
