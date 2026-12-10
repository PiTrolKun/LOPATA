using System.Buffers.Binary;
using System.IO;

namespace AIHub.Services;

internal static class MusicResingMix
{
    private const int SampleRate = 48_000;
    private const int FrameSize = 4;
    private const int TransitionFrames = SampleRate / 20;

    // Apply the change in the vocal stem to the original mix with both fades inside the edit.
    internal static void Write(string source, MusicStemReceipt original, MusicStemReceipt alternate,
        MusicResingSpan span, string destination, CancellationToken token)
    {
        var samples = MusicPcm16.Read(source);
        var previousVoice = MusicPcm16.Read(original.VoicePcm);
        var nextVoice = MusicPcm16.Read(alternate.VoicePcm);
        var frames = samples.Length / FrameSize;
        span.Validate(frames / (double)SampleRate);
        var start = Math.Clamp((int)Math.Round(span.Start * SampleRate), 0, frames);
        var end = Math.Clamp((int)Math.Round(span.End * SampleRate), start, frames);
        if (previousVoice.Length != samples.Length || nextVoice.Length < end * FrameSize
            || Math.Abs(nextVoice.Length - samples.Length) > SampleRate * FrameSize / 20
            || original.Gain is <= 0 or > 1 || alternate.Gain is <= 0 or > 1)
            throw new InvalidDataException("Music.Resing.ClockMismatch");

        for (var frame = start; frame < end; frame++)
        {
            if ((frame & 4095) == 0) token.ThrowIfCancellationRequested();
            var blend = Math.Min(1, Math.Min(frame - start, end - 1 - frame) / (double)TransitionFrames);
            var position = frame * FrameSize;
            Apply(position, blend);
            Apply(position + sizeof(short), blend);
        }

        token.ThrowIfCancellationRequested();
        MusicPcm16.Write(destination, samples);

        void Apply(int offset, double blend)
        {
            var surface = samples.AsSpan(offset, sizeof(short));
            var sample = BinaryPrimitives.ReadInt16LittleEndian(surface);
            var oldVocal = BinaryPrimitives.ReadInt16LittleEndian(previousVoice.AsSpan(offset, sizeof(short))) / original.Gain;
            var newVocal = BinaryPrimitives.ReadInt16LittleEndian(nextVoice.AsSpan(offset, sizeof(short))) / alternate.Gain;
            BinaryPrimitives.WriteInt16LittleEndian(surface,
                (short)Math.Clamp(Math.Round(sample + (newVocal - oldVocal) * blend), short.MinValue, short.MaxValue));
        }
    }
}
