using System.IO;
using System.Text.Json;
using AIHub.Services.VideoEditor;

namespace AIHub.Services.PhotoNarrator;

internal enum NarratorLayer { Background, Portrait, Frame }
internal enum NarratorGuide { Voice, Other, Source, Silent }

internal sealed record NarratorTransform(double X = 0, double Y = 0, double Scale = 100, double Angle = 0, bool Mirror = false);
internal sealed record NarratorImage(string Path, int Width, int Height, string Name, bool PreferDrawing);
internal sealed record NarratorAudio(string Path, string Folder, string Name, double Seconds);
internal sealed record NarratorAudioLayers(string Voice, string Other);
internal sealed record NarratorMotion(int[] Mouth, int[] Eyes, int Fps)
{
    internal double? FirstSpeech()
    {
        var active = 0;
        for (var i = 0; i < Mouth.Length; i++)
        {
            active = Mouth[i] >= 3 ? active + 1 : 0;
            if (active == 5) return (double)(i - 4) / Fps;
        }
        return null;
    }
}

internal sealed class PhotoNarratorSession
{
    internal string Folder { get; } = Path.Combine(ManagedWorkStorage.Current.ScratchRoot("PhotoNarrator"), Guid.NewGuid().ToString("N"));
    internal Action<string> Log { get; } = line => OwnedProcessRegistry.Log("photo_narrator_worker", PhotoNarratorWork.Kind, detail: line);

    internal async Task<NarratorImage> ReadImageAsync(string path, CancellationToken token)
    {
        await PhotoNarratorRuntime.PrepareImagesAsync(false, token);
        var image = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".png");
        var proof = await PhotoNarratorRuntime.CallAsync(Folder, new { mode = "normalize", source = path, image }, Log, token);
        return new(image, proof.GetProperty("width").GetInt32(), proof.GetProperty("height").GetInt32(),
            Path.GetFileName(path), proof.GetProperty("preferDrawing").GetBoolean());
    }

    internal async Task<(JsonElement? Annotation, string? Method)> MarkAsync(NarratorImage image, double[]? hint, CancellationToken token)
    {
        var proof = await PhotoNarratorRuntime.CallAsync(Folder, new
        {
            mode = "mark", image = image.Path, model = PhotoNarratorRuntime.FacePath(new ComponentManager()),
            hint, preferDrawing = image.PreferDrawing
        }, Log, token);
        return proof.TryGetProperty("annotation", out var annotation)
            ? (annotation.Clone(), proof.GetProperty("method").GetString()) : (null, null);
    }

    internal static string? GuidePath(NarratorAudio audio, NarratorAudioLayers? layers, NarratorGuide role) => role switch
    {
        NarratorGuide.Voice => layers?.Voice,
        NarratorGuide.Other => layers?.Other,
        NarratorGuide.Source => audio.Path,
        _ => null
    };

    internal async Task<NarratorMotion> MotionAsync(NarratorAudio audio, string? guide, JsonElement annotation,
        int seed, CancellationToken token)
    {
        await VideoRuntime.PrepareAsync(token);
        var proof = await PhotoNarratorRuntime.CallAsync(Folder, new
        {
            mode = "motion", audio = audio.Path, guide, annotation, ffmpeg = PhotoNarratorRuntime.Ffmpeg, seed
        }, Log, token);
        return new(proof.GetProperty("mouth").Deserialize<int[]>()!,
            proof.GetProperty("eyes").Deserialize<int[]>()!, proof.GetProperty("fps").GetInt32());
    }

    internal async Task<NarratorAudio> ReadAudioAsync(string path, CancellationToken token)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Folder, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // The audio bundle accepts input codecs that the capture encoder does not include.
            // Keep the full mix and its channel layout in a local, immutable PCM snapshot.
            var copy = Path.Combine(folder, "original.wav");
            var codec = MusicAudioRuntime.Default;
            await codec.PrepareAsync(token);
            await codec.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-protocol_whitelist", "file,pipe",
                "-i", path, "-map", "0:a:0", "-map_metadata", "-1", "-c:a", "pcm_s16le", copy], token);
            var probe = await codec.RunAsync(true, ["-v", "error", "-select_streams", "a:0", "-show_entries",
                "stream=codec_type:format=duration", "-of", "json", copy], token);
            using var info = JsonDocument.Parse(probe);
            if (info.RootElement.GetProperty("streams").GetArrayLength() != 1 ||
                !double.TryParse(info.RootElement.GetProperty("format").GetProperty("duration").GetString(),
                    System.Globalization.CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds) || seconds <= 0)
                throw new InvalidDataException("PhotoNarrator.AudioInvalid");
            return new(copy, folder, Path.GetFileName(path), seconds);
        }
        catch { PhotoNarratorRuntime.Clean(folder); throw; }
    }

    internal static async Task<NarratorAudioLayers> LayersAsync(NarratorAudio audio, Action<string> log, CancellationToken token)
    {
        var receipt = Path.Combine(audio.Folder, "layers.json");
        if (File.Exists(receipt))
        {
            var ready = JsonSerializer.Deserialize<NarratorAudioLayers>(await File.ReadAllTextAsync(receipt, token));
            if (ready is not null && File.Exists(ready.Voice) && File.Exists(ready.Other)) return ready;
        }
        var manager = new ComponentManager();
        if (ComponentCatalog.ResolveDependencies([MusicStemsCatalog.ModelId]).Any(entry =>
                entry.HealthCheckRelativePath is { Length: > 0 } check &&
                !File.Exists(Path.Combine(manager.GetInstallDirectory(entry), check))))
            throw new PhotoNarratorComponentsRequiredException();
        var attempt = Directory.CreateDirectory(Path.Combine(audio.Folder, Guid.NewGuid().ToString("N"))).FullName;
        var temporary = Path.Combine(attempt, "layers.json");
        try
        {
            var pcm = Path.Combine(attempt, "decoded.wav");
            var codec = MusicAudioRuntime.Default;
            await codec.PrepareAsync(token);
            await codec.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-protocol_whitelist", "file,pipe",
                "-i", audio.Path, "-map", "0:a:0", "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", pcm], token);
            var worker = new MusicStemsWorker("cpu");
            var output = await worker.SeparateAsync(pcm, await MusicOutputPublisher.HashAsync(pcm, token),
                Path.Combine(attempt, "separated"), log, token);
            var layers = new NarratorAudioLayers(output.VoicePcm, output.MusicPcm);
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(layers), token);
            File.Move(temporary, receipt, overwrite: true);
            File.Delete(pcm);
            return layers;
        }
        catch { PhotoNarratorRuntime.Clean(attempt); throw; }
    }

    internal static double? SeparationProgress(string line)
    {
        const string prefix = "[Stems] ";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var counts = line[prefix.Length..].Split('/', 2);
        return counts.Length == 2 && int.TryParse(counts[0], out var done) &&
            int.TryParse(counts[1], out var total) && total > 0 ? Math.Clamp((double)done / total, 0, 1) : null;
    }
}
