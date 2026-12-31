using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal static class LightRevisionPolicy
{
    // Do not advertise shot-local actions for incompatible suggestions, including those
    // stored in projects predating typed review issues. Match the target, not a quoted noun.
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex EditRequirement = new(
        @"\b(?:измен\w*|замен\w*|уточн\w*|исправ\w*|приве\w*|перепис\w*|change|align|replace|edit|revise|update)\s+" +
        @"(?:(?:в|the|of|in|описание|описании|результат\w*|этого|исходн\w*|событи\w*|event|result|outcome|description)\s+){0,6}" +
        @"(?:требовани\w*|обязательн\w*\s+событи\w*|(?:mandatory|required)\s+(?:event|outcome|result)|requirements?)\b", Options);
    private static readonly Regex Quoted = new("«[^»]*»|“[^”]*”|„[^“]*“|\"[^\"]*\"", Options);
    private static readonly Regex Negated = new(
        @"\b(?:не\s+(?:нужно\s+|надо\s+|следует\s+)?|без\s+|не\s+добавляя\s+|do\s+not\s+|don't\s+|never\s+|without\s+|avoid\s+)" +
        @"(?:добав\w*|встав\w*|меня\w*|измен\w*|раздел\w*|скле\w*|объедин\w*|удал\w*|перестав\w*|перен(?:ес|ос)\w*|перемест\w*|сдвин\w*|смест\w*|mov\w*|разби\w*|перемонтаж\w*|" +
        @"insert\w*|add\w*|remov\w*|swap\w*|reorder\w*|split\w*|merg\w*|combin\w*|delet\w*|chang\w*|retim\w*)\b", Options);

    private const string Shot = @"(?:сцен(?:а|ы|у|е|ой|ам|ами|ах)?|кадр(?:а|ы|ов|у|е|ами|ах)?|план(?:а|ы|ов|ами|у|е)?|" +
        @"склейк\w*|перебивк\w*|вставк\w*|эпизод\w*|shots?|scenes?|cuts?|frames?|inserts?|cutaways?|sequences?|clips?)\b";
    private const string Detail = @"(?:a|an|the|these|another|all|first|last|next|extra|one|two|three|previous|current|two-second|" +
        @"short|brief|additional|new|separate|adjacent|intermediate|transitional|transition|bridging|connecting|close[- ]up|" +
        @"все|эти|это[тй]|од[ин]\w*|ещ[её]|три|два|две|последн\w*|соседн\w*|коротк\w*|следующ\w*|предыдущ\w*|текущ\w*|" +
        @"перв\w*|нов\w*|дополнительн\w*|промежуточн\w*|переходн\w*|пропущенн\w*|связующ\w*|отдельн\w*|крупн\w*|друг\w*|\d+)";
    private static readonly Regex ChangeCuts = new(
        @"\b(?:добав\w*|встав\w*|ввод\w*|ввести|включ\w*|созда\w*|вкле\w*|объедин\w*|скле\w*|соедин\w*|слить|удал\w*|" +
        @"убра\w*|сократ\w*|удлин\w*|продл\w*|раздел\w*|разбить|разби[вт]\w*|разрез\w*|перестав\w*|перен(?:ес|ос)\w*|перемест\w*|смест\w*|сдвин\w*|" +
        @"insert\w*|add\w*|introduce|include|create|merge|join|combine|split|divide|delete|remove|swap|reorder|mov(?:e|ing)|extend|shorten|retime)" +
        @"\s+(?:" + Detail + @"[\s-]+)*" + Shot, Options);
    private static readonly Regex ChangeTiming = new(
        @"\b(?:сдвин\w*|перен(?:ес|ос)\w*|смест\w*|измен\w*|поменя\w*|перестав\w*|move|shift|change|adjust|swap)\s+" +
        @"(?:(?:the|shot|scene|монтажн\w*|временн\w*)\s+)?(?:стык\w*|хронометраж\w*|склейк\w*|тайминг\w*|" +
        @"границ\w*\s+(?:сцен\w*|кадр\w*|план\w*)|(?:порядок|длительность|начало|конец)\s+(?:сцен\w*|кадр\w*|план\w*)|" +
        @"cut\s+point|timing|duration|boundar(?:y|ies)|order\s+of\s+(?:shots|scenes))\b|" +
        @"\b(?:перемонтир\w*|перемонтаж\w*|recut|retime)\b", Options);
    private static readonly Regex Between = new(
        @"\b(?:добав\w*|встав\w*|вкле\w*|insert\w*|add\w*)\s+(?:между|between)\s+(?:(?:сценами|кадрами|планами|shots|scenes)\s+)?[№#]?\s*\d+", Options);

    private static readonly Regex Reorder = new(
        @"\b(?:перестав\w*|поменя\w*\s+(?:их\s+)?местами|поменя\w*\s+порядок|swap|reorder|interchange|mov(?:e|ing)|перемест\w*|перен(?:ес|ос)\w*|смест\w*|сдвин\w*)\s+" +
        @"(?:(?:the|these|both|this|previous|next|эти|местами|соседн\w*|текущ\w*|следующ\w*|предыдущ\w*)\s+){0,3}" + Shot, Options);

    private static readonly Regex Reassign = new(
        @"\b(?:перен(?:ес|ос)\w*|перемест\w*|смест\w*|move|shift|relocate)\s+" +
        @"(?:(?:это|the|this)\s+)?(?:взаимодействие|действие|встречу|эпизод|событие|жест|момент|action|gesture|event|interaction|encounter)\b" +
        @"[^.!?\n]{0,80}\b(?:в|на|перед|после|из|to|into|before|after|from)\s+" +
        @"(?:(?:друг\w*|соседн\w*|следующ\w*|предыдущ\w*|the|a|an|another|next|previous|earlier|later|preceding|following|более|ранн\w*|поздн\w*)\s+){0,3}(?:кадр(?:ом|а)?|сцен(?:у|ой|ы)|shot|scene)\b", Options);

    private static bool ChangesOrder(string text) => Reorder.IsMatch(text) || Reassign.IsMatch(text);

    internal static bool MovesTimedShot(int target, int earlier, string proposal, IEnumerable<int> timed)
    {
        var text = Negated.Replace(Quoted.Replace(proposal, " "), " ");
        if (!ChangesOrder(text)) return false;
        var numbers = Regex.Matches(text, @"\b[0-9]+\b").Select(m =>
            int.TryParse(m.Value, out int index) ? index : 0).ToHashSet();
        return timed.Any(n => n == target || n == earlier || numbers.Contains(n));
    }

    internal static string Scope(string proposal, string scope)
    {
        if (scope == "requirements") return scope;
        var text = Negated.Replace(Quoted.Replace(proposal, " "), " ");
        if (EditRequirement.IsMatch(text)) return "requirements";
        if (ChangesOrder(text) || ChangeCuts.IsMatch(text) || Between.IsMatch(text) || ChangeTiming.IsMatch(text)) return "structure";
        return scope;
    }

    internal static string Stamp(LightScene scene, LightIssue issue) =>
        SongClipMontageProtocol.Hash(new { scene, issue.Index, issue.Problem, issue.Proposal, issue.Scope, issue.Decision });

    internal static bool Ready(LightScene scene, LightIssue issue) =>
        issue.Index == scene.Index && !issue.Accepted && issue.Repair is { } plan &&
        plan.Scope is "shot" or "cast" or "opening" or "camera" && plan.Scope == issue.Scope &&
        Scope(issue.Proposal, issue.Scope) == plan.Scope && plan.Fingerprint == Stamp(scene, issue) &&
        (plan.Scope != "opening" || plan.Fact > 0 && !string.IsNullOrWhiteSpace(plan.Value));

    // Only the exact, still current suggestion for this lyric allows the director
    // to restore the distinguishing feature. A free-form revision is checked as written.
    internal static bool RestoresDecision(LightProduction state, LightScene scene, string change)
    {
        if (string.IsNullOrWhiteSpace(change)) return false;
        var cues = LightCue.During(state, scene.Start, scene.End);
        if (cues.Length == 0) return false;
        var key = SongClipMontageProtocol.Hash(cues);
        return state.Issues.Any(i => i.Decision == key && i.Scope == "shot" && i.Proposal == change &&
            Ready(scene, i));
    }

    internal static bool Changed(string before, string after) =>
        !before.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)
            .SequenceEqual(after.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant));
}
