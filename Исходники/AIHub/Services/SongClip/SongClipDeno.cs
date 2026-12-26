using System.Text.Json.Serialization;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal enum SongClipLipSync { Gentle, Enhanced, Maximum }

internal sealed record SongClipDenoSettings(int Width = 1920, int Height = 1080)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UltraProfile { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int UltraRevision { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Accelerate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Turbo { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SituationalTurbo { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DenoQuality Quality { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipLipSync? LipSync { get; init; }

    internal bool UsesAcceleration => Accelerate || Turbo;
}

internal static class SongClipDeno
{
    internal const string Mode = "deno";
    internal const string Title = "Deno RTX";
    internal const string Worker = "song_clip_deno.py";
    internal const string AcceleratedWorker = "song_clip_deno_sol.py";
    internal const string TurboWorker = "song_clip_deno_turbo.py";
    internal const string SceneTurboWorker = "song_clip_deno_scene_turbo.py";
    internal const string LipSyncWorker = "song_clip_deno_lipsync.py";
    internal const string FinishWorker = "song_clip_deno_finish.py";
    internal static readonly SongClipDenoSettings[] Sizes = [new(1920, 1080), new(3840, 2160), new(1080, 1920), new(2160, 3840)];

    internal static SongClipDenoSettings Output(SongClipSettings settings)
    {
        var deno = settings.Deno ?? new();
        return deno.Quality == DenoQuality.None ? deno : deno.Width < deno.Height
            ? deno with { Width = 2160, Height = 3840 }
            : deno with { Width = 3840, Height = 2160 };
    }
    internal static bool Accelerated(SongClipAttempt attempt) =>
        attempt.Model == H3MusicRunner.ModelId && SongClipModes.IsDeno(attempt) && attempt.Settings.Deno?.UsesAcceleration == true;
    internal static bool IsTurbo(SongClipAttempt attempt) => Accelerated(attempt) && attempt.Settings.Deno?.Turbo == true;
    internal static bool IsSituational(SongClipAttempt attempt) => IsTurbo(attempt) && attempt.Settings.Deno?.SituationalTurbo == true;
    internal static string LipSyncId(SongClipLipSync mode) => mode switch
    {
        SongClipLipSync.Gentle => "gentle",
        SongClipLipSync.Enhanced => "enhanced",
        SongClipLipSync.Maximum => "maximum",
        _ => throw new System.IO.InvalidDataException("SongClip.InvalidSettings")
    };
    internal static SongClipDenoSettings Intermediate(SongClipSettings settings) =>
        Output(settings) is { Width: var width, Height: var height } && width < height ? new(1080, 1920) : new();

    internal const DenoQuality Experimental = DenoQuality.Motion | DenoQuality.Background
        | DenoQuality.LightDetail | DenoQuality.DenseFinish;

    internal static string QualityHistory(DenoQuality quality)
    {
        var options = quality & Experimental;
        return options == DenoQuality.None ? "" : $"; requested Deno options: {options}";
    }

    internal static SongClipAttempt ForNewAttempt(SongClipAttempt attempt, bool? managed = null)
    {
        if (!SongClipModes.IsDeno(attempt)) return attempt;
        return SongClipDenoCodecOpsd.SelectForNewAttempt(attempt with
        {
            DenoRevision = 1,
            UltraMotionRevision = SongClipUltraMotion.RevisionFor(attempt.Settings.Deno?.UltraProfile),
            UltraImprovementRevision = SongClipUltraImprovements.RevisionFor(attempt.Settings.Deno?.UltraProfile)
        }, managed);
    }

    internal static SongClipMontageSettings Generation(SongClipSettings settings, int revision = 1)
    {
        var deno = Output(settings);
        var steps = deno.Turbo ? (revision == 0 ? 12 : 11) : 30;
        // A montage needs a uniform canvas, including scenes that keep their original grid.
        var larger = deno.UsesAcceleration && (!deno.Turbo || deno.SituationalTurbo)
            && (deno.Quality & (DenoQuality.Background | DenoQuality.LightDetail)) != 0;
        var (w, h) = deno.UltraProfile is not null ? (2048, 1152) : larger ? (1536, 864) : (1024, 576);
        return Intermediate(settings).Width == 1080
            ? new() { Width = h, Height = w, Steps = steps }
            : new() { Width = w, Height = h, Steps = steps };
    }
}
