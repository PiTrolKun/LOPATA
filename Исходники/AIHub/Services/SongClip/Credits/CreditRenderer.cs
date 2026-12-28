using SkiaSharp;

namespace AIHub.Services.SongClip.Credits;

// Motion, audio cues and time estimates use the same 24 Hz clock, even for 25/30 fps sources.
internal sealed record CreditSequence(Slate[] Cards)
{
    internal int Frames { get; } = Cards.Length == 0 ? 0 : checked(Cards.Sum(c => c.Interval) + Rain.Motion + 8);
    internal double Seconds => Frames / (double)CreditRenderer.Fps;
}

internal static partial class CreditRenderer
{
    internal static int Concurrency(int processors, long freeBytes)
    {
        // Each slot owns its surfaces and temporary images. Keep headroom for playback and encoding.
        const long budgetPerSlot = 256L << 20;
        int byMemory = (int)Math.Clamp(freeBytes / budgetPerSlot, 1, 8);
        return Math.Clamp(processors / 2, 1, byMemory);
    }

    internal static void Draw(CreditSequence plan, Action<SKBitmap> send, CancellationToken token) =>
        Draw(plan, send, token, Concurrency(Environment.ProcessorCount, RuntimeResourceDiagnostics.ReadPhysicalMemory().AvailableBytes));

    internal static void Draw(CreditSequence plan, Action<SKBitmap> send, CancellationToken token, int parallelism)
    {
        token.ThrowIfCancellationRequested();
        if (plan.Frames == 0) return;
        var slots = new FrameSlot[Math.Clamp(parallelism, 1, 8)];
        Rain? previous = null;
        int start = 0;
        try
        {
            for (int i = 0; i < slots.Length; i++) slots[i] = new FrameSlot();
            for (int index = 0; index <= plan.Cards.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                Rain? current = index < plan.Cards.Length
                    ? new Rain(Typeset(plan.Cards[index]), plan.Cards[index], index, start)
                    : null; // Only the last falling title remains in the tail.
                int end = current?.fall ?? plan.Frames;
                try
                {
                    DrawRange(start, end, plan.Frames, previous, current, slots, send, token);
                }
                finally
                {
                    previous?.Dispose();
                    previous = current;
                }
                start = end;
            }
        }
        finally
        {
            previous?.Dispose();
            foreach (var slot in slots) slot?.Dispose();
        }
    }

    // Only the producer for a slot can draw into it. The caller sends complete frames in
    // order and reuses a surface only after the encoder has consumed it (including FPS repeats).
    private static void DrawRange(int first, int end, int total, Rain? previous, Rain? current,
        FrameSlot[] slots, Action<SKBitmap> send, CancellationToken token)
    {
        try
        {
            for (int frame = first; frame < end + slots.Length; frame++)
            {
                token.ThrowIfCancellationRequested();
                var slot = slots[(frame - first) % slots.Length];
                if (frame >= first + slots.Length)
                {
                    slot.Pending.GetAwaiter().GetResult();
                    token.ThrowIfCancellationRequested();
                    send(slot.Result);
                }
                if (frame >= end) continue;
                int t = frame;
                if (slots.Length == 1) slot.Render(previous, current, t, total);
                else slot.Pending = Task.Run(() => slot.Render(previous, current, t, total), token);
            }
        }
        finally
        {
            // Cancellation, a broken pipe or a failed draw must not free native images in use.
            Task.WhenAll(slots.Select(s => s.Pending)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing)
                .GetAwaiter().GetResult();
        }
    }

    private sealed class FrameSlot : IDisposable
    {
        internal Task Pending = Task.CompletedTask;
        internal readonly SKBitmap Result = Blank();
        private readonly SKBitmap _foreground = Blank();
        private readonly SKCanvas _scene;
        private readonly SKCanvas _light;
        private readonly Atmosphere _atmosphere = new();

        internal FrameSlot()
        {
            _scene = new(Result);
            _light = new(_foreground);
        }

        internal void Render(Rain? previous, Rain? current, int frame, int total)
        {
            _atmosphere.Begin(_scene, frame);
            _light.Clear(SKColors.Transparent);
            previous?.Render(_light, _foreground, frame);
            current?.Render(_light, _foreground, frame);
            _atmosphere.Finish(_scene, _foreground, frame, total);
        }

        public void Dispose()
        {
            _scene.Dispose();
            _light.Dispose();
            _atmosphere.Dispose();
            _foreground.Dispose();
            Result.Dispose();
        }
    }
}
