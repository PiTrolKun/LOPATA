using System.IO;
using System.Runtime.InteropServices;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>Two passes keep a shared gain for both outputs without retaining six entire float tracks.</summary>
internal static class MusicSixStemMix
{
    private static readonly string[] Roles = ["vocals", "drums", "bass", "other", "guitar", "piano"];
    private const int Block = 16384;

    internal static double Write(string directory, long expectedFrames, string voice, string music, CancellationToken token)
    {
        if (Directory.EnumerateFiles(directory, "*.wav").Count() != Roles.Length)
            throw InvalidAudio();
        var tracks = new List<FileStream>();
        try
        {
            foreach (var role in Roles)
            {
                var file = Path.Combine(directory, role + ".wav");
                SafeUpdatePath.RejectLinks(file);
                var stream = File.OpenRead(file);
                tracks.Add(stream);
                if (ReadHeader(stream) != expectedFrames) throw InvalidAudio();
            }
            var start = tracks.Select(t => t.Position).ToArray();
            var buffers = Roles.Select(_ => new float[Block]).ToArray();
            var samples = new short[Block];
            double peak = 0;
            Visit(null, null, 1);
            if (!double.IsFinite(peak) || peak < 0.00001) throw InvalidAudio();
            var gain = Math.Min(1, .98 / peak);
            for (int i = 0; i < tracks.Count; i++) tracks[i].Position = start[i];
            using var vocals = File.Open(voice, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var backing = File.Open(music, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            foreach (var track in new[] { vocals, backing })
            {
                using var header = new BinaryWriter(track, System.Text.Encoding.UTF8, leaveOpen: true);
                MusicPcm16.WriteHeader(header, 44100, checked((uint)(expectedFrames * 4)));
            }
            Visit(vocals, backing, gain);
            return gain;

            void Visit(Stream? v, Stream? m, double scale)
            {
                for (long left = expectedFrames * 2; left > 0; left -= Block)
                {
                    token.ThrowIfCancellationRequested();
                    var size = (int)Math.Min(left, Block);
                    for (int k = 0; k < tracks.Count; k++)
                        tracks[k].ReadExactly(MemoryMarshal.AsBytes(buffers[k].AsSpan(0, size)));
                    var a = buffers[0];
                    var b = buffers[1];
                    for (int j = 0; j < size; j++)
                    {
                        b[j] = b[j] + buffers[2][j] + buffers[3][j] + buffers[4][j] + buffers[5][j];
                        if (!float.IsFinite(a[j]) || !float.IsFinite(b[j])) throw InvalidAudio();
                        if (v is null)
                            peak = Math.Max(peak, Math.Max(Math.Abs(a[j] + b[j]), Math.Max(Math.Abs(a[j]), Math.Abs(b[j]))));
                    }
                    if (v is null || m is null) continue;
                    ConvertBlock(v, a, scale, size);
                    ConvertBlock(m, b, scale, size);
                }
            }

            void ConvertBlock(Stream stream, float[] raw, double scale, int size)
            {
                for (var j = 0; j < size; j++)
                    samples[j] = (short)Math.Clamp(Math.Round(raw[j] * scale * 32768), short.MinValue, short.MaxValue);
                stream.Write(MemoryMarshal.AsBytes(samples.AsSpan(0, size)));
            }
        }
        finally { foreach (var stream in tracks) stream.Dispose(); }
    }

    private static InvalidDataException InvalidAudio() => new("Music.Resing.SeparationOutput");

    // Exact WAVEFORMATEX and fact chunk produced by the pinned audio.cpp CLI.
    private static long ReadHeader(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (stream.Length < 66 || reader.ReadUInt32() != 0x46464952 || reader.ReadUInt32() + 8L != stream.Length ||
            reader.ReadUInt32() != 0x45564157 || reader.ReadUInt32() != 0x20746d66 || reader.ReadUInt32() != 18 ||
            reader.ReadUInt16() != 3 || reader.ReadUInt16() != 2 || reader.ReadUInt32() != 44100 ||
            reader.ReadUInt32() != 352800 || reader.ReadUInt16() != 8 || reader.ReadUInt16() != 32 ||
            reader.ReadUInt16() != 0 || reader.ReadUInt32() != 0x74636166 || reader.ReadUInt32() != 4)
            throw InvalidAudio();
        var frames = reader.ReadUInt32();
        if (frames == 0 || reader.ReadUInt32() != 0x61746164 || reader.ReadUInt32() != 8L * frames ||
            stream.Position + 8L * frames != stream.Length) throw InvalidAudio();
        return frames;
    }
}
