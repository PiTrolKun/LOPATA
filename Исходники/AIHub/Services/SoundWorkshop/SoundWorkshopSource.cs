namespace AIHub.Services;

internal sealed record SoundWorkshopCue(double Start, double End, string Text);

/// <summary>Stable take identity and durable files. A legacy pair can have no standalone mix.</summary>
internal sealed record SoundWorkshopSource(string Id, string Title, string MixPath, string? VoicePath = null,
    string? MusicPath = null, double PositionSeconds = 0, string? JobId = null, int Variant = 0,
    string? Artist = null, string? Lyrics = null, string? Variation = null, long? LanguageSeed = null,
    long? SoundSeed = null, string? OriginalJobId = null, int? OriginalVariant = null,
    DateTimeOffset? CreatedAt = null, string? ModelRevision = null, SoundWorkshopCue[]? Cues = null,
    long? ScoreSeed = null);
