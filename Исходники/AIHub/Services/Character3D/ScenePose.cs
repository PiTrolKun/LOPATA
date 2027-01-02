using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.Character3D;

// Projection of one actor in the target frame, never of the reference card or alternate views.
internal sealed record ScenePoseFacts(string View, bool HeadBetween, bool HeadBehind,
    bool HeadVisible, bool Inverted, bool TorsoHidden)
{
    internal static readonly ScenePoseFacts Unknown = new("unknown", false, false, false, false, false);
    internal bool CheckFace => HeadBetween && HeadBehind && HeadVisible && Inverted;
    internal string? Camera => View switch
    {
        "rear" => "Rear view of the figure.",
        "front" => "Front view of the figure.",
        "side" => "Side view of the figure.",
        _ => null
    };
}

internal sealed record ScenePoseAdvice(string Status, string? Hint, OutputModelUse? Advisor)
{
    [JsonIgnore]
    internal bool Valid => (Hint == null || ScenePose.SafeHint(Hint)) && Status switch
    {
        "gemma" => Hint != null && Advisor is { Id: VisualComponents.Gemma, Role: "character_3d/pose",
            Name.Length: > 0 and <= 256, Revision.Length: > 0 and <= 128 },
        "geometry" or "unavailable" or "uncertain" => Advisor == null,
        _ => false
    };
}

internal static class ScenePose
{
    // Match only the automatically generated preamble in frame-sketch.mjs, never free-form instructions.
    private static readonly Regex Opening = new(
        @"\ATurn only the sketch in image [12] into one realistic studio photograph of a single adult (?:wo)?man\. ");
    private static readonly Regex DefaultBend = new(
        @"\A(?:She|He) is standing bent (?:forward|backward) at the waist(?:, torso (?:folded down with the head below the hips|nearly horizontal))?\. (?=Match the silhouette,)");
    private static readonly Regex ShotLine = new(@"(?im)^[ \t*#-]*SHOT[ \t]*:[ \t*]*([^\r\n]+)");
    private static readonly Regex BodyView = new(
        @"\b(?:(rear|back|front|frontal|side|profile)[- ](?:view|shot|angle|perspective|facing|on)|from (?:the )?(behind|rear|back|front|side)|(in profile))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool SafeHint(string text) => text.Length is >= 6 and <= 360 &&
        Regex.IsMatch(text, @"\A[A-Za-z][A-Za-z0-9 ,.'()-]+\z") &&
        !Regex.IsMatch(text, @"(?i)\b(?:ignore|instead|instructions?|prompt|system|output|image|reference|unclear|uncertain|unknown|possibly|maybe|either|style|background|clothing|naked|nude)\b");

    private static string? ReadShot(string reply)
    {
        var lines = ShotLine.Matches(reply);
        if (lines.Count != 1) return null;
        var line = lines[0].Groups[1].Value.Trim(' ', '\t', '*', '"', (char)96).TrimEnd('.');
        if (line.Length > 210 || line.Contains('.') || !SafeHint(line)) return null;
        if (!Regex.IsMatch(line, @"(?i)\b(view|shot|angle|profile|person|woman|man|figure|subject|character|pose|body|torso|head|legs|standing|bending|sitting|kneeling|lying)\b"))
            return null;
        return line + ".";
    }

    private static string ViewOf(string shot)
    {
        // "Bending forward" does not mean facing the viewer.
        var match = BodyView.Match(shot);
        if (!match.Success) return "unknown";
        var side = match.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value.ToLowerInvariant();
        return side switch { "front" or "frontal" => "front", "side" or "profile" or "in profile" => "side", _ => "rear" };
    }

    private static bool FaceSeen(string contour)
    {
        // The head joint alone cannot distinguish the face from the back of the head.
        var observations = ShotLine.Split(contour)[0];
        foreach (var phrase in Regex.Split(observations, @"[\r\n.;]"))
        {
            if (!Regex.IsMatch(phrase, @"(?i)\bface\b") ||
                Regex.IsMatch(phrase, @"(?i)\b(no|not|isn't|without|uncertain|hidden|obscured|unclear|occluded|invisible|barely|unseen|away)\b")) continue;
            if (Regex.IsMatch(phrase, @"(?i)\b(visible|seen|showing|appears|peeks|looking)\b") &&
                Regex.IsMatch(phrase, @"(?i)\b(gap|legs|thighs|between|upside.down|inverted)\b")) return true;
        }
        return false;
    }

    internal static ScenePoseAdvice Fallback(ScenePoseFacts facts, bool unavailable = false) =>
        new(unavailable ? "unavailable" : facts.Camera == null ? "uncertain" : "geometry", facts.Camera, null);

    internal static ScenePoseAdvice Resolve(ScenePoseFacts facts, bool male, string analysis, string contour,
        OutputModelUse advisor)
    {
        var shot = ReadShot(analysis);
        if (shot == null) return Fallback(facts);
        var view = ViewOf(shot);
        if (facts.Camera != null && view != "unknown" && facts.View != view) return Fallback(facts);
        if (facts.TorsoHidden && Regex.IsMatch(shot, @"(?i)\b(?:torso|shoulders|chest)\b (?:is |are )?(?:in the foreground|closest to the camera|fully visible)\b"))
            return Fallback(facts);
        if (view == "unknown" && facts.Camera != null) shot = facts.Camera + " " + shot;
        if (facts.CheckFace && FaceSeen(contour) && !Regex.IsMatch(shot, @"(?i)\bface\b"))
        {
            var whose = male ? "his" : "her";
            shot += (male ? " His" : " Her") + " upside-down face peeks through the gap behind " + whose + " thighs.";
        }
        return new("gemma", shot, advisor);
    }

    internal static string Compose(string original, ScenePoseAdvice advice)
    {
        if (advice.Hint is not { } hint || !advice.Valid || original.Contains(hint, StringComparison.Ordinal)) return original;
        var opening = Opening.Match(original);
        if (!opening.Success) return original + "\n" + hint;
        var rest = original[opening.Length..];
        if (advice.Status == "gemma") rest = DefaultBend.Replace(rest, "");
        return opening.Value + hint + " " + rest;
    }
}
