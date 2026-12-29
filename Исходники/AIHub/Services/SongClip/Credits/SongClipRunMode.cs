namespace AIHub.Services.SongClip;

// Public output facts are stable IDs, never the translated label or the current UI selection.
public sealed record SongClipRunMode(string Preparation, string Variant, string? Profile)
{
    internal static readonly SongClipRunMode LightPro = new("lightPRO", SongClipDeno.Mode, "RV91");

    internal static SongClipRunMode From(SongClipAttempt attempt)
    {
        var variant = SongClipVariantCatalog.Current(attempt.Model, attempt.Settings.Motion.Mode);
        return new(attempt.LightPro ? "lightPRO" : attempt.ApprovedScript != null ? "screenwriter" : "automatic",
            variant.Id, variant.Id == SongClipDeno.Mode ? attempt.Settings.Deno?.UltraProfile : null);
    }

    internal static SongClipRunMode? From(SongClipResult result)
    {
        if (result.LightPro) return result.RunMode is { Preparation: "lightPRO" } mode ? mode : LightPro;
        if (result.RunMode != null) return result.RunMode;
        if (SongClipUltra.IsValid(result.UltraProfile)) return new("", SongClipDeno.Mode, result.UltraProfile);
        // A missing Mode in an old H3 result alone cannot distinguish the connected route
        // from an installation which did not yet record the route.
        if (result.Model == H3MusicRunner.ModelId && string.IsNullOrEmpty(result.Mode)) return null;
        var variant = SongClipVariantCatalog.Variants.FirstOrDefault(v => v.Model == result.Model &&
            (v.Model != H3MusicRunner.ModelId || (v.Mode ?? "connected") == result.Mode));
        return variant == null ? null : new("", variant.Id, null);
    }

    internal static SongClipRunMode? From(OutputProvenance? data)
    {
        if (data?.SongClipMode != null) return data.SongClipMode;
        if (data?.Scenario != "song-to-clip/h3_music_context" || string.IsNullOrEmpty(data.ModelHistory)) return null;
        var facts = data.ModelHistory.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var profile in SongClipUltra.Profiles)
            if (facts.Any(f => f.StartsWith($"{SongClipUltra.Title} {profile} v", StringComparison.Ordinal)))
                return new("", SongClipDeno.Mode, profile);
        if (facts.Contains("deno")) return new("", SongClipDeno.Mode, null);
        if (facts.Contains("montage")) return new("", "montage", null);
        return null;
    }

    internal static string Label(SongClipRunMode? mode, Func<string, string> localize)
    {
        if (mode == null) return localize("SongClip.Credits.ModeUnknown");
        var name = mode.Variant switch
        {
            SongClipDeno.Mode when mode.Profile is { } p && SongClipUltra.IsValid(p) => SongClipUltra.Label(p, null, localize),
            "motion" => "MiniMax H3 · " + localize("SongClip.ConnectedMode"),
            "montage" => "MiniMax H3 · " + localize("SongClip.MontageMode"),
            _ => SongClipVariantCatalog.Variants.FirstOrDefault(v => v.Id == mode.Variant)?.Title
                ?? localize("SongClip.Credits.ModeUnknown")
        };
        return mode.Preparation == "lightPRO" ? "lightPRO · " + name : name;
    }
}
