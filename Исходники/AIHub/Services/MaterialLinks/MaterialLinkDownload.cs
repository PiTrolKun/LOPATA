using System.IO;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Services.VideoUpscale;
using Lopata.Updates;

namespace AIHub.Services.MaterialLinks;

internal static partial class MaterialLinkDownload
{
    internal static async Task<MaterialOutput> SaveAsync(MaterialJob job, MaterialInfo info, MaterialChoice choice,
        Action<double?, double?, double?> progress, CancellationToken token)
    {
        var folder = MaterialLinkInput.Folder(job.Folder);
        var format = MaterialLinkMetadata.SelectFormat(info, choice);
        var caption = choice.Kind == MaterialKind.Subtitles || choice.Kind == MaterialKind.Text && info.PostText is null
            ? MaterialLinkMetadata.SelectCaption(info, choice) : null;
        var key = $"{choice.Kind}-{format?.Id ?? caption?.Language ?? "file"}-{(caption?.Automatic == true ? "auto" : "original")}";
        var work = Path.Combine(folder, ".lopata-link-" + job.Id.ToString("N"), key);
        SafeUpdatePath.RejectLinks(work);
        Directory.CreateDirectory(work);
        var provenance = new OutputProvenance { Scenario = "material-link/" + choice.Kind.ToString().ToLowerInvariant() };
        string source;
        switch (choice.Kind)
        {
            case MaterialKind.Video:
            case MaterialKind.Audio:
                source = await SaveMediaAsync(job, info, choice.Kind, format!, work, provenance, progress, token);
                break;
            case MaterialKind.Subtitles:
            case MaterialKind.Text:
                if (choice.Kind == MaterialKind.Text && info.PostText is { } postText)
                {
                    source = Path.Combine(work, "post.txt");
                    await File.WriteAllTextAsync(source, $"LOPATA {provenance.Json()}\n\n{postText}", token);
                }
                else source = await SaveCaptionAsync(job, choice.Kind, caption!, work, provenance, info.ResolvedMetadata, token);
                break;
            case MaterialKind.Cover:
                if (info.Cover is null) throw new MaterialLinkException("FormatGone", "The source does not provide a cover.");
                await MaterialLinkProcess.RunAsync(job, ["--skip-download", "--write-thumbnail", "-o", Template(work, "cover")], null, token, info.ResolvedMetadata);
                source = Find(work, "cover", ["jpg", "jpeg", "png", "webp", "avif", "gif"]);
                await VerifyCoverAsync(source, token);
                break;
            case MaterialKind.Metadata:
                source = Path.Combine(work, "metadata.json");
                await File.WriteAllTextAsync(source, JsonSerializer.Serialize(new
                {
                    provenance, info.Title, info.Description, info.Duration, info.Chapters
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), token);
                break;
            default:
                throw new MaterialLinkException("FormatGone", "Unknown material type.");
        }

        var bytes = new FileInfo(source).Length;
        if (bytes == 0) throw new MaterialLinkException("Output", "The source returned an empty file.");
        var reported = format;
        if (format is not null)
            reported = await ProbeAsync(source, format, choice.Kind, token);
        var invalid = Path.GetInvalidFileNameChars();
        var title = new string(info.Title.Take(70).Where(c => !char.IsControl(c) && !invalid.Contains(c)).ToArray()).Trim(' ', '.');
        if (title.Length == 0) title = "LOPATA";
        var name = $"{title} [{job.Id.ToString("N")[..10]}-{key}]";
        var extension = Path.GetExtension(source);
        token.ThrowIfCancellationRequested();
        var final = Path.Combine(folder, name + extension);
        for (var copy = 2; File.Exists(final); copy++) final = Path.Combine(folder, $"{name} ({copy}){extension}");
        File.Move(source, final);
        // A successful selection can leave downloaded tracks behind after a lossless remux.
        foreach (var file in Directory.EnumerateFiles(work))
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        TryRemoveEmpty(work);
        TryRemoveEmpty(Path.GetDirectoryName(work)!);
        return new(choice, final, bytes, reported?.Id, reported?.Width, reported?.Height, reported?.Fps,
            reported?.AudioKbps, caption?.Language ?? reported?.Language, info.Provider);
    }

    private static async Task<string> SaveMediaAsync(MaterialJob job, MaterialInfo info, MaterialKind kind,
        MaterialFormat chosen, string work, OutputProvenance provenance, Action<double?, double?, double?> progress, CancellationToken token)
    {
        await UpscaleFfmpeg.PrepareAsync(token);
        var file = await DownloadFormatAsync(job, chosen, work, "track", progress, info.ResolvedMetadata, token);
        if (kind == MaterialKind.Video && !chosen.HasAudio)
        {
            var audio = info.Audio.FirstOrDefault(a => !a.HasVideo && (chosen.Extension == "mp4" ? a.Extension == "m4a" : a.Extension == chosen.Extension))
                ?? info.Audio.FirstOrDefault(a => a.Id != chosen.Id);
            if (audio is null) return file; // An intrinsically silent source has no audio track to add.
            var soundtrack = await DownloadFormatAsync(job, audio, work, "sound", progress, info.ResolvedMetadata, token);
            var merged = Path.Combine(work, "assembled.mkv");
            await UpscaleFfmpeg.RunAsync(false, ["-nostdin", "-v", "error", "-y", "-protocol_whitelist", "file,pipe", "-i", file,
                "-protocol_whitelist", "file,pipe", "-i", soundtrack, "-map", "0:v:0", "-map", "1:a:0", "-c", "copy",
                "-metadata", "comment=" + provenance.Json(), merged], token);
            return merged;
        }
        if (kind == MaterialKind.Audio && chosen.HasVideo)
        {
            var extracted = Path.Combine(work, "extracted.mka");
            await UpscaleFfmpeg.RunAsync(false, ["-nostdin", "-v", "error", "-y", "-protocol_whitelist", "file,pipe", "-i", file,
                "-map", "0:a:0", "-c:a", "copy", "-metadata", "comment=" + provenance.Json(), extracted], token);
            return extracted;
        }
        return file;
    }

    private static async Task<string> DownloadFormatAsync(MaterialJob job, MaterialFormat format, string work, string prefix,
        Action<double?, double?, double?> progress, string? resolvedMetadata, CancellationToken token)
    {
        if (format.Id.StartsWith("cobalt-", StringComparison.Ordinal))
            return await MaterialLinkCobalt.DownloadAsync(format, Path.Combine(work, prefix + ".mp4"), progress, token);
        var output = await MaterialLinkProcess.RunAsync(job, ["--continue", "--no-overwrites", "--abort-on-unavailable-fragments",
            "--format", format.Id, "-o", Template(work, prefix), "--print", "after_move:%(filepath)j"], progress, token, resolvedMetadata);
        var path = output.Split('\n').LastOrDefault(line => line.StartsWith('"'));
        if (path is not null && JsonSerializer.Deserialize<string>(path) is { } file && File.Exists(file)
            && Path.GetDirectoryName(Path.GetFullPath(file))!.Equals(work, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(file).StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase))
            return file;
        throw new MaterialLinkException("Output", "The downloader did not report a finished media file.");
    }

    private static async Task<string> SaveCaptionAsync(MaterialJob job, MaterialKind kind, MaterialCaption caption, string work,
        OutputProvenance provenance, string? resolvedMetadata, CancellationToken token)
    {
        await MaterialLinkProcess.RunAsync(job, ["--skip-download", caption.Automatic ? "--write-auto-subs" : "--write-subs",
            "--sub-langs", "^" + Regex.Escape(caption.Language) + "$", "--sub-format", kind == MaterialKind.Text ? "vtt/srt" : "vtt/srt/best",
            "-o", Template(work, "captions")], null, token, resolvedMetadata);
        var downloaded = Find(work, "captions", caption.Extensions);
        if (kind == MaterialKind.Subtitles) return downloaded;

        var text = await File.ReadAllTextAsync(downloaded, token);
        var body = CaptionText(text);
        if (body.Length == 0) throw new MaterialLinkException("Output", "No subtitle text was found.");
        var output = Path.Combine(work, "captions.txt");
        await File.WriteAllTextAsync(output, $"LOPATA {provenance.Json()}\n\n{body}", token);
        return output;
    }

    internal static string CaptionText(string captions)
    {
        var lines = new List<string>();
        foreach (var block in captions.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var rows = block.Split('\n');
            var time = Array.FindIndex(rows, line => line.Contains(" --> ", StringComparison.Ordinal));
            if (time < 0 || rows[0].StartsWith("NOTE", StringComparison.Ordinal)) continue;
            foreach (var row in rows.Skip(time + 1))
            {
                var text = WebUtility.HtmlDecode(CaptionTags().Replace(row, "")).Trim();
                if (text.Length != 0 && (lines.Count == 0 || lines[^1] != text)) lines.Add(text);
            }
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string Template(string directory, string prefix) => Path.Combine(directory.Replace("%", "%%"), prefix + ".%(ext)s");

    private static string Find(string directory, string prefix, IReadOnlyCollection<string> extensions) =>
        Directory.EnumerateFiles(directory, prefix + ".*")
            .FirstOrDefault(path => extensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase))
        ?? throw new MaterialLinkException("Output", "The downloader did not return the selected material.");

    private static async Task<MaterialFormat> ProbeAsync(string path, MaterialFormat format, MaterialKind kind, CancellationToken token)
    {
        using var probe = JsonDocument.Parse(await UpscaleFfmpeg.RunAsync(true, ["-v", "error", "-protocol_whitelist", "file,pipe",
            "-show_streams", "-of", "json", path], token));
        var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var relevant = streams.FirstOrDefault(stream => MaterialLinkMetadata.Text(stream, "codec_type") == (kind == MaterialKind.Video ? "video" : "audio"));
        if (relevant.ValueKind != JsonValueKind.Object)
            throw new MaterialLinkException("Output", "The saved file has no expected media stream.");
        var audio = streams.FirstOrDefault(stream => MaterialLinkMetadata.Text(stream, "codec_type") == "audio");
        var bitrate = double.TryParse(MaterialLinkMetadata.Text(audio, "bit_rate"), CultureInfo.InvariantCulture, out var value) && value > 0
            ? value / 1000 : format.AudioKbps;
        var ratio = MaterialLinkMetadata.Text(relevant, "avg_frame_rate")?.Split('/');
        double? fps = ratio is { Length: 2 } && double.TryParse(ratio[0], CultureInfo.InvariantCulture, out var num)
            && double.TryParse(ratio[1], CultureInfo.InvariantCulture, out var den) && num > 0 && den > 0 ? num / den : format.Fps;
        return format with { Width = MaterialLinkMetadata.Integer(relevant, "width"), Height = MaterialLinkMetadata.Integer(relevant, "height"),
            Fps = kind == MaterialKind.Video ? fps : null, AudioKbps = bitrate };
    }

    private static async Task VerifyCoverAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        var header = new byte[12];
        await stream.ReadExactlyAsync(header, token);
        if (!(header.AsSpan(0, 3).SequenceEqual(new byte[] { 0xff, 0xd8, 0xff }) || header.AsSpan(1, 3).SequenceEqual("PNG"u8)
            || header.AsSpan(0, 3).SequenceEqual("GIF"u8) || header.AsSpan(8, 4).SequenceEqual("WEBP"u8)
            || header.AsSpan(4, 4).SequenceEqual("ftyp"u8)))
            throw new MaterialLinkException("Output", "The saved cover is not a supported image.");
    }

    private static void TryRemoveEmpty(string directory)
    {
        try { Directory.Delete(directory); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex CaptionTags();
}
