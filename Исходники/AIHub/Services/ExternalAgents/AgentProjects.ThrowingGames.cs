using System.IO;
using System.Text.Json.Serialization.Metadata;
using AIHub.Services.GameSounds;
using AIHub.Services.ThrowingGames;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private static void DescribePartPrimitiveDraft(JsonTypeInfo info)
    {
        if (info.Type != typeof(ThrowingGamePartPrimitive)) return;
        for (var index = info.Properties.Count - 1; index >= 0; index--)
            if (info.Properties[index].Name is "textureFile" or "texturePerFace") info.Properties.RemoveAt(index);
    }

    private sealed class ThrowingGameDraft : Draft
    {
        public string ImageModelId { get; init; } = VisualScenario.VisualComponents.Turbo;
        public ProjectileDraft? Projectile { get; init; }
        public LauncherDraft? Launcher { get; init; }
        public RoundTargetDraft? RoundTarget { get; init; }
        public PartDraft[]? Parts { get; init; }
        public int? MusicVolumePercent { get; init; }
        public ThrowingGameMusicEra? MusicEra { get; init; }
        public ThrowingEffectDraft[]? SoundEffects { get; init; }

        internal override object Create(Scenario scenario)
        {
            if (!ThrowingGameProjects.IsValidRequestedTitle(Title))
                throw new InvalidDataException("Use a valid project filename of at most 160 characters.");
            if (!ThrowingGameProjects.SupportsImageModel(ImageModelId))
                throw new InvalidDataException("Choose a supported game image model.");
            var settings = Projectile?.Settings();
            if (settings is { IsValid: false })
                throw new InvalidDataException("Projectile settings are outside the supported ranges.");
            var launcher = Launcher is { } draft ? new ThrowingGameLauncherSettings(draft.ForceKgf, draft.RunBoostPercent) : null;
            if (launcher is { IsValid: false })
                throw new InvalidDataException("Launcher force must be 0–100 kgf and run boost 0–30 percent.");
            var target = RoundTarget?.Settings();
            if (target is { IsValid: false })
                throw new InvalidDataException("Round target settings are outside the supported ranges.");
            if (Parts is { Length: > ThrowingGamePart.MaximumParts } || Parts?.Any(part => part is null) == true)
                throw new InvalidDataException("The parts list contains too many entries or an empty entry.");
            var parts = Parts?.Select(part => part.Settings()).ToArray();
            if (parts is not null && !ThrowingGamePart.AreValid(parts))
                throw new InvalidDataException("Each part needs a valid name, mass, softness and at least one valid primitive.");
            if (MusicVolumePercent is < 0 or > 100)
                throw new InvalidDataException("Music volume must be 0–100 percent.");
            var sounds = SoundEffects ?? [];
            if (sounds.Any(sound => sound is null || !Enum.IsDefined(sound.Effect)
                    || !sound.Enabled && !ThrowingGameEffects.Optional.Contains(sound.Effect))
                || sounds.Select(sound => sound.Effect).Distinct().Count() != sounds.Length)
                throw new InvalidDataException("Supply each sound effect once. Only optional sound effects can be disabled.");
            foreach (var sound in sounds)
                if (sound.Code is not null) GameSoundRecipes.Validate(sound.Code);
            var projects = new ThrowingGameProjects();
            var project = projects.Create(Title);
            if (project.ImageModelId != ImageModelId) project = projects.SaveImageModel(project, ImageModelId);
            if (settings is not null) project = projects.SaveProjectile(project, settings);
            if (launcher is not null) project = projects.SaveLauncher(project, launcher);
            if (target is not null) project = projects.SaveRoundTarget(project, target);
            if (parts is { Length: > 0 }) project = projects.SaveParts(project, parts);
            if (MusicVolumePercent is not null || MusicEra is not null)
                projects.SetMusicOptions(project.Id, MusicVolumePercent, MusicEra);
            foreach (var sound in sounds)
                projects.SaveEffect(project.Id, sound.Effect, current => current with { Code = sound.Code, Enabled = sound.Enabled });
            return InLibrary(scenario, project.Id);
        }
    }

    private sealed class ThrowingEffectDraft
    {
        public required ThrowingGameEffect Effect { get; init; }
        public bool Enabled { get; init; } = true;
        public GameSoundParameters? Code { get; init; }
    }

    private sealed class PartDraft
    {
        public required string Name { get; init; }
        public double MassKg { get; init; } = 1;
        public double Softness { get; init; } = 50;
        public required ThrowingGamePartPrimitive[] Primitives { get; init; }

        internal ThrowingGamePart Settings() => new(Guid.NewGuid(), Name, MassKg, Softness, Primitives);
    }

    private sealed class RoundTargetDraft
    {
        public double DiameterInShovels { get; init; } = 2;
        public double CenterSoftness { get; init; } = 100;
        public int Points { get; init; } = 1;

        internal ThrowingGameRoundTargetSettings Settings() => new(DiameterInShovels, CenterSoftness, Points);
    }

    private sealed class LauncherDraft
    {
        public double ForceKgf { get; init; } = 20;
        public double RunBoostPercent { get; init; } = 30;
    }

    private sealed class ProjectileDraft
    {
        public ThrowingGameProjectilePoint Center { get; init; } = new();
        public double MassKg { get; init; } = 10.1;
        public int BladeDurability { get; init; } = 100;
        public int HandleDurability { get; init; } = 60;
        public int ContactDamage { get; init; } = 1;
        public double GuaranteedDeviation { get; init; } = 10;
        public double ChanceAtThreshold { get; init; } = 90;

        internal ThrowingGameProjectileSettings Settings() => new()
        {
            Center = Center,
            MassKg = MassKg,
            BladeDurability = BladeDurability,
            HandleDurability = HandleDurability,
            ContactDamage = ContactDamage,
            GuaranteedDeviation = GuaranteedDeviation,
            ChanceAtThreshold = ChanceAtThreshold
        };
    }
}
