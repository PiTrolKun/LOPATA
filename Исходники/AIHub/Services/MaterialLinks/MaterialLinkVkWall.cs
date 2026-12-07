using System.IO;
using System.Net;
using System.Net.Http;
using Lopata.Network;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace AIHub.Services.MaterialLinks;

internal static partial class MaterialLinkVkWall
{
    internal const string SiteName = "ВКонтакте";
    private const int PageLimit = 5 * 1024 * 1024;
    private static readonly Uri Site = new("https://vk.ru/");
    private static readonly HttpClient Http = new(NetworkHttp.CreateHandler(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }));

    internal sealed record Post(string Title, string? Text, Uri[] Videos)
    {
        internal MaterialInfo TextMaterial() => Text is { } text
            ? new(Title, text, null, null, [], [], [], []) { PostText = text, Provider = SiteName, ResolvedAt = DateTimeOffset.UtcNow }
            : throw new MaterialLinkException("NoPostMedia", "This VK post exposes no video, clip or text.");
    }

    internal static string? PostId(Uri uri)
    {
        if (!IsVk(uri.IdnHost)) return null;
        var path = WallPath().Match(uri.AbsolutePath);
        if (path.Success) return path.Groups[1].Value;
        foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!parameter.StartsWith("w=", StringComparison.Ordinal)) continue;
            var popup = WallPath().Match("/" + Uri.UnescapeDataString(parameter[2..]));
            if (popup.Success) return popup.Groups[1].Value;
        }
        return null;
    }

    internal static async Task<Post> ReadAsync(string id, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(18));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Site, "wall" + id));
        // VK serves the post and its attachment data on the desktop version of its public page.
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            || response.Headers.Location?.OriginalString.Contains("/login", StringComparison.OrdinalIgnoreCase) == true)
            throw new MaterialLinkException("PostAccess", "VK requires access to this post.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new MaterialLinkException("PostUnavailable", "VK did not find this post.");
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > PageLimit)
            throw new MaterialLinkException("Source", "The VK page exceeds the allowed size.");
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
        using var bytes = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, limit.Token)) != 0)
        {
            if (bytes.Length + read > PageLimit) throw new MaterialLinkException("Source", "The VK page exceeds the allowed size.");
            bytes.Write(buffer, 0, read);
        }
        var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        var encoding = string.IsNullOrEmpty(charset) ? Encoding.UTF8
            : CodePagesEncodingProvider.Instance.GetEncoding(charset) ?? Encoding.UTF8;
        return Parse(encoding.GetString(bytes.ToArray()), id);
    }

    internal static Post Parse(string html, string id)
    {
        var document = new HtmlParser().ParseDocument(html);
        var post = document.GetElementById("post" + id);
        if (post is null)
        {
            var notice = document.QuerySelector(".message_page_body")?.TextContent ?? document.Title ?? "";
            if (notice.Contains("скрыть", StringComparison.OrdinalIgnoreCase) || notice.Contains("hide their page", StringComparison.OrdinalIgnoreCase))
                throw new MaterialLinkException("PostHidden", "VK says the owner has hidden this page.");
            if (notice.Contains("закрыт", StringComparison.OrdinalIgnoreCase) || notice.Contains("войдите", StringComparison.OrdinalIgnoreCase))
                throw new MaterialLinkException("PostAccess", "VK requires access to this post.");
            throw new MaterialLinkException("PostUnavailable", "The requested post is unavailable on the public VK page.");
        }

        var videos = new Dictionary<string, Uri>(StringComparer.Ordinal);
        string? text = null;
        var options = post.QuerySelector(".PostContentContainer__root[data-exec]")?.GetAttribute("data-exec");
        if (!string.IsNullOrEmpty(options))
        {
            try
            {
                using var json = JsonDocument.Parse(options);
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("PostContentContainer/init", out var init)
                    && init.ValueKind == JsonValueKind.Object && init.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.Object)
                {
                    text = MaterialLinkMetadata.Text(item, "text");
                    if (item.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var attachment in attachments.EnumerateArray())
                        {
                            var type = MaterialLinkMetadata.Text(attachment, "type");
                            if (type is not ("video" or "clip") || !attachment.TryGetProperty(type, out var video)
                                || video.ValueKind != JsonValueKind.Object) continue;
                            if (!video.TryGetProperty("owner_id", out var owner) || owner.ValueKind != JsonValueKind.Number || !owner.TryGetInt64(out var ownerId)
                                || !video.TryGetProperty("id", out var media) || media.ValueKind != JsonValueKind.Number
                                || !media.TryGetInt64(out var mediaId) || ownerId == 0 || mediaId <= 0) continue;
                            Add(FormattableString.Invariant($"/{type}{ownerId}_{mediaId}"));
                        }
                    }
                }
            }
            catch (JsonException) { /* Older public posts may expose video links in the markup instead. */ }
        }
        foreach (var link in post.QuerySelectorAll("a[data-video][href], a[data-clip][href], .page_post_sized_thumbs a[href]"))
            Add(link.GetAttribute("href"));
        if (videos.Count == 0 && Meta("og:type") == "video") Add(Meta("og:url"));
        if (string.IsNullOrWhiteSpace(text)) text = post.QuerySelector(".wall_post_text")?.TextContent;
        var title = Meta("og:title");
        return new(string.IsNullOrWhiteSpace(title) ? SiteName : title.Trim(),
            string.IsNullOrWhiteSpace(text) ? null : text.Trim(), videos.Values.ToArray());

        string? Meta(string property) => document.Head?.QuerySelector($"meta[property='{property}']")?.GetAttribute("content");

        void Add(string? address)
        {
            if (videos.Count >= 30 || string.IsNullOrEmpty(address) || !Uri.TryCreate(Site, address, out var uri)
                || uri.Scheme != "https" || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)
                || !(IsVk(uri.IdnHost) || uri.IdnHost.Equals("vkvideo.ru", StringComparison.OrdinalIgnoreCase))) return;
            var media = VideoPath().Match(uri.AbsolutePath);
            if (!media.Success) return;
            // Keep a public list parameter if the page supplies one for this attachment.
            var list = LinkList().Match(uri.Query);
            var result = new Uri(Site, uri.AbsolutePath + (list.Success ? "?list=" + list.Groups[1].Value : ""));
            var key = media.Groups[1].Value;
            if (!videos.TryGetValue(key, out var existing) || string.IsNullOrEmpty(existing.Query) && list.Success)
                videos[key] = result;
        }
    }

    private static bool IsVk(string host) => host.ToLowerInvariant() is "vk.ru" or "vk.com" or "m.vk.ru" or "m.vk.com"
        or "www.vk.ru" or "www.vk.com" or "new.vk.ru" or "new.vk.com";

    [GeneratedRegex(@"\A/wall(-?[0-9]{1,14}_[0-9]{1,14})/?\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WallPath();

    [GeneratedRegex(@"\A/((?:video|clip)-?[0-9]{1,14}_[0-9]{1,14})/?\z", RegexOptions.CultureInvariant)]
    private static partial Regex VideoPath();
    [GeneratedRegex(@"(?:\?|&)list=([A-Za-z0-9_-]{1,80})(?:&|$)", RegexOptions.CultureInvariant)]
    private static partial Regex LinkList();
}
