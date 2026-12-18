using System.IO;

namespace AIHub.Services;

internal static class MusicFlashResingRange
{
    internal const double MaximumSeconds = 7;

    internal static bool IsTail(MusicResingSpan span) => span.End - span.Start > MaximumSeconds + 1e-7;

    internal static MusicResingSpan Snap(MusicResingSpan span, double duration) =>
        IsTail(span) ? new(span.Start, duration) : span;

    // At execution time reject an invalid saved interval instead of extending it silently.
    internal static void Validate(MusicResingSpan span, double duration)
    {
        span.Validate(duration);
        if (IsTail(span) && Math.Abs(span.End - duration) > 0.0001)
            throw new InvalidDataException("Music.Resing.RangeInvalid");
    }

    // Keep the decoded original up to the exact UI boundary, even when the native
    // continuation starts at the preceding 80 ms tick. The outro can change length.
    internal static void JoinTail(string source, string continuation, double start, string destination,
        CancellationToken token)
    {
        const int rate = 48000, frameBytes = 4;
        token.ThrowIfCancellationRequested();
        var next = MusicPcm16.Read(continuation);
        var boundary = (int)Math.Round(start * rate);
        if (!double.IsFinite(start) || start < 0 || boundary < 0 || boundary >= next.Length / frameBytes)
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        if (boundary > 0)
        {
            var original = MusicPcm16.Read(source);
            var frames = Math.Min(original.Length, next.Length) / frameBytes;
            if (boundary >= frames) throw new InvalidDataException("Music.Resing.ClockMismatch");
            Buffer.BlockCopy(original, 0, next, 0, boundary * frameBytes);
            var fade = Math.Min(rate / 20, frames - boundary);
            var oldSamples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(original.AsSpan());
            var newSamples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(next.AsSpan());
            for (var i = 0; i < fade * 2; i++)
            {
                var index = boundary * 2 + i;
                var weight = (i / 2) / (double)fade;
                newSamples[index] = (short)Math.Round(oldSamples[index] * (1 - weight) + newSamples[index] * weight);
            }
        }
        token.ThrowIfCancellationRequested();
        MusicPcm16.Write(destination, next);
    }
}
