namespace AIHub.Services;

/// <summary>Suggests a major or natural minor key from one singing voice.</summary>
internal static class SoundKeyDetector
{
    internal static int? Detect(float[] stereo, int sampleRate, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stereo);
        return Detect(stereo.AsSpan(), sampleRate, token);
    }

    internal static int? Detect(ReadOnlySpan<float> stereo, int sampleRate, CancellationToken token)
    {
        if ((stereo.Length & 1) != 0)
            throw new ArgumentException("Expected interleaved stereo frames.", nameof(stereo));
        if (sampleRate is < 8000 or > 384000)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        token.ThrowIfCancellationRequested();

        int frames = stereo.Length / 2;
        if (frames < sampleRate) return null;
        int hop = sampleRate / 50;
        // Inspect at most a minute, spread across the recording rather than
        // just its intro. Pass spans so a long song needs no full-size copy.
        int blocks = Math.Min(12, (frames - 1) / (sampleRate * 5) + 1);
        int length = Math.Min(frames / blocks, sampleRate * 5);
        var notes = new double[12];
        int first = -1, last = -1;
        for (int i = 0; i < blocks; i++)
        {
            token.ThrowIfCancellationRequested();
            int start = blocks == 1 ? 0 : (int)((long)i * (frames - length) / (blocks - 1));
            var pitch = SoundDsp.TrackPitch(stereo.Slice(2 * start, 2 * length), sampleRate, hop, token);
            for (int j = 1; j < pitch.Length - 1; j++)
            {
                var point = pitch[j];
                if (point.Confidence < .65 || pitch[j - 1].Confidence < .5 || pitch[j + 1].Confidence < .5)
                    continue;
                // Ignore sibilants, octave jumps and glides between sustained notes.
                double midi = point.Midi;
                int note = (int)Math.Round(midi);
                if (Math.Abs(midi - note) > .42 || Math.Abs(pitch[j - 1].Midi - midi) > .5 ||
                    Math.Abs(pitch[j + 1].Midi - midi) > .5) continue;
                int pc = note % 12;
                if (first < 0) first = pc;
                last = pc;
                notes[pc] += point.Confidence;
            }
        }

        double total = notes.Sum();
        if (total < 40 || notes.Count(n => n >= Math.Max(3, total * .025)) < 5) return null;
        int best = -1;
        double high = double.NegativeInfinity, runnerUp = double.NegativeInfinity;
        for (int key = 0; key < 24; key++)
        {
            double covered = 0;
            for (int pc = 0; pc < 12; pc++)
                if (SoundDsp.InScale(pc, key)) covered += notes[pc];
            int tonic = key % 12;
            // Relative major and minor contain identical pitch classes. Compare
            // their tonal centres separately, using a small cadence bonus.
            double centre = .32 * notes[tonic] + .10 * notes[(tonic + 7) % 12]
                + .06 * notes[(tonic + (key < 12 ? 4 : 3)) % 12];
            double score = (covered + centre) / total;
            if (first == tonic && last == tonic) score += .025;
            if (score > high)
            {
                runnerUp = high;
                high = score;
                best = key;
            }
            else runnerUp = Math.Max(runnerUp, score);
        }

        if (high - runnerUp < .023 || notes[best % 12] < total * .15) return null;
        double outside = 0;
        for (int pc = 0; pc < 12; pc++)
            if (!SoundDsp.InScale(pc, best)) outside += notes[pc];
        return outside <= total * .1 ? best : null;
    }
}
