using System.IO;
using AIHub.Services.GameSounds;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameEffect
{
    Footsteps, Throw, Cannon, ObjectImpact, TerrainImpact, PartCollision, ShovelBreak, Flyby, AimLock, Domino
}

internal sealed record ThrowingGameEffectFile(string Hash, string Name)
{
    internal bool IsValid => Hash is { Length: 64 } && Hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
        && Name is { Length: > 0 and <= 160 } && !Name.Any(char.IsControl);
}

internal sealed record ThrowingGameEffectSettings(bool UseFile = false, bool Enabled = true,
    GameSoundParameters? Code = null, ThrowingGameEffectFile? File = null)
{
    internal void Validate()
    {
        if (File is { IsValid: false } || UseFile && File is null)
            throw new InvalidDataException("ThrowingGames.Effect.Invalid");
        if (Code is not null) GameSoundRecipes.Validate(Code);
    }
}

internal static class ThrowingGameEffects
{
    internal static ThrowingGameEffect[] Main(bool side) => side
        ? [ThrowingGameEffect.Cannon, ThrowingGameEffect.ObjectImpact, ThrowingGameEffect.TerrainImpact,
            ThrowingGameEffect.PartCollision, ThrowingGameEffect.ShovelBreak]
        : [ThrowingGameEffect.Footsteps, ThrowingGameEffect.Throw, ThrowingGameEffect.ObjectImpact,
            ThrowingGameEffect.TerrainImpact, ThrowingGameEffect.PartCollision, ThrowingGameEffect.ShovelBreak];

    internal static IReadOnlyList<ThrowingGameEffect> Optional { get; } =
        [ThrowingGameEffect.Flyby, ThrowingGameEffect.AimLock, ThrowingGameEffect.Domino];

    internal static GameSoundParameters Preset(ThrowingGameEffect effect)
    {
        var sound = effect switch
        {
            ThrowingGameEffect.Footsteps => Tone("triangle", 105, 135, 44, attack: 2, release: 95, noise: 84, brightness: 38, level: 53),
            ThrowingGameEffect.Throw => Tone("triangle", 205, 770, 100, attack: 40, release: 150, noise: 76, brightness: 69, level: 55),
            ThrowingGameEffect.Cannon => Tone("triangle", 400, 123, 34, attack: 1, release: 389, noise: 62, brightness: 55, level: 83),
            ThrowingGameEffect.ObjectImpact => Tone("square", 112, 380, 142, attack: 1, release: 105, noise: 51, brightness: 59, level: 48),
            ThrowingGameEffect.TerrainImpact => Tone("sine", 164, 92, 32, attack: 2, release: 155, noise: 81, brightness: 27, level: 56),
            ThrowingGameEffect.PartCollision => Tone("triangle", 76, 495, 220, attack: 1, release: 71, noise: 36, brightness: 64, level: 43),
            ThrowingGameEffect.ShovelBreak => Tone("saw", 166, 580, 70, attack: 1, release: 157, noise: 72, brightness: 77, level: 66),
            ThrowingGameEffect.Flyby => Tone("sine", 260, 1130, 280, attack: 72, release: 170, noise: 63, brightness: 74, level: 40),
            ThrowingGameEffect.AimLock => Tone("sine", 42, 1100, 830, attack: 1, release: 39, noise: 6, brightness: 78, level: 32),
            ThrowingGameEffect.Domino => Tone("triangle", 300, 523, 523, attack: 3, release: 202, noise: 0, brightness: 74, level: 35)
                with { ArpeggioSemitones = 7 },
            _ => throw new ArgumentOutOfRangeException(nameof(effect))
        };
        return sound with { Seed = 10051 + (uint)effect * 539 };
    }

    private static GameSoundParameters Tone(string waveform, int duration, int startHz, int endHz,
        int attack, int release, int noise, int brightness, int level) => new()
    {
        Waveform = waveform, DurationMs = duration, StartHz = startHz, EndHz = endHz, AttackMs = attack,
        ReleaseMs = release, NoisePercent = noise, Brightness = brightness, LevelPercent = level
    };

    internal static byte[] Render(ThrowingGameEffect effect, GameSoundParameters? draft = null, CancellationToken token = default) =>
        GameSoundSynthesizer.ToBytes(GameSoundSynthesizer.Render([new(GameSoundRecipe.Create(effect.ToString(), draft ?? Preset(effect)))], token));
}
