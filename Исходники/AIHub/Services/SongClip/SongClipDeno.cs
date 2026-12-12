using System.Text.Json.Serialization;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal enum SongClipLipSync { Gentle, Enhanced, Maximum }

internal sealed record SongClipDenoSettings(int Width = 1920, int Height = 1080)
{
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

    internal static SongClipMontageSettings Generation(SongClipSettings settings)
    {
        var steps = Output(settings).Turbo ? 12 : 30;
        return Intermediate(settings).Width == 1080
            ? new() { Width = 576, Height = 1024, Steps = steps }
            : new() { Width = 1024, Height = 576, Steps = steps };
    }
}
