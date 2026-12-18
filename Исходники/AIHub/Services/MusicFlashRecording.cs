using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;

namespace AIHub.Services;

/// <summary>Prompt the native continuation with one sung excerpt, then publish only the new part.</summary>
internal sealed class MusicFlashRecording : IDisposable
{
    private const int Rate = MusicFlashResingRecipe.FramesPerSecond;
    private const int Stride = MusicFlashResingRecipe.BytesPerFrame;
    private const string Failed = "Music.Transform.FlashInputFailed";
    private readonly string _prefix;
    private readonly string _target;
    private int[] _codes = [];
    internal int Frames => _codes.Length;
    internal string Latent => _prefix + ".vae";

    private MusicFlashRecording(string requestPath, string target)
    {
        _prefix = requestPath + "." + Guid.NewGuid().ToString("N") + ".sample";
        _target = target;
    }

    internal static object Describe(MusicAudioTask task, MusicGenerationVariant variant) =>
        task.Mode == MusicAudioTaskMode.Cover
            ? new { tool = MusicFlashRuntime.Transcriber, engine = MusicFlashCatalog.SourceRevision,
                weights = MusicCoverScoreCatalog.Entries.Select(e => new { e.Id, e.Sha256 }),
                score = variant.PlanHash, chords = task.KeepHarmony }
            : new { tool = MusicFlashRuntime.Tokenizer, encoder = MusicFlashRuntime.Codec, engine = MusicFlashCatalog.SourceRevision,
                weights = new[] { MusicFlashInputCatalog.EncoderFile, MusicFlashInputCatalog.TokenizerFile },
                revision = MusicFlashCatalog.ModelRevision, referenceRemoved = true };

    internal static string SampleLyrics(string words)
    {
        words = words.Trim();
        return words.StartsWith('[') ? words : "[Verse 1]\n" + words;
    }

    internal static async Task<MusicFlashRecording> PrepareAsync(string root, string model, MusicAudioTask task,
        JsonObject body, string requestPath, Action<string> log, CancellationToken token)
    {
        var source = task.Source!;
        await MusicAudioTaskFiles.VerifyAsync(source, token);
        await MusicFlashRuntime.VerifyAudioInputAsync(token);
        await MusicFlashInputCatalog.PrepareAsync(root, false, null, token);
        var directory = MusicFlashInputCatalog.DirectoryPath(root);
        var sample = new MusicFlashRecording(requestPath, body["lyrics"]!.GetValue<string>());
        var words = SampleLyrics(task.SourceLyrics);
        var caption = body["caption"]!.GetValue<string>();
        var text = sample._prefix + ".txt";
        var csv = sample._prefix + ".csv";
        static string P(string path) => MusicFlashWorker.NativePath(path);
        try
        {
            await File.WriteAllTextAsync(text, words, token);
            await MusicFlashCoverScoreWorker.RunToolAsync(MusicFlashRuntime.Codec, [
                "--encoder", P(Path.Combine(directory, MusicFlashInputCatalog.EncoderFile)), "--encode",
                "-i", P(source.Path), "-o", P(sample.Latent)], log, token);
            await MusicFlashCoverScoreWorker.RunToolAsync(MusicFlashRuntime.Tokenizer, [
                "--lm", P(Path.Combine(model, MusicFlashCatalog.LmFile)),
                "--tokenizer", P(Path.Combine(directory, MusicFlashInputCatalog.TokenizerFile)),
                "--latent", P(sample.Latent), "--lyrics", P(text), "--caption", caption, "--out", P(csv)], log, token);

            var all = MusicFlashRequest.ReadCodes(new JsonObject { ["music_tokens"] = (await File.ReadAllTextAsync(csv, token)).Trim() }, Failed);
            if (all.Length < 5 * Rate || all.Length > 30 * Rate + 1 ||
                new FileInfo(sample.Latent).Length != all.Length * Stride) throw new InvalidDataException(Failed);
            // The engine locks pairs of frames. Do not leave an odd tail for its crossfade.
            sample._codes = all[..(all.Length & ~1)];
            if (all.Length != sample.Frames)
            {
                using var output = File.OpenWrite(sample.Latent);
                output.SetLength(sample.Frames * Stride);
            }
            body["source_tokens"] = string.Join(',', sample._codes);
            body["source_start"] = 0;
            body["source_end"] = -1;
            var target = sample._target.TrimStart();
            body["lyrics"] = words + "\n\n" + (target.StartsWith('[') ? target : "[Verse 2]\n" + target);
            var seconds = body["duration"]!.GetValue<int>();
            if (seconds > 0)
                body["duration"] = Math.Min(MusicFlashCatalog.MaximumDuration, seconds + sample.Frames / (double)Rate);
            log($"[Flash] Style and voice · {sample.Frames} reference frames");
            return sample;
        }
        catch { sample.Dispose(); throw; }
    }

    // Audio, codes and latent frames must continue to refer to the same point in time for re-singing and replay.
    internal async Task RemoveSampleAsync(string output, string latent, string replay, JsonObject settings, CancellationToken token)
    {
        var codes = MusicFlashRequest.ReadCodes(settings, Failed);
        var tail = codes.Length - Frames;
        if (tail < 2 || !codes.AsSpan(0, Frames).SequenceEqual(_codes) ||
            new FileInfo(latent).Length != codes.Length * Stride) throw new InvalidDataException(Failed);
        token.ThrowIfCancellationRequested();
        var pcm = MusicPcm16.Read(output);
        const int BytesPerCode = 48000 / Rate * 4;
        if (pcm.Length != codes.Length * BytesPerCode) throw new InvalidDataException(Failed);
        var audio = pcm[(Frames * BytesPerCode)..];
        FadeStart(audio);
        MusicPcm16.Write(output, audio, replaceOwned: true);
        var vae = await File.ReadAllBytesAsync(latent, token);
        await File.WriteAllBytesAsync(latent, vae.AsMemory(Frames * Stride), token);
        settings["lyrics"] = _target;
        settings["music_tokens"] = string.Join(',', codes.AsSpan(Frames).ToArray());
        foreach (var key in new[] { "source_start", "source_end", "source_tokens" }) settings.Remove(key);
        var duration = tail / (double)Rate;
        settings["duration"] = duration;
        if (settings["plan"]?.GetValue<string>() is { } plan)
            settings["plan"] = string.Join('\n', plan.Split('\n').Select(line =>
                line.StartsWith("duration:", StringComparison.Ordinal) ? "duration: " + duration.ToString(CultureInfo.InvariantCulture) : line));
        await File.WriteAllTextAsync(replay, settings.ToJsonString(), token);
    }

    internal static void FadeStart(Span<byte> pcm, int offset = 0)
    {
        const int Ramp = 480; // 10 ms, stereo PCM16
        for (var i = 0; i < pcm.Length / 4 && offset + i < Ramp; i++)
            for (var channel = 0; channel < 2; channel++)
            {
                var value = pcm.Slice(i * 4 + channel * 2, 2);
                BinaryPrimitives.WriteInt16LittleEndian(value, (short)(BinaryPrimitives.ReadInt16LittleEndian(value) * (offset + i) / Ramp));
            }
    }

    public void Dispose()
    {
        File.Delete(_prefix + ".txt");
        File.Delete(_prefix + ".csv");
        File.Delete(Latent);
    }
}
