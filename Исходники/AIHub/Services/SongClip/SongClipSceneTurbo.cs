using System.IO;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed record SongClipSceneAcceleration(
    [property: JsonPropertyName("turbo")] bool Turbo,
    [property: JsonPropertyName("reason")] string Reason);

internal static class SongClipSceneTurbo
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Articulation = new(
        @"\b(?:lip[- ]?sync\w*|sing(?:s|ing)?|sang|mouth\w*|articulat\w*|vocaliz\w*|по[её]т|поющ\w*|артикуляци\w*|губ\w*|вокал\w*)\b", Options);
    private static readonly Regex FastMotion = new(
        @"\b(?:danc(?:e[sd]?|ing)|choreograph\w*|fast(?:er)?|rapid\w*|quick\w*|sudden\w*|frantic\w*|brisk\w*|run(?:s|ning)?|sprint\w*|dash\w*|jump\w*|spin\w*|whip[- ]pan|shaky|jerky|тан[цч]\w*|хореограф\w*|быстр\w*|резк\w*|рыв\w*|беж\w*|бег\w*|прыга\w*)\b", Options);
    private static readonly Regex CalmMotion = new(
        @"\b(?:slow(?:ly)?|smooth(?:ly)?|gentl(?:e|y)|still|stationary|static|tranquil|calm(?:ly)?|unhurried|плавн\w*|спокойн\w*|медленн\w*|неподвижн\w*|статичн\w*)\b", Options);

    internal static SongClipSceneAcceleration Choose(SongClipMontageShot shot, bool? manual = null)
    {
        if (manual is { } selected) return new(selected, "manual");
        if ((shot.PerformerVisible && shot.ShotSize == "close_up") || Articulation.IsMatch(shot.Prompt))
            return new(false, "articulation");
        if (FastMotion.IsMatch(shot.Prompt)) return new(false, "motion");
        return CalmMotion.IsMatch(shot.Prompt) ? new(true, "calm") : new(false, "uncertain");
    }

    internal static SongClipMontagePlan Freeze(SongClipMontagePlan plan, SongClipMontagePlan? saved = null)
    {
        if (saved is not null && saved.Shots.Length != plan.Shots.Length)
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var shots = plan.Shots.Select((shot, offset) =>
        {
            var stored = saved?.Shots[offset];
            if (stored is not null && (stored.Index != shot.Index || stored.SceneAcceleration is null
                || shot.SceneAcceleration is { } approved && approved != stored.SceneAcceleration))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            return shot with { SceneAcceleration = shot.SceneAcceleration ?? stored?.SceneAcceleration ?? Choose(shot) };
        }).ToArray();
        return Validate(plan with { Shots = shots });
    }

    internal static SongClipMontagePlan Validate(SongClipMontagePlan plan)
    {
        if (plan.Shots.Any(shot => shot.SceneAcceleration is not
            ({ Reason: "manual" } or { Turbo: true, Reason: "calm" }
                or { Turbo: false, Reason: "articulation" or "motion" or "uncertain" })))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        return plan;
    }
}
