using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class LightRoom
{
    // Do not mistake a frequency for a distance or an endpoint.
    internal static bool Extent(string words)
    {
        if (string.IsNullOrWhiteSpace(words)) return false;
        const string extent = @"\b(?:до|чуть|слегка|немного|предел\w*|сантиметр\w*|миллиметр\w*|ширин\w*|пальц\w*|кра[яй]|ниже|выше|cm|mm|centimet\w*|millimet\w*|until|slightly|up to|down to|width|fingers?|edge|above|below)\b";
        const string frequency = @"\b(?:регулярн\w*|иногда|постоянн\w*|периодич\w*|часто|раз|раза|пыта\w+|временами|repeatedly|repeats?|sometimes|regularly|often|once|twice|occasionally|tries|keeps)\b";
        return Regex.IsMatch(words, extent, RegexOptions.IgnoreCase) ||
            !Regex.IsMatch(words, frequency, RegexOptions.IgnoreCase) && !LightRoom.PositionAction(words);
    }

    // Breaking a fastening or a seam is not by itself the removal of an outfit.
    // Ask about a real layer if the action actually reveals one.
    internal static bool DamageOnly(string evidence, string item)
    {
        const string damage = @"\b(?:лома\w+|слома\w+|оборва\w+|оторва\w+|рв[еуё]\w*|порва\w*|трещ\w*|break\w*|broke\w*|tear\w*|torn|rip(?:s|ped|ping)?|snap\w*)\b";
        const string removal = @"\b(?:снима\w*|сня\w*|стягива\w*|сбрасыва\w*|сброс\w*|слета\w*|спада\w*|упа[дл]\w*|remov\w*|(?:tak\w+|fall\w*|slid\w*)\b.{0,30}\boff)\b";
        return Regex.IsMatch(evidence, damage, RegexOptions.IgnoreCase) &&
            !Regex.IsMatch(evidence, removal, RegexOptions.IgnoreCase) && !SameItem(evidence, item);
    }

    internal static bool SameItem(string phrase, string item)
    {
        if (LightCue.Contains(phrase, item)) return true;
        // A shared noun can have a different ending. A shared color alone is not enough.
        var noun = LightCue.Normal(item).Split(' ').Last();
        var key = noun.Length < 5 ? noun : noun.TrimEnd('а', 'я', 'о', 'е', 'и', 'ы', 'у', 'ю');
        return key.Length >= 4 && LightCue.Normal(phrase).Split(' ').Any(s => s.StartsWith(key, StringComparison.Ordinal));
    }

    // A generated story can introduce an unconfirmed color, material or cut.
    // Prefer the author's own wording for an unambiguous earlier reveal.
    private static JsonElement? AuthorReveal(JsonElement[]? choices, JsonElement story, string[] inputs)
    {
        if (choices == null || Read(story, "type") != "revealOnShift") return null;
        var found = choices.Where(c => Read(c, "type") == "revealOnShift" &&
            c.GetProperty("card").GetInt32() == story.GetProperty("card").GetInt32() &&
            SameGarment(Read(story, "outer"), Read(c, "outer")) &&
            SameItem(Read(story, "item"), Read(c, "item")) &&
            inputs.Any(s => LightCue.Contains(s, Read(c, "evidence")))).ToArray();
        return found.Length == 1 ? found[0] : null;
    }
}