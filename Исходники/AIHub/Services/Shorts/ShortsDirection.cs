using System.Text.RegularExpressions;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.Shorts;

// Keep the author's exact text in the project. Only a new description job uses this direction.
internal static partial class ShortsDirection
{
    private const string Cue = @"(?<!\p{L})(?:(?<voice>голос за кадром|закадровый голос|озвучка за кадром|диктор|voice[- ]?over|narrator)(?:\s+(?:говорит|произносит|says))?|говорит|скажет|сказал[аи]?|произноси[тм]|произнес[её]т|кричит|крикнет|шепчет|прошепчет|восклицает|отвечает|повторяет|says?|shouts?|whispers?|replies)(?!\p{L})";
    private const string Quoted = "[«“„\"](?<line>[^»“”\"]+)[»“”\"]";
    private const string Speaker = @"\(S[1-9][0-9]*\)";

    [GeneratedRegex(Speaker, RegexOptions.CultureInvariant, 100)]
    private static partial Regex SpeakerId();

    // The large generated matcher could spend the first 100 ms in JIT under render load.
    // Reuse the interpreted expression and keep the original per-match time limit.
    private static readonly Regex Spoken = new(@"<d>[^<]*</d>|(?<!не )(?<!not )(?:(?<id>" + Speaker + @")\s+)?(?:(?<modifier>дважды|twice)\s+)?(?<cue>" + Cue + @")(?:\s+(?<modifier>фразу|слова|по-русски|по-английски|вслух|дважды|twice|in Russian|in English))*\s*(?:(?<id>" + Speaker + @")\s*)?(?:[:—-]\s*)?(?:" + Quoted + @"|(?<=:\s)(?!<d>)(?<line>[^\r\n]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    [GeneratedRegex(@"<d>\s*\[[^\]\r\n]+\]\s*[^<]+</d>", RegexOptions.CultureInvariant, 100)]
    private static partial Regex Dialogue();

    // H3 has dedicated tokens for dialogue. Ordinary quotes alone also mark labels, names and signs.
    internal static string MarkSpeech(string prompt)
    {
        // A user may keep the tagged example and add a second speaker in ordinary quotes.
        var reserved = SpeakerId().Matches(prompt).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        int speaker = 0;
        return Spoken.Replace(prompt, match =>
        {
            if (match.Value.StartsWith("<d>", StringComparison.OrdinalIgnoreCase))
            {
                var literal = match.Value[3..^4];
                var tag = literal.TrimStart().StartsWith('[') ? "" : $"[{Language(literal)}] ";
                return "<d>" + tag + literal + "</d>";
            }
            var text = match.Groups["line"].Value.Trim();
            if (text.Length == 0) return match.Value;
            var narration = match.Groups["voice"].Success;
            var language = Language(text);
            var twice = match.Groups["modifier"].Captures.Any(c => c.Value.ToLowerInvariant() is "дважды" or "twice");
            var delivery = narration ? "says in an off-screen voiceover" : match.Groups["cue"].Value;
            var id = match.Groups["id"].Value;
            if (id.Length == 0)
            {
                do { id = $"(S{++speaker})"; } while (reserved.Contains(id));
            }
            var line = $"<d>[{language}] {text}</d>";
            return $"{id} {delivery} {line}" + (twice ? $" {id} {delivery} {line}" : "")
                + (narration ? " The on-screen character keeps their lips closed." : "");
        });
    }

    private static string Language(string text) =>
        text.Any(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё') ? "Russian" : "English";

    // Only the 24 GiB class and above use the longer context measured on the reference PC.
    // Avoid feeding the end of a spoken line back into another pass for a short meme.
    internal static bool LongPass(long videoBytes) => videoBytes >= 23L * 1024 * 1024 * 1024;
    internal static bool SingleSpokenShot(ShortsDraft draft, long videoBytes) =>
        !draft.FromSong && draft.Seconds is > 5 and <= 15 && LongPass(videoBytes)
        && Dialogue().IsMatch(MarkSpeech(draft.Prompt));

    private const string SceneSound = "\n\noverall_soundscape:\nQuiet location ambience with the synchronized sounds of the movement.\n\nnon_diegetic_music:\nN/A";
    private const string Continuation = "The action continues naturally. The same people react silently with their lips closed. Ambient movement in the same setting.";

    internal static string Compose(ShortsSceneText scene, bool continuation = false, string? soundscape = null)
    {
        var prefix = "integrated_multimodal_description:\n[Shot 1] ";
        if (scene.Roles.Length > 0)
        {
            var sources = scene.Roles.Select((role, i) => $"<Picture {i + 1}>: " +
                (string.IsNullOrWhiteSpace(role) ? "Visual reference for the scene." : role.Trim()));
            prefix = "subject_definitions:\n" + string.Join('\n', sources)
                + "\n\nsummary:\n[reference generation] One continuous vertical shot."
                + "\n\nretention_analysis:\nPreserve identities. Poses, actions and clothing follow the scene. Different pictures can show the same subject."
                + "\n\ndetailed_description:\nA realistic vertical video. [Shot 1] ";
        }
        return prefix + (continuation ? Continuation : scene.Action) + (soundscape is null
            ? SceneSound : "\n\noverall_soundscape:\n" + soundscape + "\n\nnon_diegetic_music:\nN/A");
    }

    internal static VideoH3Item[] Plan(string id, ShortsDraft draft, string[] images, int roll, int passSeconds = 5,
        ShortsSceneText? scene = null)
    {
        scene ??= ShortsSceneText.From(draft);
        var speech = Dialogue().IsMatch(scene.Action);
        var item = new VideoH3Item(id, id, Compose(scene), draft.Seconds, roll, images, [], [], "extend");

        // H3 rounds up to its frame grid. Never feed an already delivered line to an extension.
        var firstPass = VideoH3WorkspaceState.RawFrames(passSeconds) / (double)ShortsJob.Fps;
        if (!speech || draft.Seconds <= firstPass) return [item];
        var continuation = Compose(scene, continuation: true);
        return [item with { Seconds = firstPass },
                item with { Id = Guid.NewGuid().ToString("N"), Seconds = draft.Seconds - firstPass, Prompt = continuation }];
    }
}
