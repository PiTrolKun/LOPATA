namespace AIHub.Services;

internal enum SoundOutput { Mix, Voice, Pair, Clip }

internal sealed record SoundOutputAudio(float[] Audio, float[]? Music, float Peak)
{
    // Audio and Music always belong to this export, never to the source or DSP cache.
    internal void Reduce(float scale, CancellationToken token)
    {
        Scale(Audio);
        if (Music != null) Scale(Music);
        void Scale(float[] samples)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
                samples[i] *= scale;
            }
        }
    }
}

// All times are in sample frames relative to the original voice, never in MP3 bytes or UI ticks.
internal sealed record SoundTake(float[] Voice, float[] Music, float[]? Mix = null)
{
    internal int Start(int offset) => Math.Min(0, offset);
    internal int End(int offset) => Math.Max(Voice.Length/2, Music.Length/2 + offset);

    internal float[] Combine(float[] wet, int offset) =>
        PrepareOutput(wet, SoundMix.Default, offset, SoundOutput.Mix, false, default).Audio;

    internal SoundOutputAudio PrepareOutput(float[] wet, SoundMix levels, int offset,
        SoundOutput output, bool sameMusicFormat, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool pair = output == SoundOutput.Pair;
        bool voiceOnly = output == SoundOutput.Voice || Music.Length == 0;
        bool copyMusic = pair && sameMusicFormat && offset == 0 && levels.Music.IsUnity && levels.Master.IsUnity;
        int start = voiceOnly ? 0 : Start(offset);
        int end = voiceOnly ? wet.Length / 2 : End(offset);
        var audio = new float[checked((end - start) * 2)];
        var backing = pair && !copyMusic ? new float[audio.Length] : null;
        float peak = 0;
        for (int f = start; f < end; f++)
        {
            if ((f & 8191) == 0) token.ThrowIfCancellationRequested();
            var (voiceGain, musicGain) = levels.GainsAt(f);
            for (int ch = 0; ch < 2; ch++)
            {
                int vi = 2 * f + ch, mi = 2 * (f - offset) + ch, dst = 2 * (f - start) + ch;
                float voice = (uint)vi < wet.Length ? wet[vi] * voiceGain : 0;
                float music = !voiceOnly && (uint)mi < Music.Length ? Music[mi] * musicGain : 0;
                float sample = pair || voiceOnly ? voice : voice + music;
                audio[dst] = sample;
                if (backing != null) backing[dst] = music;
                peak = Math.Max(peak, Math.Abs(sample));
                if (pair) peak = Math.Max(peak, Math.Abs(music));
            }
        }
        if (!float.IsFinite(peak)) throw new InvalidOperationException();
        // When the user accepts overload protection, attenuate the two exports
        // together to preserve the balance heard in the workshop.
        if (copyMusic && peak > 1) backing = (float[])Music.Clone();
        return new(audio, backing, peak);
    }
}

internal sealed record SoundPreview(int Start, float[] Samples, float Match)
{
    internal int End => Start + Samples.Length / 2;
}

internal static class SoundRenderer
{
    const int Rate = SoundWorkshopAudio.Rate;

    internal static SoundPreview Render(float[] dry, SoundPlan plan, int a, int b, CancellationToken token)
    {
        a = Math.Clamp(a, 0, dry.Length / 2);
        b = Math.Clamp(b, a, dry.Length / 2);
        float[] Process(int from, int to, SoundEffect[] chain)
        {
            token.ThrowIfCancellationRequested();
            // Always start from the original voice. The padding feeds pitch detectors and delay lines.
            var pad = chain.Any(e => e.Enabled && e.Id is "echo" or "reverb") ? 2 * Rate : Rate / 3;
            foreach (var e in chain)
                if (e.Enabled && e.Id == "pingpong") pad += SoundDsp.RepeatTail(Rate, e);
            var left = Math.Max(0, from - pad);
            left -= left % 3072;
            var right = Math.Min(dry.Length / 2, to + pad);
            var buffer = dry[(2*left)..(2*right)];
            foreach (var e in chain)
            {
                if (!e.Enabled) continue;
                token.ThrowIfCancellationRequested();
                SoundDsp.Apply(buffer, Rate, e, token, left);
            }
            if (from == left && to == right) return buffer;
            return buffer[(2*(from-left))..(2*(to-left))];
        }

        var wet = Process(a,b,plan.Global);
        var applied = plan with { Regions = [] };
        foreach (var region in plan.Regions)
        {
            int from = Math.Max(a,region.Start), to = Math.Min(b,region.End);
            if (to <= from) continue;
            var next = applied with { Regions = [..applied.Regions,region] };
            foreach (var section in next.Sections(from,to))
            {
                if (section.Chain.SequenceEqual(applied.At(section.Start))) continue;
                var layer = Process(section.Start, section.End, section.Chain);
                for (int f = section.Start; f < section.End; f++)
                {
                    float w = (float)region.Weight(f,Rate);
                    int dst = (f-a)*2, src = (f-section.Start)*2;
                    wet[dst] += (layer[src]-wet[dst])*w;
                    wet[dst+1] += (layer[src+1]-wet[dst+1])*w;
                }
            }
            applied = next;
        }
        double x = 0, y = 0;
        for (int i = 0; i < wet.Length; i++)
        {
            if (!float.IsFinite(wet[i])) throw new InvalidOperationException();
            x += dry[2*a+i]*dry[2*a+i]; y += wet[i]*wet[i];
        }
        return new(a, wet, (float)(y < 1e-8 ? 1 : Math.Clamp(Math.Sqrt(x/y), .25, 4)));
    }
}
