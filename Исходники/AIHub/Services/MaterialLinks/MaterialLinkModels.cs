using System.IO;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AIHub.Services.MaterialLinks;

internal enum MaterialKind { Video, Audio, Subtitles, Text, Cover, Metadata }
internal enum MaterialState { Inspecting, Ready, Waiting, Downloading, Paused, Completed, Failed, Canceled, WaitingForConsent }

internal sealed record MaterialFormat(string Id, string Extension, int? Width, int? Height, double? Fps,
    double? AudioKbps, string? Language, long? Bytes, bool Approximate, bool HasVideo, bool HasAudio)
{
    [JsonIgnore] public Uri? Preview { get; init; }
    [JsonIgnore] public string? RequestAgent { get; init; }
}

internal sealed record MaterialCaption(string Language, string? Name, bool Automatic, string[] Extensions)
{
    [JsonIgnore] public Uri? Preview { get; init; }
}

internal sealed record MaterialChapter(string? Title, double? Start, double? End);
internal sealed record MaterialInfo(string Title, string? Description, double? Duration, Uri? Cover,
    MaterialFormat[] Video, MaterialFormat[] Audio, MaterialCaption[] Captions, MaterialChapter[] Chapters)
{
    public string Provider { get; init; } = "yt-dlp";
    public string? PostText { get; init; }
    internal bool CanSaveText => PostText is not null || Captions.Any(track => track.Extensions.Any(ext => ext is "vtt" or "srt"));
    [JsonIgnore] public string? ResolvedMetadata { get; init; }
    [JsonIgnore] public DateTimeOffset ResolvedAt { get; init; }

    internal bool IsFresh() => DateTimeOffset.UtcNow - ResolvedAt < TimeSpan.FromMinutes(8);
}
internal sealed record MaterialChoice(MaterialKind Kind, string? Format = null, string? Language = null, bool Automatic = false);
internal sealed record MaterialOutput(MaterialChoice Choice, string Path, long Bytes, string? FormatId,
    int? Width = null, int? Height = null, double? Fps = null, double? AudioKbps = null, string? Language = null, string? Provider = null);
internal sealed record MaterialProblem(string Code, string Stage, string Detail);

internal sealed record MaterialJob(Guid Id, string Url, string Site, MaterialState State, string Folder)
{
    public MaterialInfo? Info { get; init; }
    public MaterialChoice[] Choices { get; init; } = [];
    public MaterialOutput[] Outputs { get; init; } = [];
    public MaterialProblem? Problem { get; init; }
    public string? AttachmentUrl { get; init; }
    public Guid[] AttachmentJobs { get; init; } = [];
    internal string DownloadUrl => AttachmentUrl ?? Url;
    [JsonIgnore] public double? Progress { get; init; }
    [JsonIgnore] public double? Speed { get; init; }
    [JsonIgnore] public double? Eta { get; init; }
}

internal sealed record MaterialQueueData(MaterialJob[] Jobs, Dictionary<string, int> Limits, string Folder);

internal sealed class MaterialLinkException(string code, string message) : IOException(message)
{
    public string Code { get; } = code;
}

internal static partial class MaterialLinkInput
{
    internal static Uri Parse(string value)
    {
        if (value.Length > 8192 || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url)
            || url.Scheme is not ("http" or "https") || !url.IsDefaultPort || url.IsLoopback
            || url.HostNameType != UriHostNameType.Dns || !url.IdnHost.TrimEnd('.').Contains('.')
            || !string.IsNullOrEmpty(url.UserInfo) || url.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            throw new MaterialLinkException("InvalidLink", "Expected a public HTTP or HTTPS media link.");
        return url;
    }

    internal static Uri? Preview(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        try { var uri = Parse(value); return uri.Scheme == "https" ? uri : null; }
        catch (MaterialLinkException) { return null; }
    }

    internal static string Site(Uri uri)
    {
        var host = uri.IdnHost.ToLowerInvariant().TrimEnd('.');
        bool Is(string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
        if (Is("youtube.com") || Is("youtu.be") || Is("youtube-nocookie.com")) return "YouTube";
        if (MaterialLinkVkWall.PostId(uri) is not null) return MaterialLinkVkWall.SiteName;
        if (Is("vk.com") || Is("vk.ru") || Is("vkvideo.ru")) return "VK Видео";
        if (Is("rutube.ru")) return "Rutube";
        if (Is("ok.ru") || Is("odnoklassniki.ru")) return "Одноклассники";
        if (Is("tiktok.com")) return "TikTok";
        if (Is("soundcloud.com")) return "SoundCloud";
        if (Is("twitch.tv")) return "Twitch";
        if (Is("vimeo.com")) return "Vimeo";
        if (Is("bilibili.com") || Is("b23.tv") || Is("bilibili.tv")) return "Bilibili";
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    internal static string Folder(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value) || value.StartsWith('\\'))
            throw new MaterialLinkException("InvalidFolder", "Choose an absolute folder on a local drive.");
        var full = Path.GetFullPath(value);
        if (full.Length > 200) throw new MaterialLinkException("InvalidFolder", "Choose a shorter output folder path.");
        return full;
    }

    internal static bool IsSelector(string value) => Selector().IsMatch(value);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,127}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Selector();
}
