using System.IO;

namespace AIHub.Services.SongClip;

internal static class SongClipV21Signal
{
    internal const int SampleRate = 48000;
    internal const double DurationSeconds = 3.2;
    private const int SamplesPerBit = SampleRate / 300;
    private const int MarkFrequency = 980;
    private const int SpaceFrequency = 1180;
    private const string Message = "MADE IN LOPATA\nRUSSIAN AI HUB";

    internal static void WriteWav(string path)
    {
        var samples = new short[Samples(DurationSeconds)];
        Sweep(samples, .05, .22, 1850, 2350, .075);
        Sweep(samples, .32, .30, 2520, 1490, .085);
        WriteMessage(samples);
        Sweep(samples, 2.49, .37, 1780, 720, .075);

        using var writer = new BinaryWriter(File.Create(path));
        int dataBytes = samples.Length * sizeof(short);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (short sample in samples) writer.Write(sample);
    }

    private static void WriteMessage(short[] samples)
    {
        int start = Samples(.74);
        int lead = Samples(.46);
        int tail = Samples(.19);
        int end = start + lead + Message.Length * 10 * SamplesPerBit + tail;
        int position = start;
        double phase = 0;

        Tone(MarkFrequency, lead);
        foreach (char character in Message)
        {
            Tone(SpaceFrequency, SamplesPerBit);
            for (int bit = 0; bit < 8; bit++)
                Tone((character & (1 << bit)) != 0 ? MarkFrequency : SpaceFrequency, SamplesPerBit);
            Tone(MarkFrequency, SamplesPerBit);
        }
        Tone(MarkFrequency, tail);

        void Tone(int frequency, int count)
        {
            double step = Math.Tau * frequency / SampleRate;
            for (int i = 0; i < count; i++, position++)
            {
                double envelope = Math.Min(1, Math.Min(position - start, end - 1 - position) / (double)Samples(.025));
                samples[position] = (short)(Math.Sin(phase) * envelope * .17 * short.MaxValue);
                phase += step;
            }
        }
    }

    private static void Sweep(short[] samples, double time, double seconds, int from, int to, double level)
    {
        int start = Samples(time);
        int count = Samples(seconds);
        double phase = 0;
        for (int i = 0; i < count; i++)
        {
            double progress = i / (double)count;
            double envelope = Math.Sin(Math.PI * progress);
            samples[start + i] = (short)(Math.Sin(phase) * envelope * level * short.MaxValue);
            phase += Math.Tau * (from + (to - from) * progress) / SampleRate;
        }
    }

    private static int Samples(double seconds) => (int)Math.Round(seconds * SampleRate);
}
