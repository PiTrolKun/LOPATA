using System.Collections.Immutable;

namespace AIHub.Services;

internal enum SoundBus { Voice, Music, Master }

internal sealed record FadePoint(int Frame, double Percent);

internal sealed record SoundVolume(int Start, int End, double Percent);

// All times, including the music envelope, are signed frames on the project clock.
// Arrays in a plan are immutable so history, playback and an export can share it.
internal sealed record SoundLane(double Volume, ImmutableArray<SoundVolume> Ranges, ImmutableArray<FadePoint> Points)
{
    internal static SoundLane Default { get; } = new(100, [], []);
    internal bool IsValid()
    {
        if (Ranges.IsDefault || Points.IsDefault || !(Volume is >= 0 and <= 200)) return false;
        int end = int.MinValue;
        foreach (var range in Ranges)
        {
            if (range == null || range.Start < end || range.End <= range.Start ||
                !(range.Percent is >= 0 and <= 200)) return false;
            end = range.End;
        }
        for (int i = 0; i < Points.Length; i++)
            if (Points[i] == null || !(Points[i].Percent is >= 0 and <= 100) ||
                i > 0 && Points[i].Frame <= Points[i-1].Frame) return false;
        return true;
    }

    internal bool IsNeutral => Volume == 100 && Ranges.IsDefaultOrEmpty && Points.IsDefaultOrEmpty;
    internal bool IsUnity => IsNeutral || Volume == 100 &&
        Ranges.All(range => range.Percent == 100) && Points.All(point => point.Percent == 100);

    internal SoundLane SetVolume(double? value, (int Start, int End)? range)
    {
        if (range is not { } r) return this with { Volume = value ?? 100 };
        if (r.End <= r.Start) throw new ArgumentOutOfRangeException(nameof(range));

        // Replace just the requested interval. Keep the two surviving pieces of
        // earlier selections and a sorted, disjoint index for the audio thread.
        var result = ImmutableArray.CreateBuilder<SoundVolume>();
        foreach (var old in Ranges)
        {
            if (old.End <= r.Start) result.Add(old);
            else if (old.Start < r.Start) result.Add(old with { End = r.Start });
        }
        if (value is { } level) result.Add(new(r.Start, r.End, level));
        foreach (var old in Ranges)
        {
            if (old.Start >= r.End) result.Add(old);
            else if (old.End > r.End) result.Add(old with { Start = r.End });
        }
        return Ranges.SequenceEqual(result) ? this : this with { Ranges = result.ToImmutable() };
    }

    internal double VolumeAt(int frame, bool smooth)
    {
        if (Ranges.IsDefaultOrEmpty) return Volume;
        int lo = 0, hi = Ranges.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Ranges[mid].End <= frame) lo = mid + 1;
            else hi = mid;
        }
        if (lo == Ranges.Length || Ranges[lo].Start > frame) return Volume;
        var current = Ranges[lo];
        if (!smooth) return current.Percent;

        // A touching interval continues from its neighbour, not from the
        // global volume. Short regions retain a plateau at their target.
        long ramp = Math.Min(SoundWorkshopAudio.Rate / 100, ((long)current.End - current.Start) / 3);
        if (ramp == 0) return current.Percent;
        double before = lo > 0 && Ranges[lo - 1].End == current.Start ? Ranges[lo - 1].Percent : Volume;
        if ((long)frame - current.Start < ramp)
            return Blend(before, current.Percent, ((long)frame - current.Start) / (double)ramp);
        if ((long)current.End - 1 - frame < ramp &&
            (lo + 1 == Ranges.Length || Ranges[lo + 1].Start != current.End))
            return Blend(Volume, current.Percent, ((long)current.End - 1 - frame) / (double)ramp);
        return current.Percent;

        static double Blend(double a, double b, double x) => a + (b - a) * x * x * (3 - 2 * x);
    }

    internal double FadeAt(int frame)
    {
        if (Points.IsDefaultOrEmpty) return 100;
        if (frame <= Points[0].Frame) return Points[0].Percent;
        if (frame >= Points[^1].Frame) return Points[^1].Percent;
        int lo = 0, hi = Points.Length - 1;
        while (hi > lo + 1)
        {
            int mid = lo + (hi - lo) / 2;
            if (Points[mid].Frame <= frame) lo = mid;
            else hi = mid;
        }
        var a = Points[lo];
        var b = Points[hi];
        double t = (frame - (double)a.Frame) / (b.Frame - (double)a.Frame);
        return a.Percent + (b.Percent - a.Percent) * t;
    }

    internal double Gain(int frame) => IsNeutral ? 1 : VolumeAt(frame, true) * FadeAt(frame) / 10000;
}

internal sealed record SoundMix(SoundLane Voice, SoundLane Music, SoundLane Master)
{
    internal static SoundMix Default { get; } = new(SoundLane.Default, SoundLane.Default, SoundLane.Default);
    internal bool IsValid => Voice?.IsValid() == true && Music?.IsValid() == true && Master?.IsValid() == true;

    SoundLane Lane(SoundBus bus) => bus switch
    {
        SoundBus.Voice => Voice,
        SoundBus.Music => Music,
        SoundBus.Master => Master,
        _ => throw new ArgumentOutOfRangeException(nameof(bus))
    };

    SoundMix Replace(SoundBus bus, SoundLane lane) => bus switch
    {
        SoundBus.Voice => this with { Voice = lane },
        SoundBus.Music => this with { Music = lane },
        SoundBus.Master => this with { Master = lane },
        _ => throw new ArgumentOutOfRangeException(nameof(bus))
    };

    internal double VolumeAt(SoundBus bus, int? frame)
    {
        var lane = Lane(bus);
        return frame.HasValue ? lane.VolumeAt(frame.Value, false) : lane.Volume;
    }

    static double Percent(double value, int max)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        return SoundRange.Round(Math.Clamp(value, 0, max));
    }

    internal SoundMix WithVolume(SoundBus bus, double percent, (int Start, int End)? range) =>
        Replace(bus, Lane(bus).SetVolume(Percent(percent, 200), range));

    internal bool HasOverride(SoundBus bus, (int Start, int End) area) =>
        Lane(bus).Ranges.Any(r => r.Start < area.End && area.Start < r.End);

    internal SoundMix ClearOverride(SoundBus bus, (int Start, int End) area) =>
        Replace(bus, Lane(bus).SetVolume(null, area));

    internal FadePoint[] Curve(SoundBus bus) => Lane(bus).Points.ToArray();

    internal SoundMix WithCurve(SoundBus bus, FadePoint[] points)
    {
        var normalized = points.GroupBy(p => p.Frame).OrderBy(g => g.Key)
            .Select(g => new FadePoint(g.Key, Percent(g.Last().Percent, 100))).ToImmutableArray();
        var lane = Lane(bus);
        return lane.Points.SequenceEqual(normalized) ? this : Replace(bus, lane with { Points = normalized });
    }

    internal double FadeAt(SoundBus bus, int frame) => Lane(bus).FadeAt(frame);

    internal (float Voice, float Music) GainsAt(int frame)
    {
        double master = Master.Gain(frame);
        return ((float)(Voice.Gain(frame) * master), (float)(Music.Gain(frame) * master));
    }

    // Keep metadata bounded even when the user has drawn a dense curve.
    internal string Describe() => Summary("voice", Voice) + Summary("music", Music) + Summary("master", Master);

    static string Summary(string name, SoundLane lane) => lane.IsNeutral ? "" :
        FormattableString.Invariant($" · {name}={lane.Volume:0.###}% ranges={lane.Ranges.Length} fadePoints={lane.Points.Length}");
}
