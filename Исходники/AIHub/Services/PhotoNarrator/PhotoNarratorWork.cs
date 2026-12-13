using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.LyricVideo;
using AIHub.Services.VideoEditor;

namespace AIHub.Services.PhotoNarrator;

internal sealed record NarratorJob(string Id, string Folder, NarratorImage Portrait, NarratorImage? Background,
    NarratorImage? Frame, NarratorAudio Audio, NarratorGuide Guide, JsonElement Annotation, string? MarkMethod,
    IReadOnlyDictionary<NarratorLayer, NarratorTransform> Transforms, string Destination, string? ReplaceHash,
    string Language, int Seed, DateTimeOffset CreatedUtc);

internal static class PhotoNarratorWork
{
    internal const string Kind = "photo.narrator";
    private static readonly JsonSerializerOptions GeometryJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static (int Width, int Height) Canvas(NarratorImage image)
    {
        var scale = Math.Min(720d / Math.Min(image.Width, image.Height), 4096d / Math.Max(image.Width, image.Height));
        return (Math.Max(2, 2 * (int)Math.Round(image.Width * scale / 2)), Math.Max(2, 2 * (int)Math.Round(image.Height * scale / 2)));
    }

    internal static Task<string> RunAsync(NarratorJob job, Action<string, double?> status, CancellationToken token,
        BackgroundOperationState? restored = null)
    {
        if (!Guid.TryParseExact(job.Id, "N", out _) || !Path.IsPathFullyQualified(job.Folder) ||
            !Path.IsPathFullyQualified(job.Destination) ||
            !Path.GetExtension(job.Destination).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
            job.Transforms.Values.Any(t => !double.IsFinite(t.X) || !double.IsFinite(t.Y) ||
                !double.IsFinite(t.Scale) || t.Scale is < 1 or > 2000 ||
                !double.IsFinite(t.Angle) || Math.Abs(t.Angle) > 180))
            throw new InvalidDataException("PhotoNarrator.InvalidJob");
        var localization = new LocalizationService();
        localization.Load(job.Language);
        return ApplicationBackgroundOperations.RunAsync(Kind, localization.T("PhotoNarrator.Title"), job.Destination,
            job, ct => ExecuteAsync(job, status, ct), token, restored, plannedMediaOutput: job.Destination);
    }

    internal static Task<string> RestoreAsync(BackgroundOperationState state, CancellationToken token) =>
        RunAsync(state.Input.Deserialize<NarratorJob>() ?? throw new InvalidDataException("PhotoNarrator.InvalidJob"),
            (_, _) => { }, token, state);

    private static async Task<string> ExecuteAsync(NarratorJob job, Action<string, double?> status, CancellationToken token)
    {
        var (width, height) = Canvas(job.Portrait);
        await VideoRuntime.PrepareAsync(token);
        if (File.Exists(job.Destination) && await IsOurVideoAsync(job.Destination, job.Id, width, height, token))
            return job.Destination;
        var temporary = Path.Combine(Path.GetDirectoryName(job.Destination)!, ".lopata-narrator-" + job.Id + ".mp4");
        try
        {
            await PhotoNarratorRuntime.PrepareImagesAsync(false, token);
            string? guide;
            var split = job.Guide is NarratorGuide.Voice or NarratorGuide.Other;
            if (split)
            {
                status("PhotoNarrator.Separating", null);
                var layers = await PhotoNarratorSession.LayersAsync(job.Audio, line =>
                {
                    if (PhotoNarratorSession.SeparationProgress(line) is { } fraction)
                        status("PhotoNarrator.Separating", fraction);
                    Record(line);
                }, token);
                guide = job.Guide == NarratorGuide.Voice ? layers.Voice : layers.Other;
            }
            else guide = job.Guide == NarratorGuide.Source ? job.Audio.Path : null;

            var models = new List<OutputModelUse>();
            if (job.MarkMethod?.StartsWith("human", StringComparison.Ordinal) == true)
                models.Add(new(PhotoNarratorRuntime.FaceId, PhotoNarratorRuntime.Face.Name, PhotoNarratorRuntime.FaceRevision, "mouth and eyes"));
            if (split)
                models.Add(new(MusicStemsCatalog.ModelId, "HT-Demucs", MusicStemsCatalog.ModelRevision, "audio separation"));
            var tags = new OutputProvenance
            {
                Scenario = Kind, CreatedUtc = job.CreatedUtc, ExportedUtc = DateTimeOffset.UtcNow,
                ModelHistory = "recorded", Models = models.ToArray()
            };
            var transforms = JsonSerializer.SerializeToElement(job.Transforms.ToDictionary(
                item => item.Key.ToString().ToLowerInvariant(), item => item.Value), GeometryJson);
            File.Delete(temporary);
            status("PhotoNarrator.Rendering", 0);
            await PhotoNarratorRuntime.CallAsync(job.Folder, new
            {
                mode = "render", size = new[] { width, height }, image = job.Portrait.Path,
                background = job.Background?.Path, frame = job.Frame?.Path, audio = job.Audio.Path, guide,
                annotation = job.Annotation, transforms, output = temporary, ffmpeg = PhotoNarratorRuntime.Ffmpeg,
                seed = job.Seed, run = job.Id, provenance = tags.Json()
            }, line =>
            {
                if (line.StartsWith("progress=", StringComparison.Ordinal) &&
                    double.TryParse(line.AsSpan(9), CultureInfo.InvariantCulture, out var value))
                    status("PhotoNarrator.Rendering", value);
                else Record(line);
            }, token);
            if (!await IsOurVideoAsync(temporary, job.Id, width, height, token))
                throw new InvalidDataException("PhotoNarrator.InvalidVideo");
            var exists = File.Exists(job.Destination);
            if (exists && (job.ReplaceHash is null ||
                job.ReplaceHash != await ClipRuntime.HashAsync(job.Destination, token)))
                throw new IOException("PhotoNarrator.OutputChanged");
            token.ThrowIfCancellationRequested();
            File.Move(temporary, job.Destination, overwrite: exists);
            return job.Destination;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Record(string line) => OwnedProcessRegistry.Log("photo_narrator_worker", Kind, detail: line);

    private static async Task<bool> IsOurVideoAsync(string path, string id, int width, int height, CancellationToken token)
    {
        string text;
        try
        {
            text = await VideoRuntime.RunAsync(true, ["-v", "error", "-show_entries",
                "stream=codec_name,width,height,duration:format_tags", "-of", "json", path], token);
        }
        catch (IOException) { return false; }
        using var proof = JsonDocument.Parse(text);
        var streams = proof.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        if (streams.Length != 2 || streams[0].GetProperty("codec_name").GetString() != "h264" ||
            streams[0].GetProperty("width").GetInt32() != width || streams[0].GetProperty("height").GetInt32() != height ||
            streams[1].GetProperty("codec_name").GetString() != "aac") return false;
        var format = proof.RootElement.GetProperty("format");
        if (!format.TryGetProperty("tags", out var tags)) return false;
        var facts = tags.EnumerateObject().ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);
        return facts.TryGetValue("LOPATA_NARRATOR_RUN", out var run) && run.GetString() == id &&
            facts.ContainsKey("LOPATA_VIDEO") &&
            double.TryParse(streams[0].GetProperty("duration").GetString(), CultureInfo.InvariantCulture, out var video) &&
            double.TryParse(streams[1].GetProperty("duration").GetString(), CultureInfo.InvariantCulture, out var audio) &&
            Math.Abs(video - audio) <= 1d / 24 + .004;
    }
}
