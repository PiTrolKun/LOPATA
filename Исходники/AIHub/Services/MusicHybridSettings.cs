using System.IO;

namespace AIHub.Services;

/// <summary>One side per row by construction. A false role selects Flash, a true role selects FTW.</summary>
public sealed record MusicHybridSettings(bool PlanFtw = false, bool PerformanceFtw = true, bool SoundFtw = true,
    bool ShortIntro = true, bool FlashStyle = true, bool StudioDecoder = false, int FlashSteps = -1)
{
    internal const string RuntimeRevision = MusicFlashCatalog.SourceRevision + "+" + MusicFtwCatalog.RuntimeRevision;
    internal static bool SupportsRevision(string revision) =>
        revision == RuntimeRevision || revision == MusicFlashCatalog.PreviousRevision + "+" + MusicFtwCatalog.RuntimeRevision;
    internal const string RuntimePack = "acemusic.cpp+" + MusicFtwCatalog.RuntimePack;
    internal string DecoderRevision => !SoundFtw ? MusicFlashCatalog.CompanionRevision :
        StudioDecoder ? MusicComponentCatalog.Revision : MusicFtwCatalog.VaeRevision;
    internal static MusicExpertSettings Defaults() => new()
    {
        Variation = MusicHybridCatalog.Variation, Hybrid = new(),
        Values = new(StringComparer.Ordinal) { ["lm_seed"] = -1, ["seed"] = -1, ["preview"] = 1 }
    };

    internal void Validate(MusicExpertSettings settings)
    {
        if (FlashSteps is not (-1 or 8 or 16 or 32) || settings.Tuning is not null ||
            settings.TextValues.Count != 0 || settings.Values.Count != 3 ||
            !settings.Values.TryGetValue("preview", out var preview) || preview is not (0 or 1) ||
            !ValidSeed("lm_seed") || !ValidSeed("seed"))
            throw new InvalidDataException("Music.Hybrid.InvalidSettings");

        bool ValidSeed(string key) => settings.Values.TryGetValue(key, out var value) &&
            value is >= -1 and <= int.MaxValue && value == Math.Truncate(value);
    }
}
