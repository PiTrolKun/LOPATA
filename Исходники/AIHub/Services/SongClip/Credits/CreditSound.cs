using System.IO;
using static System.Math;

namespace AIHub.Services.SongClip.Credits;

internal sealed partial class CreditSound
{
    internal static void WriteNeon(string file)
    {
        const int frames = 4 * CreditRenderer.Fps;
        using var writer = Wav(file, frames);
        var sound = new CreditSound(frames, new Random(513));
        sound.Neon();
        sound.Space(.089);
        sound.Write(writer, 7);
    }

    internal static void WriteCredits(string file, CreditSequence sequence, CancellationToken token)
    {
        using var writer = Wav(file, sequence.Frames);
        var random = new Random(559);
        bool slide = false;
        // Bound memory to one transition. The settled title is quiet.
        foreach (var card in sequence.Cards)
        {
            token.ThrowIfCancellationRequested();
            int audible = Min(card.Interval, card.Build + CreditRenderer.Fps);
            var sound = new CreditSound(audible, random);
            if (slide) sound.Slide(0, Credits.Rain.Motion / 24d);
            sound.Rain(0, card.Build / 24d, card.Symbols);
            sound.Space(.108);
            sound.Write(writer, 9);
            writer.BaseStream.Position += (card.Interval - audible) * 8000L;
            slide = true;
        }
        if (!slide) return;
        var tail = new CreditSound(Credits.Rain.Motion + 8, random);
        tail.Slide(0, Credits.Rain.Motion / 24d);
        tail.Space(.108);
        tail.Write(writer, 9);
    }

    private static BinaryWriter Wav(string file, int frames)
    {
        int bytes = checked(frames * (S / CreditRenderer.Fps) * 4);
        var w = new BinaryWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536));
        w.Write("RIFF"u8); w.Write(bytes + 36);
        w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
        w.Write(S); w.Write(S * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        return w;
    }

    private void Write(BinaryWriter writer, double decibels)
    {
        double gain = Pow(10, decibels / 20);
        double[] lp = [0, 0];
        for (int i = 0; i < count; i++)
        {
            var env = Smooth((count - i) / (.046 * S));
            for (int c = 0; c < 2; c++)
            {
                double v = b[c][i];
                lp[c] += .004 * (v - lp[c]);
                v = .87 * Tanh((v - lp[c]) / .87) * env * gain;
                writer.Write((short)Round(32767 * Clamp(v, -1, 1)));
            }
        }
    }
}
