using System.Text.Json;

namespace AIHub.Services.MaterialLinks;

internal static class MaterialLinkMetadata
{
    internal static MaterialInfo Parse(JsonElement entry)
    {
        if (Text(entry, "_type") is "playlist" or "multi_video")
            throw new MaterialLinkException("SingleLink", "Use a link to a single item from this list.");
        if (Text(entry, "availability") is "private" or "needs_auth" or "premium_only" or "subscriber_only"
            || Number(entry, "age_limit") is >= 18)
            throw new MaterialLinkException("Access", "The source restricts access to this item.");
        if (Flag(entry, "is_live"))
            throw new MaterialLinkException("Live", "Use the replay link after the live stream ends.");

        var sourceFormats = Array(entry, "formats").ToArray();
        var formats = sourceFormats.Reverse().Where(value => !Flag(value, "has_drm"))
            .Select(ParseFormat).OfType<MaterialFormat>().DistinctBy(format => format.Id).ToArray();
        if (formats.Length == 0 && sourceFormats.Any(value => Flag(value, "has_drm")))
            throw new MaterialLinkException("Access", "The media streams are protected by DRM.");

        return new(Text(entry, "title") ?? "", Text(entry, "description"), Number(entry, "duration"),
            MaterialLinkInput.Preview(Text(entry, "thumbnail")),
            formats.Where(f => f.HasVideo).OrderByDescending(f => f.Height).ThenByDescending(f => f.Width).ThenByDescending(f => f.Fps).ToArray(),
            formats.Where(f => f.HasAudio && !f.HasVideo).Concat(formats.Where(f => f.HasAudio && f.HasVideo))
                .OrderBy(f => f.HasVideo).ThenByDescending(f => f.AudioKbps).ToArray(),
            ReadCaptions(entry, "subtitles", false).Concat(ReadCaptions(entry, "automatic_captions", true)).ToArray(),
            Array(entry, "chapters").Select(chapter => new MaterialChapter(Text(chapter, "title"), Number(chapter, "start_time"), Number(chapter, "end_time"))).ToArray());
    }

    internal static MaterialFormat? SelectFormat(MaterialInfo info, MaterialChoice choice)
    {
        var format = choice.Kind switch
        {
            MaterialKind.Video => Find(info.Video, choice.Format),
            MaterialKind.Audio => Find(info.Audio, choice.Format),
            _ => null
        };
        if (choice.Kind is MaterialKind.Video or MaterialKind.Audio && format is null)
            throw new MaterialLinkException("FormatGone", "The selected format is unavailable. Check the updated options.");
        return format;

        static MaterialFormat? Find(MaterialFormat[] list, string? id) =>
            id is null ? list.FirstOrDefault() : list.FirstOrDefault(f => f.Id == id);
    }

    internal static MaterialCaption SelectCaption(MaterialInfo info, MaterialChoice choice)
    {
        var caption = info.Captions.FirstOrDefault(track =>
            (choice.Language == null || choice.Language == track.Language && choice.Automatic == track.Automatic)
            && (choice.Kind != MaterialKind.Text || track.Extensions.Any(ext => ext is "vtt" or "srt")));
        return caption ?? throw new MaterialLinkException("FormatGone", "The selected subtitle track is unavailable.");
    }

    private static MaterialFormat? ParseFormat(JsonElement value)
    {
        var id = Text(value, "format_id");
        var ext = Text(value, "ext");
        if (id is null || ext is null || !MaterialLinkInput.IsSelector(id) || !MaterialLinkInput.IsSelector(ext)) return null;
        var video = Text(value, "vcodec") is not (null or "none");
        var audio = Text(value, "acodec") is not (null or "none");
        if (!video && !audio) return null;
        var exact = Number(value, "filesize");
        var estimate = exact ?? Number(value, "filesize_approx");
        return new(id, ext, Integer(value, "width"), Integer(value, "height"), Number(value, "fps"),
            Number(value, "abr"), Text(value, "language"), estimate is > 0 and <= long.MaxValue ? (long)estimate.Value : null,
            exact is null, video, audio)
        {
            Preview = Text(value, "protocol") is "http" or "https" && (!video || audio)
                ? MaterialLinkInput.Preview(Text(value, "url")) : null
        };
    }

    private static IEnumerable<MaterialCaption> ReadCaptions(JsonElement entry, string property, bool automatic)
    {
        if (!entry.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Object) yield break;
        foreach (var item in value.EnumerateObject())
        {
            if (!MaterialLinkInput.IsSelector(item.Name) || item.Name == "live_chat" || item.Value.ValueKind != JsonValueKind.Array) continue;
            var tracks = item.Value.EnumerateArray().Where(track => Text(track, "ext") is { } ext && MaterialLinkInput.IsSelector(ext)).ToArray();
            if (tracks.Length == 0) continue;
            var preview = tracks.FirstOrDefault(track => Text(track, "ext") is "vtt" or "srt");
            yield return new(item.Name, Text(tracks[0], "name"), automatic, tracks.Select(track => Text(track, "ext")!).Distinct().ToArray())
            { Preview = MaterialLinkInput.Preview(Text(preview, "url")) };
        }
    }

    private static IEnumerable<JsonElement> Array(JsonElement parent, string key) =>
        parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    internal static string? Text(JsonElement parent, string key) => parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    internal static double? Number(JsonElement parent, string key) => parent.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;
    internal static int? Integer(JsonElement parent, string key) => parent.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
    private static bool Flag(JsonElement parent, string key) => parent.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
}
