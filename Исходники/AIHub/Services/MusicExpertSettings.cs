using System.IO;
using System.Text.Json.Serialization;

namespace AIHub.Services;

public sealed record ExpertParameter(string Key, string Group, double Default, double Minimum, double Maximum,
    double Step = 1, string[]? Choices = null);

/// <summary>Versioned capabilities for an engine; no executable commands or filesystem values.</summary>
public static class MusicExpertCatalog
{
    public const string Model = "YuE2";
    public const int ContractVersion = 1;
    internal const int DefaultScoreTokens = 4096;
    internal const int DefaultSequenceTokens = 9000;
    public static IReadOnlyList<ExpertParameter> Parameters { get; } = Build();
    private static ExpertParameter[] Build()
    {
        var result = new List<ExpertParameter> {
            new("cot", "Plan", 0, 0, 2, Choices: ["Full", "Melody", "Off"]),
            new("steps", "Sound", 32, 1, 256),
            new("cfg_scale", "Sound", -1, -1, 20, .01),
            new("peak_clip", "Sound", 10, 0, 999),
            new("lm_seed", "Random", -1, -1, int.MaxValue),
            new("seed", "Random", -1, -1, int.MaxValue) };
        foreach (var (prefix, group, temperature, probability, candidates, penalty, window, minimum, maximum) in new[] {
            ("abc_sampling", "PlanSampling", .7, .9, 30, 1.005, 100, 32, DefaultScoreTokens),
            ("semantic_sampling", "Sequence", 1.0, .95, 100, 1.2, 50, 200, DefaultSequenceTokens) })
        {
            result.Add(new(prefix + ".temperature", group, temperature, 0, 5, .01));
            result.Add(new(prefix + ".top_p", group, probability, .001, 1, .001));
            result.Add(new(prefix + ".top_k", group, candidates, 1, 10000));
            result.Add(new(prefix + ".repetition_penalty", group, penalty, .001, 5, .001));
            result.Add(new(prefix + ".penalty_window", group, window, 1, 100));
            result.Add(new(prefix + ".min_tokens", group, minimum, 0, MusicTextBudget.FillLimit));
            result.Add(new(prefix + ".max_tokens", group, maximum, 1, MusicTextBudget.FillLimit));
        }
        return result.ToArray();
    }
}

public sealed record MusicExpertSettings
{
    public string Variation { get; init; } = MusicComponentCatalog.ModelId;
    [JsonRequired] public Dictionary<string, double> Values { get; init; } = MusicExpertCatalog.Parameters.ToDictionary(p => p.Key, p => p.Default);
    public Dictionary<string, string> TextValues { get; init; } = new(StringComparer.Ordinal);
    // Absent in existing projects/presets: retain the reference solver.
    public string StudioSolver { get; init; } = "midpoint";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MusicHybridSettings? Hybrid { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MusicFtwSettings? Ftw { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ModelTuningState? Tuning { get; init; }
    public double Get(string key) => Values[key];
    public int Integer(string key) => checked((int)Get(key));
    [JsonIgnore] public string Cot => MusicFlashCatalog.IsFlash(Variation) ? Integer("abc") == 1 ? "full" : "off"
        : MusicModelVariants.ExternalPipeline(Variation) ? "off" : new[] { "full", "melody", "off" }[Integer("cot")];
    [JsonIgnore] public int PlanLimit => MusicModelVariants.ExternalPipeline(Variation) || Cot == "off" ? 0 : Integer("abc_sampling.max_tokens");
    public int SequenceLimit(int duration) => MusicModelVariants.ExternalPipeline(Variation) ? 0 : Math.Min(Integer("semantic_sampling.max_tokens"), checked(duration * MusicDurationPolicy.FramesPerSecond));
    [JsonIgnore] public double Guidance => Hybrid is not null || MusicFlashCatalog.IsFlash(Variation) ? 1 : MusicHeartMuLaCatalog.IsHeart(Variation) ? Get("cfg_scale") : MusicDiffRhythmCatalog.IsDiff(Variation) ? Get("cfg") : MusicAceCatalog.IsAce(Variation) ? 1 : Get("cfg_scale") < 0 ? Cot == "off" ? 1.01 : 1 : Get("cfg_scale");
    [JsonIgnore] public string Instruction => Hybrid is not null || MusicFlashCatalog.IsFlash(Variation) ? "" : MusicHeartMuLaCatalog.IsHeart(Variation) ? "Generate music from lyrics and tags." : MusicDiffRhythmCatalog.IsDiff(Variation) ? "Generate music from lyrics and style." : MusicAceCatalog.IsAce(Variation) ? "Fill the audio semantic mask based on the given conditions:" : Cot switch {
        "melody" => "Generate a melody-only ABC transcription without chord symbols, then generate music with codec tokens from the given conditions.",
        "off" => "Generate music with codec tokens from the given conditions.",
        _ => MusicTextBudget.DefaultInstruction };
    public MusicExpertSettings Snapshot() => this with { Values = new(Values, StringComparer.Ordinal), TextValues = new(TextValues, StringComparer.Ordinal), Tuning = Tuning?.Snapshot() };
    public bool SameAs(MusicExpertSettings other) => Variation == other.Variation && StudioSolver == other.StudioSolver && Ftw == other.Ftw && Hybrid == other.Hybrid && Values.Count == other.Values.Count && Values.All(p => other.Values.TryGetValue(p.Key, out var v) && v == p.Value) && TextValues.Count == other.TextValues.Count && TextValues.All(p => other.TextValues.TryGetValue(p.Key, out var v) && v == p.Value);
    public void Validate()
    {
        if (!MusicModelVariants.Supported(Variation)) throw new InvalidDataException("Unsupported settings variation.");
        var ftw = MusicFtwCatalog.IsFtw(Variation);
        if (ftw != (Ftw is not null)) throw new InvalidDataException("Music.Ftw.InvalidSettings");
        Ftw?.Validate();
        if (StudioSolver is not ("midpoint" or "ab2") || !ftw && Variation != MusicStudioRuntime.Variation && StudioSolver != "midpoint")
            throw new InvalidDataException("Unsupported Studio solver.");
        if (Values is null) throw new InvalidDataException("Missing parameter values.");
        if (TextValues is null) throw new InvalidDataException("Missing text parameter values.");
        if (MusicHybridCatalog.IsHybrid(Variation) != (Hybrid is not null))
            throw new InvalidDataException("Music.Hybrid.InvalidSettings");
        if (Hybrid is not null) { Hybrid.Validate(this); return; }
        if (MusicFlashCatalog.IsFlash(Variation)) { MusicFlashCatalog.Validate(this); return; }
        if (MusicHeartMuLaCatalog.IsHeart(Variation)) { MusicHeartMuLaCatalog.Validate(this); return; }
        if (MusicDiffRhythmCatalog.IsDiff(Variation)) { MusicDiffRhythmCatalog.Validate(this); return; }
        if (MusicAceCatalog.IsAce(Variation)) { MusicAceCatalog.Validate(this); return; }
        if (TextValues.Count != 0) throw new InvalidDataException("Unexpected YuE text parameters.");
        if (Variation == MusicModelVariants.Bf16 && (Values.GetValueOrDefault("lm_seed", -2) != -1 || Values.GetValueOrDefault("peak_clip", -2) != 10))
            throw new InvalidDataException("BF16 uses one seed and does not support peak_clip.");
        Tuning?.Validate();
        if (Tuning is not null && Tuning.Profile != MusicTuningProfile.ForVariation(Variation))
            throw new InvalidDataException("Tuning profile belongs to another model variation.");
        var unknown = Values.Keys.Except(MusicExpertCatalog.Parameters.Select(p => p.Key)).ToArray();
        if (unknown.Length != 0) throw new InvalidDataException("Unknown parameters: " + string.Join(", ", unknown));
        foreach (var p in MusicExpertCatalog.Parameters)
        {
            if (!Values.TryGetValue(p.Key, out var v)) throw new InvalidDataException("Missing parameter: " + p.Key);
            if (!double.IsFinite(v) || v < p.Minimum || v > p.Maximum || p.Step == 1 && v != Math.Truncate(v))
                throw new InvalidDataException($"Invalid {p.Key}: {v}; range {p.Minimum}…{p.Maximum}.");
        }
        foreach (var prefix in new[] { "abc_sampling", "semantic_sampling" })
            if (Get(prefix + ".min_tokens") > Get(prefix + ".max_tokens"))
                throw new InvalidDataException(prefix + ": min_tokens exceeds max_tokens.");
        // -1 is automatic. Fractional negative guidance values have no distinct native meaning.
        if (Get("cfg_scale") < 0 && Get("cfg_scale") != -1) throw new InvalidDataException("cfg_scale: use -1 for automatic.");
    }
    public object Sampling(string prefix, int maximum) => new {
        temperature = Get(prefix + ".temperature"), top_p = Get(prefix + ".top_p"), top_k = Integer(prefix + ".top_k"),
        repetition_penalty = Get(prefix + ".repetition_penalty"), penalty_window = Integer(prefix + ".penalty_window"),
        min_tokens = Math.Min(Integer(prefix + ".min_tokens"), maximum), max_tokens = maximum };
}
