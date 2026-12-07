using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using Lopata.Network;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lopata.Updates;

namespace AIHub.Services.MaterialLinks;

internal static partial class MaterialLinkCobalt
{
    internal const string Revision = "15667247b29fee70a51e95ffbdb98a76787d29ad";
    internal const string Name = "Cobalt";
    private const string Component = "media.links.cobalt-vk";
    private static readonly SemaphoreSlim Scripts = new(1);
    private static readonly HttpClient Http = new(NetworkHttp.CreateHandler(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }))
        { Timeout = TimeSpan.FromSeconds(30) };

    // Keep the upstream module intact. This is the small adapter for Cobalt's service interface.
    private const string Config = "export const env = { durationLimit: Infinity };\n";
    private const string Runner = """
        import lookup, { vkClientAgent } from './processing/services/vk.js';
        const [ownerId, videoId] = Deno.args;
        const found = new Map();
        for (const quality of ['max', '1440', '1080', '720', '480', '360', '240', '144']) {
            const result = await lookup({ ownerId, videoId, quality });
            if (result.error) {
                if (found.size === 0) console.log(JSON.stringify({ error: result.error }));
                break;
            }
            const height = Number.parseInt(result.filenameAttributes.resolution, 10);
            found.set(height, { height, url: result.urls, title: result.fileMetadata.title });
        }
        if (found.size) console.log(JSON.stringify({ formats: [...found.values()], userAgent: vkClientAgent }));
        """;

    internal static bool Supports(MaterialJob job)
    {
        var uri = MaterialLinkInput.Parse(job.DownloadUrl);
        return MaterialLinkInput.Site(uri) == "VK Видео" && VideoPath().IsMatch(uri.AbsolutePath);
    }

    internal static async Task<MaterialInfo> InspectAsync(MaterialJob job, CancellationToken token)
    {
        var uri = MaterialLinkInput.Parse(job.DownloadUrl);
        var match = VideoPath().Match(uri.AbsolutePath);
        if (!match.Success) throw new MaterialLinkException("Unsupported", "Cobalt requires a direct VK video link.");
        var deno = await MaterialLinkRuntime.PrepareJavascriptAsync(token);
        var root = Path.Combine(AppDataPaths.ComponentRuntimesDirectory, "MaterialLinks");
        var artifact = new PinnedTreeFile("processing/services/vk.js", 4562, "AC42BCD19DBB82D942CFA774EA631AB0C71E3D2DB0E80F48B1F21F307EB4B84D");
        var script = await MaterialLinkRuntime.InstallAsync(Component, Revision, "script", root, artifact,
            $"https://raw.githubusercontent.com/imputnet/cobalt/{Revision}/api/src/processing/services/vk.js", null, token);
        var directory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(script)!, "..", ".."));
        await PrepareScriptsAsync(directory, token);

        var start = new ProcessStartInfo(deno)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardError = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "run", "--no-config", "--no-prompt", "--allow-net=api.vk.ru,api.vkvideo.ru",
            Path.Combine(directory, "inspect.mjs"), match.Groups[1].Value, match.Groups[2].Value })
            start.ArgumentList.Add(arg);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(28));
        using var process = OwnedProcessRegistry.Shared.Start(start, "MaterialLinks.Cobalt");
        using var stop = limit.Token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync(CancellationToken.None);
        var output = await stdout;
        await stderr;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || limit.IsCancellationRequested || string.IsNullOrWhiteSpace(output))
            throw new MaterialLinkException("Source", "Cobalt could not read this VK video.");
        using var json = JsonDocument.Parse(output);
        var data = json.RootElement;
        if (!data.TryGetProperty("formats", out var formats))
            throw new MaterialLinkException("Source", "Cobalt did not return a public VK video.");
        var agent = MaterialLinkMetadata.Text(data, "userAgent");
        var result = new List<MaterialFormat>();
        string? title = null;
        foreach (var format in formats.EnumerateArray())
        {
            var url = MaterialLinkInput.Preview(MaterialLinkMetadata.Text(format, "url"));
            var height = MaterialLinkMetadata.Integer(format, "height");
            if (url is null || height is null || !VkCdn(url)) continue;
            title ??= MaterialLinkMetadata.Text(format, "title");
            result.Add(new($"cobalt-{height}", "mp4", null, height, null, null, null, null, false, true, true)
            { Preview = url, RequestAgent = agent });
        }
        if (result.Count == 0) throw new MaterialLinkException("Source", "Cobalt did not return a usable VK stream.");
        var ordered = result.OrderByDescending(format => format.Height).ToArray();
        return new(title ?? "VK Видео", null, null, null, ordered, ordered, [], []) { Provider = Name, ResolvedAt = DateTimeOffset.UtcNow };
    }

    private static async Task PrepareScriptsAsync(string directory, CancellationToken token)
    {
        var modules = new[] { ("config.js", Config), ("inspect.mjs", Runner) };
        var expected = new List<PinnedTreeFile>();
        await Scripts.WaitAsync(token);
        try
        {
            foreach (var (name, script) in modules)
            {
                var bytes = Encoding.UTF8.GetBytes(script);
                expected.Add(new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))));
                var path = Path.Combine(directory, name);
                SafeUpdatePath.RejectLinks(path);
                if (File.Exists(path)) continue;
                var temporary = path + "." + Guid.NewGuid().ToString("N");
                try { await File.WriteAllBytesAsync(temporary, bytes, token); File.Move(temporary, path); }
                finally { File.Delete(temporary); }
                ComponentAudit.Invalidate(directory);
            }
        }
        finally { Scripts.Release(); }
        await RuntimeFileAudit.VerifyAsync(Component + ".adapter", directory, Revision, expected, token);
    }

    internal static async Task<string> DownloadAsync(MaterialFormat format, string path,
        Action<double?, double?, double?> progress, CancellationToken token)
    {
        if (format.Preview is not { } uri || !VkCdn(uri)) throw new MaterialLinkException("FormatGone", "The VK stream expired.");
        if (File.Exists(path)) return path;
        var part = path + ".part";
        SafeUpdatePath.RejectLinks(part);
        var offset = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (format.RequestAgent is { } agent) request.Headers.UserAgent.ParseAdd(agent);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Gone)
            throw new MaterialLinkException("StreamExpired", "VK stopped serving this stream address.");
        response.EnsureSuccessStatusCode();
        if (response.StatusCode == HttpStatusCode.OK) offset = 0;
        else if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != offset)
            throw new MaterialLinkException("Source", "VK returned an unexpected download range.");
        var total = response.Content.Headers.ContentRange?.Length ?? response.Content.Headers.ContentLength;
        var elapsed = Stopwatch.StartNew();
        var last = TimeSpan.Zero;
        var buffer = new byte[128 * 1024];
        var downloaded = offset;
        await using (var output = new FileStream(part, offset == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, buffer.Length, true))
        await using (var input = await response.Content.ReadAsStreamAsync(token))
        {
            int read;
            while ((read = await input.ReadAsync(buffer, token).AsTask().WaitAsync(TimeSpan.FromSeconds(30), token)) != 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), token);
                downloaded += read;
                if (elapsed.Elapsed - last < TimeSpan.FromMilliseconds(450)) continue;
                last = elapsed.Elapsed;
                var speed = (downloaded - offset) / last.TotalSeconds;
                progress(total is > 0 ? Math.Clamp((double)downloaded / total.Value, 0, 1) : null, speed,
                    total is > 0 && speed > 0 ? Math.Max(0, total.Value - downloaded) / speed : null);
            }
        }
        if (downloaded == 0 || total is long bytes && bytes != downloaded)
            throw new MaterialLinkException("Source", "The VK server stopped before sending the whole file.");
        token.ThrowIfCancellationRequested();
        File.Move(part, path);
        return path;
    }

    private static bool VkCdn(Uri url) => url.Scheme == "https" && new[] { "okcdn.ru", "vkuser.net", "vk-cdn.net", "vkcdn.ru" }
        .Any(domain => url.IdnHost.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\A/video(-?[0-9]{1,14})_([0-9]{1,14})/?\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex VideoPath();
}
