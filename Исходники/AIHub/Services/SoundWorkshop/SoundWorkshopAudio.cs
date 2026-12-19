using System.IO;
using System.Runtime.InteropServices;
using AIHub.Models;
using NAudio.Wave;

namespace AIHub.Services;

/// <summary>One interleaved stereo clock for all inputs, preview and export.</summary>
internal static partial class SoundWorkshopAudio
{
    internal const int Rate = 44100;
    private const int BytesPerFrame = 4;
    private static MusicAudioRuntime Runtime => MusicAudioRuntime.Default;

    public static async Task<float[]> LoadAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var operation = ComponentAudit.CaptureOperation();
        path = AudioPath(path);
        using var snapshot = File.OpenRead(path);
        await Runtime.PrepareAsync(token);
        using var scratch = new Scratch();
        var decoded = scratch.FilePath("input.wav");
        try
        {
            var input = await InspectAsync(path, token).ConfigureAwait(false);
            await DecodeAsync(path, decoded, Rate, token);
            return await Task.Run(() => ReadSamples(decoded, input, token), token);
        }
        catch (InvalidDataException ex) when (!ex.Message.StartsWith("SoundWorkshop.Audio.", StringComparison.Ordinal))
        {
            throw new InvalidDataException("SoundWorkshop.Audio.Invalid", ex);
        }
    }

    private static string AudioPath(string path)
    {
        try { return new AudioShellRequest(Guid.NewGuid().ToString("N"), [path]).Validate().Paths[0]; }
        catch (InvalidDataException ex) { throw new InvalidDataException("SoundWorkshop.Audio.Invalid", ex); }
    }

    private static async Task<AudioConversionInfo> InspectAsync(string path, CancellationToken token)
    {
        var info = await new AudioConversionService(Runtime).InspectAsync(path, token);
        // A single interleaved array is the editor contract. Check again on the actual decoded data.
        if (!double.IsFinite(info.Duration) || info.Duration * Rate * 2 > Array.MaxLength)
            throw new InvalidDataException("SoundWorkshop.Audio.TooLong");
        return info;
    }

    private static Task DecodeAsync(string path, string destination, int rate, CancellationToken token) =>
        Runtime.RunAsync(false, ["-nostdin", "-v", "error", "-xerror", "-n", "-i", path, "-map", "0:a:0",
            "-map_metadata", "-1", "-c:a", "pcm_s16le", "-ar", rate.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-ac", "2", "-f", "wav", destination], token);

    private static WaveFileReader OpenPcm(string path)
    {
        var reader = new WaveFileReader(path);
        var fmt = reader.WaveFormat;
        if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.SampleRate == Rate && fmt.Channels == 2 &&
            fmt.BitsPerSample == 16 && reader.Length > 0 && reader.Length % BytesPerFrame == 0) return reader;
        reader.Dispose();
        throw new InvalidDataException("SoundWorkshop.Audio.Invalid");
    }

    private static float[] ReadSamples(string path, AudioConversionInfo info, CancellationToken token)
    {
        using var input = OpenPcm(path);
        if (input.Length / 2 > Array.MaxLength) throw new InvalidDataException("SoundWorkshop.Audio.TooLong");
        // MP3 without a seek table has an estimated container duration only.
        if (info.Codec != "mp3" && Math.Abs(input.Length / (double)(Rate * BytesPerFrame) - info.Duration) > .1)
            throw new InvalidDataException("SoundWorkshop.Audio.Invalid");
        var samples = new float[input.Length / 2];
        var block = new byte[65536];
        for (var start = 0; start < samples.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(block.Length / 2, samples.Length - start);
            input.ReadExactly(block, 0, count * 2);
            var pcm = MemoryMarshal.Cast<byte, short>(block);
            for (var i = 0; i < count; ++i) samples[start + i] = pcm[i] / 32768f;
            start += count;
        }
        return samples;
    }

    private static void WriteSamples(string path, float[] samples, CancellationToken token)
    {
        if (samples.Length == 0 || samples.Length % 2 != 0) throw new InvalidDataException("SoundWorkshop.Audio.Invalid");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var output = new WaveFileWriter(file, new WaveFormat(Rate, 16, 2));
        var bytes = new byte[65536];
        var block = MemoryMarshal.Cast<byte, short>(bytes.AsSpan());
        for (var start = 0; start < samples.Length;)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(block.Length, samples.Length - start);
            for (var i = 0; i < count; ++i)
            {
                var sample = samples[start + i];
                if (!float.IsFinite(sample) || Math.Abs(sample) > 1)
                    throw new InvalidDataException("SoundWorkshop.Audio.Clipping");
                block[i] = (short)Math.Min(short.MaxValue, MathF.Round(sample * 32768f));
            }
            output.Write(bytes, 0, count * 2);
            start += count;
        }
    }

    // Export workspaces live on the destination volume so publication is a single non-replacing rename.
    private sealed class Scratch : IDisposable
    {
        private readonly DirectoryInfo _root;
        public Scratch(string? parent = null)
        {
            parent ??= ManagedWorkStorage.Current.ScratchRoot("SoundWorkshop");
            _root = Directory.CreateDirectory(Path.Combine(parent, ".lopata-audio-" + Guid.NewGuid().ToString("N")));
        }
        public string FilePath(string name) => Path.Combine(_root.FullName, name);
        public void Dispose()
        {
            try { _root.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { OwnedProcessRegistry.Log("sound_workshop_scratch_cleanup_failed", "SoundWorkshop"); }
        }
    }
}
