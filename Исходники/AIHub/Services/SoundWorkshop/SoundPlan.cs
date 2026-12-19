namespace AIHub.Services;

internal sealed record SoundEffect(string Id, double Value, double Speed = 35, int Key = -1,
    bool Enabled = true, bool Locked = false, double Bpm = 120, double? Beats = null, int MainsHz = 50)
{
    internal double Period => Beats ?? (Id switch
    {
        "pingpong" => .5, "tremolo" => .5, "autopan" => 2, _ => 4
    });
}

internal readonly record struct SoundRange(double Min, double Max, double NormalMin, double NormalMax)
{
    internal const double Step = .001;
    internal static double Round(double value) => Math.Round(value, 3, MidpointRounding.AwayFromZero);
    internal bool Accepts(double value) => value >= Min && value <= Max && Round(value) == value;

    // Amount of travel beyond the normal zone, measured separately in each direction.
    internal double Excess(double value) =>
        value < NormalMin && NormalMin > Min ? Math.Min(1, (NormalMin - value) / (NormalMin - Min)) :
        value > NormalMax && NormalMax < Max ? Math.Min(1, (value - NormalMax) / (Max - NormalMax)) : 0;
}

internal sealed record SoundTool(string Id, int Group, string Icon, string Color, double Initial)
{
    internal SoundRange Range => Id switch
    {
        "pitch" => new(-24, 24, -12, 12),
        "gain" => new(-60, 24, -18, 12),
        "brightness" or "formant" or "attack" => new(-200, 200, -100, 100),
        "pan" => new(-100, 100, -100, 100),
        "width" => new(-100, 200, -100, 100),
        _ => new(0, 200, 0, 100)
    };
    internal static readonly SoundRange TempoRange = new(20, 360, 40, 240);
    internal SoundRange SpeedRange => Rhythmic ? TempoRange : new(0, Id == "vibrato" ? 200 : 100, 0, 100);
    internal double Min => Range.Min;
    internal double Max => Range.Max;
    internal double Step => SoundRange.Step;
    internal string Unit => Id == "gain" ? "dB" : Id == "pitch" ? "♫" : "%";
    internal SoundEffect Create() => new(Id, Initial);
    internal bool Rhythmic => Id is "phaser" or "flanger" or "tremolo" or "autopan" or "pingpong";
    internal static readonly double[] Divisions = [.25, .5, 1, 2, 4, 8];
    internal double[] Periods => Id == "pingpong" ? Divisions[..3] : Divisions;
    internal string Format(double value) => $"{value:0.###} {Unit}";
    internal static readonly SoundTool[] All =
    [
        new("tune", 0, "♫", "#42ABFF", 65), new("pitch", 0, "↕", "#A297FF", 2),
        new("vibrato", 0, "∿", "#72DFC2", 25), new("harmony", 0, "♬", "#FB9B84", 32),
        new("choir", 0, "♩", "#83B6FA", 35), new("robot", 0, "▥", "#C589DF", 58),
        new("tremolo", 0, "≀", "#83B6FA", 65),
        new("brightness", 1, "☼", "#47D3CE", 22), new("drive", 1, "∿", "#F8B84D", 18),
        new("density", 1, "◈", "#96A5FF", 42), new("breath", 1, "∽", "#84C7F8", 24),
        new("formant", 1, "◐", "#E381B5", 20),
        new("rasp", 1, "≋", "#F8B84D", 55), new("amp", 1, "ϟ", "#FB9B84", 45),
        new("radio", 1, "◈", "#96A5FF", 85), new("vinyl", 1, "◉", "#47D3CE", 65),
        new("tape", 1, "∞", "#84C7F8", 65),
        new("width", 2, "↔", "#CD8EFF", 30), new("double", 2, "≋", "#43D6AE", 28),
        new("echo", 2, "◌", "#82BBEF", 20), new("reverb", 2, "◎", "#BB85FA", 22),
        new("pan", 2, "⇆", "#E1A073", 30),
        new("pingpong", 2, "↭", "#82BBEF", 45), new("autopan", 2, "⇄", "#43D6AE", 75),
        new("phaser", 2, "∿", "#BB85FA", 78), new("flanger", 2, "≋", "#E1A073", 70),
        new("gain", 3, "◀", "#51CEC7", 2), new("compressor", 3, "⇥", "#F4A372", 35),
        new("denoise", 3, "≡", "#85B9EF", 30), new("deess", 3, "≀", "#86D5BD", 40),
        new("clicks", 3, "⌁", "#F6938B", 48), new("breaths", 3, "◒", "#A698FF", 30),
        new("plosive", 3, "∩", "#DEB754", 35), new("attack", 3, "◭", "#F4A372", 35),
        new("hum", 3, "∿", "#85B9EF", 95), new("lowcut", 3, "◿", "#51CEC7", 70),
        new("peaks", 3, "⊤", "#A698FF", 60), new("declip", 3, "∩", "#F6938B", 70)
    ];

    internal static SoundTool Get(string id) => All.First(t => t.Id == id);
}

internal enum SoundEffectState { Enabled = 1, Bypassed = 2, Removed = 3 }

internal sealed record SoundRegion(int Start, int End, SoundEffect[] Effects, bool Full = false,
    IReadOnlyDictionary<string, SoundEffectState>? States = null)
{
    internal int Length => End - Start;
    internal bool Contains(int frame) => Start <= frame && frame < End;
    internal double Weight(int frame, int rate)
    {
        if (!Contains(frame)) return 0;
        var ramp = Math.Min(Length / 3, rate / 100);
        if (ramp == 0) return 1;
        double x = Math.Clamp(Math.Min(frame - Start, End - 1 - frame) / (double)ramp, 0, 1);
        return x * x * (3 - 2 * x);
    }
}

internal sealed record SoundPlan(SoundEffect[] Global, SoundRegion[] Regions, int Offset = 0, SoundMix? Mix = null)
{
    internal static SoundPlan Empty => new([], []);
    internal SoundMix Levels => Mix ?? SoundMix.Default;
    internal SoundPlan VoicePlan => Mix == null ? this : this with { Mix = null };

    // A region stores only the controls explicitly changed there. A pasted or
    // locally reordered chain owns its order, including explicitly disabled tools.
    static SoundEffect[] Merge(SoundEffect[] basis, SoundRegion region)
    {
        if (region.Full) return region.Effects;
        var result = basis.ToList();
        if (region.States != null)
            foreach (var (id, state) in region.States)
                ApplyState(result, id, state);
        foreach (var e in region.Effects)
        {
            var i = result.FindIndex(t => t.Id == e.Id);
            if (i >= 0) result[i] = e;
            else InsertSuggested(result, e);
        }
        return result.ToArray();
    }

    internal static void InsertSuggested(List<SoundEffect> chain, SoundEffect effect)
    {
        string[] order = ["declip","clicks","lowcut","hum","plosive","denoise","breaths","tune","pitch","formant","vibrato",
            "rasp","robot","brightness","deess","attack","compressor","density","drive","amp","breath","harmony","choir",
            "radio","vinyl","tape","double","phaser","flanger","tremolo","width","pan","autopan","echo","pingpong","reverb","gain","peaks"];
        int rank = Array.IndexOf(order, effect.Id);
        var index = chain.FindIndex(e => Array.IndexOf(order, e.Id) > rank);
        chain.Insert(index < 0 ? chain.Count : index, effect);
    }

    internal SoundEffect[] At(int frame)
    {
        var result = Global;
        foreach (var region in Regions)
            if (region.Contains(frame)) result = Merge(result, region);
        return result;
    }

    internal double DisplayValue(string id, int frame, int rate, bool speed = false)
    {
        double Get(SoundEffect? e) => speed ? e?.Speed ?? 35 : e?.Value ?? 0;
        double value = Get(Global.FirstOrDefault(e => e.Id == id));
        foreach (var region in Regions)
        {
            if (!region.Contains(frame)) continue;
            var target = region.Effects.FirstOrDefault(e => e.Id == id);
            if (target != null || region.Full || region.States?.GetValueOrDefault(id) == SoundEffectState.Removed)
                value += (Get(target) - value) * region.Weight(frame, rate);
        }
        return value;
    }

    internal SoundPlan Set(SoundEffect[] effects, (int Start, int End)? selection, bool full)
    {
        if (selection is not { } range)
            return this with { Global = full ? effects : Merge(Global, new(0, 0, effects)) };
        var layer = new SoundRegion(range.Start, range.End, effects, full);
        var prev = Regions.LastOrDefault();
        if (prev != null && prev.Start == range.Start && prev.End == range.End)
        {
            if (!full)
            {
                var states = prev.States?.Where(p => !effects.Any(e => e.Id == p.Key)).ToDictionary();
                layer = layer with { Effects = Merge(prev.Effects, layer), Full = prev.Full,
                    States = states is { Count: > 0 } ? states : null };
            }
            return this with { Regions = [.. Regions[..^1], layer] };
        }
        return this with { Regions = [.. Regions, layer] };
    }

    static void ApplyState(List<SoundEffect> effects, string id, SoundEffectState state)
    {
        int i = effects.FindIndex(e => e.Id == id);
        if (i < 0) return;
        if (state == SoundEffectState.Removed) effects.RemoveAt(i);
        else effects[i] = effects[i] with { Enabled = state == SoundEffectState.Enabled };
    }

    internal SoundPlan SetState(string id, SoundEffectState state, (int Start, int End)? selection)
    {
        if (selection is not { } range)
        {
            var global = Global.ToList();
            ApplyState(global, id, state);
            return this with { Global = global.ToArray() };
        }

        // One switch for the whole selection, even across different settings of
        // the same tool. Splitting it into phrases would fade it back in at each cut.
        var prev = Regions.LastOrDefault();
        bool same = prev != null && prev.Start == range.Start && prev.End == range.End;
        var layer = same ? prev! : new SoundRegion(range.Start, range.End, []);
        var earlier = same ? Regions[..^1] : Regions;
        var effects = layer.Effects.ToList();
        ApplyState(effects, id, state);
        var states = layer.States?.ToDictionary() ?? [];
        if (!layer.Full && !effects.Any(e => e.Id == id) &&
            (Global.Any(e => e.Id == id) || earlier.Any(r => r.Start < range.End &&
                r.End > range.Start && r.Effects.Any(e => e.Id == id))))
            states[id] = state;
        if (!layer.Full && effects.Count == 0 && states.Count == 0)
            return this with { Regions = earlier };
        layer = layer with { Effects = effects.ToArray(), States = states.Count > 0 ? states : null };
        return this with { Regions = [.. earlier, layer] };
    }

    internal IEnumerable<(int Start, int End, SoundEffect[] Chain)> Sections(int a, int b)
    {
        var cuts = Regions.SelectMany(r => new[] { r.Start, r.End }).Where(x => x > a && x < b)
            .Append(a).Append(b).Distinct().Order().ToArray();
        for (int i = 1; i < cuts.Length; i++)
            yield return (cuts[i - 1], cuts[i], At(cuts[i - 1]));
    }

    internal SoundRegion[] Copy(int a, int b) => Sections(a,b)
        .Select(x => new SoundRegion(x.Start-a, x.End-a, x.Chain, true)).ToArray();

    internal SoundPlan Paste(SoundRegion[] copied, int a, int b)
    {
        var result = this;
        int Map(int p) => a + (int)Math.Round((b - a) * (double)p / copied[^1].End);
        foreach (var part in copied)
        {
            var start = Map(part.Start); var end = Map(part.End);
            if (end > start) result = result.Set(part.Effects, (start,end), true);
        }
        return result;
    }
}
