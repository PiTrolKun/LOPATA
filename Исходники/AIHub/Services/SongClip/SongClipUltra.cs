using System.IO;

namespace AIHub.Services.SongClip;

internal static class SongClipUltra
{
    internal const int Revision = 1;
    internal const string Worker = "song_clip_deno_ultra.py";
    internal const string Title = "ULTRA LOPATA";
    internal static readonly string[] Profiles = ["SS12", "RV91C", "RG91", "RV91"];
    internal static bool IsValid(string? profile) => profile is not null && Profiles.Contains(profile, StringComparer.Ordinal);
    internal static string NameKey(string profile) => profile switch
    {
        "SS12" => "SongClip.Ultra.Speed",
        "RV91C" => "SongClip.Ultra.Balance",
        "RG91" => "SongClip.Ultra.Detail",
        "RV91" => "SongClip.Ultra.DetailPlus",
        _ => "SongClip.InvalidSettings"
    };
    internal static string Label(string profile, int? resolution, Func<string, string> localize)
        => $"{Title} · {localize(NameKey(profile))}" + (resolution switch { 2160 => " · 4K", 1080 => " · 1080p", _ => "" });

    internal static SongClipDenoSettings Create(string profile, int width, int height, SongClipLipSync? lipSync = null)
    {
        if (!IsValid(profile) || !SongClipDeno.Sizes.Any(size => size.Width == width && size.Height == height))
            throw new InvalidDataException("SongClip.InvalidSettings");
        return new(width, height)
        {
            UltraProfile = profile, UltraRevision = Revision, Turbo = true, Accelerate = true,
            LipSync = lipSync ?? SongClipLipSync.Gentle
        };
    }

    internal static string Provenance(SongClipDenoSettings settings, string[]? actions = null, int improvements = 0)
    {
        var final = settings.UltraProfile switch
        {
            "SS12" => "Ref2VA noise shift 1.2",
            "RV91C" => "FL2VA, V61 check",
            "RG91" => "FL2VA, Regenerate-2K",
            "RV91" => "FL2VA, Regenerate-2K, V61 check",
            _ => throw new InvalidDataException("SongClip.InvalidSettings")
        };
        var finish = Math.Min(settings.Width, settings.Height) == 2160 ? "RTX denoise and upscale" : "RTX denoise";
        var schedule = actions is null ? "8+3" : settings.UltraProfile == "SS12"
            ? $"8+3; hand focus prompt {actions.Count(action => action == "hands")}/{actions.Length}"
            : $"12+3 on {actions.Count(action => action != "calm")}/{actions.Length} shots, 8+3 otherwise";
        if (improvements == 1)
        {
            schedule = "10+3, early 2x, adaptive prediction";
            if (settings.UltraProfile == "SS12" && actions is not null)
                schedule += $"; hand focus prompt {actions.Count(action => action == "hands")}/{actions.Length}";
            if (settings.UltraProfile is "RG91" or "RV91") schedule += ", WAS r16 0.45";
            if (settings.UltraProfile == "RV91") final += " 2x, VOVR V1 with face protection";
        }
        return $"recorded-inference; {Title} {settings.UltraProfile} v{settings.UltraRevision}; {schedule}; {final}; {finish}";
    }

    internal static void Validate(SongClipAttempt attempt)
    {
        var settings = attempt.Settings.Deno;
        if (attempt.UltraImprovementRevision != 0
            && (attempt.UltraImprovementRevision != SongClipUltraImprovements.RevisionFor(settings?.UltraProfile)
                || attempt.UltraMotionRevision != SongClipUltraMotion.RevisionFor(settings?.UltraProfile)))
            throw new InvalidDataException("SongClip.InvalidSettings");
        if (attempt.UltraMotionRevision != 0
            && attempt.UltraMotionRevision != SongClipUltraMotion.RevisionFor(settings?.UltraProfile))
            throw new InvalidDataException("SongClip.InvalidSettings");
        if (settings is null || settings is { UltraProfile: null, UltraRevision: 0 }) return;
        if (!SongClipUltraSwitch.Supported(settings) || !SongClipModes.IsDeno(attempt)
            || attempt.DenoRevision != 1 || attempt.CodecOpsd || attempt.ManagedCodecOpsd)
            throw new InvalidDataException("SongClip.InvalidSettings");
    }
}
