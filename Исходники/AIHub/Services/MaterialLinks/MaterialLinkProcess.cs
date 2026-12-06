using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.MaterialLinks;

internal static partial class MaterialLinkProcess
{
    private const string ProgressPrefix = "lopata-progress:";
    internal static async Task<MaterialInfo> InspectAsync(MaterialJob job, CancellationToken token)
    {
        if (job.AttachmentUrl is null && MaterialLinkVkWall.PostId(MaterialLinkInput.Parse(job.Url)) is { } postId)
            return (await MaterialLinkVkWall.ReadAsync(postId, token)).TextMaterial();
        if (job.Choices.Any(choice => choice.Format?.StartsWith("cobalt-", StringComparison.Ordinal) == true))
            return await MaterialLinkCobalt.InspectAsync(job, token);
        try { return await InspectPrimaryAsync(job, token); }
        catch (MaterialLinkException error) when (error.Code is "Source" or "Unsupported" && MaterialLinkCobalt.Supports(job))
        {
            try { return await MaterialLinkCobalt.InspectAsync(job, token); }
            catch (MaterialLinkException reserve)
            {
                throw new MaterialLinkException(error.Code, error.Message + " · Cobalt: " + reserve.Message);
            }
        }
    }

    private static async Task<MaterialInfo> InspectPrimaryAsync(MaterialJob job, CancellationToken token)
    {
        var result = await RunAsync(job, ["--skip-download", "--dump-single-json"], null, token);
        using var document = JsonDocument.Parse(result);
        var info = MaterialLinkMetadata.Parse(document.RootElement) with { ResolvedMetadata = result, ResolvedAt = DateTimeOffset.UtcNow };
        return string.IsNullOrWhiteSpace(info.Title) ? info with { Title = job.Site } : info;
    }

    internal static async Task<string> RunAsync(MaterialJob job, IEnumerable<string> arguments,
        Action<double?, double?, double?>? onProgress, CancellationToken token, string? resolvedMetadata = null)
    {
        var url = MaterialLinkInput.Parse(job.DownloadUrl);
        var tools = await MaterialLinkRuntime.PrepareAsync(MaterialLinkInput.Site(url) == "YouTube", token);
        var start = new ProcessStartInfo(tools.Downloader)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = resolvedMetadata is not null,
            StandardInputEncoding = resolvedMetadata is null ? null : new UTF8Encoding(false),
            StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8
        };
        start.Environment["PYTHONUTF8"] = "1";
        var common = new[] { "--ignore-config", "--no-plugin-dirs", "--no-js-runtimes", "--no-remote-components",
            "--no-playlist", "--playlist-items", "1", "--use-extractors", "default,-generic",
            "--socket-timeout", "15", "--retries", "2", "--fragment-retries", "2", "--no-mtime",
            "--downloader", "native", "--no-cache-dir", "--encoding", "utf-8" };
        foreach (var arg in common) start.ArgumentList.Add(arg);
        foreach (var arg in new[] { "--ffmpeg-location", UpscaleFfmpeg.DirectoryPath }) start.ArgumentList.Add(arg);
        if (tools.Javascript is not null)
        {
            start.ArgumentList.Add("--js-runtimes");
            start.ArgumentList.Add("deno:" + tools.Javascript);
        }
        if (onProgress is not null)
        {
            foreach (var arg in new[] { "--newline", "--progress", "--progress-delta", "0.5", "--progress-template",
                "download:" + ProgressPrefix + "%(progress.downloaded_bytes)s|%(progress.total_bytes,progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s" })
                start.ArgumentList.Add(arg);
        }
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        if (resolvedMetadata is null)
        {
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(url.AbsoluteUri);
        }
        else
        {
            start.ArgumentList.Add("--load-info-json");
            start.ArgumentList.Add("-");
        }

        token.ThrowIfCancellationRequested();
        using var process = OwnedProcessRegistry.Shared.Start(start, "MaterialLinks.yt-dlp");
        using var cancel = token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        var errorTask = ReadAsync(process.StandardError, 64 * 1024);
        var outputTask = ReadAsync(process.StandardOutput, 24 * 1024 * 1024, onProgress);
        if (resolvedMetadata is not null)
        {
            try { await process.StandardInput.WriteAsync(resolvedMetadata.AsMemory(), token); }
            catch (IOException) { /* Native stderr reports why the reader exited. */ }
            finally { process.StandardInput.Close(); }
        }
        await process.WaitForExitAsync(CancellationToken.None);
        var error = await errorTask;
        var output = await outputTask;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw Classify(error);
        return output;
    }

    private static async Task<string> ReadAsync(StreamReader stream, int limit, Action<double?, double?, double?>? progress = null)
    {
        var text = new StringBuilder();
        bool overflow = false;
        while (await stream.ReadLineAsync() is { } line)
        {
            if (progress is not null && line.StartsWith(ProgressPrefix, StringComparison.Ordinal))
            {
                var fields = line[ProgressPrefix.Length..].Split('|');
                if (fields.Length != 4) continue;
                var total = Number(fields[1]);
                var bytes = Number(fields[0]);
                progress(bytes is >= 0 && total is > 0 ? Math.Clamp(bytes.Value / total.Value, 0, 1) : null,
                    Number(fields[2]), Number(fields[3]));
                continue;
            }
            if (text.Length + line.Length < limit) text.AppendLine(line);
            else overflow = true;
        }
        if (overflow && limit > 64 * 1024) throw new MaterialLinkException("Source", "The source returned too much data for a single item.");
        return text.ToString();

        static double? Number(string value) => double.TryParse(value, CultureInfo.InvariantCulture, out var n)
            && double.IsFinite(n) && n >= 0 ? n : null;
    }

    private static MaterialLinkException Classify(string message)
    {
        var original = message.Split('\n').LastOrDefault(line => line.StartsWith("ERROR:", StringComparison.Ordinal)) ?? message;
        bool Contains(params string[] values) => values.Any(value => original.Contains(value, StringComparison.OrdinalIgnoreCase));
        var code = Contains("sign in", "log in", "login", "private video", "DRM", "age-restricted", "members-only", "authentication") ? "Access"
            : Contains("HTTP Error 403", "HTTP Error 410", "signature expired") ? "StreamExpired"
            : Contains("requested format is not available", "no video formats found", "requested format not available") ? "FormatGone"
            : Contains("unsupported url", "no suitable extractor") ? "Unsupported" : "Source";
        var detail = SourceId().Replace(Urls().Replace(original, "[URL]"), "$1").Trim();
        var instructions = detail.IndexOf(". Use --", StringComparison.OrdinalIgnoreCase);
        if (code == "Access" && instructions >= 0)
            detail = detail[..(instructions + 1)];
        if (detail.Length > 440) detail = detail[..440];
        return new(code, string.IsNullOrWhiteSpace(detail) ? "yt-dlp did not return media." : detail);
    }

    [GeneratedRegex(@"(?i)https?://[^\s'""<>]+")]
    private static partial Regex Urls();
    [GeneratedRegex(@"^(ERROR: \[[^\]\r\n]+\]) [A-Za-z0-9][A-Za-z0-9._-]{0,127}:")]
    private static partial Regex SourceId();
}
