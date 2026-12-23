using System.IO;

namespace AIHub.Services.SongClip;

internal static class SongClipUltraSwitch
{
    internal static bool Active(SongClipProject project) => project.Model == H3MusicRunner.ModelId
        && project.Settings.Motion.Mode == SongClipDeno.Mode
        && project.Settings.Deno is { } deno && (deno.UltraProfile is not null || deno.UltraRevision != 0);

    internal static bool Supported(SongClipDenoSettings? deno) =>
        deno is { UltraRevision: SongClipUltra.Revision, UltraProfile: { } profile }
        && SongClipUltra.IsValid(profile)
        && SongClipDeno.Sizes.Any(option => option.Width == deno.Width && option.Height == deno.Height)
        && deno.LipSync is { } lipSync && Enum.IsDefined(lipSync)
        && deno == SongClipUltra.Create(profile, deno.Width, deno.Height, lipSync);

    internal static SongClipDenoSettings Selection(SongClipProject project, bool portrait) =>
        project.UltraSettings ?? SongClipUltra.Create("RV91C", portrait ? 2160 : 3840, portrait ? 3840 : 2160,
            project.Settings.Deno?.LipSync);

    internal static void Enter(SongClipProject project, SongClipDenoSettings selected)
    {
        if (Active(project) || !Supported(selected)) throw new InvalidDataException("SongClip.InvalidSettings");
        project.LegacyModel = project.Model;
        project.LegacySettings = project.Settings;
        project.NewDirection = true;
        project.Model = H3MusicRunner.ModelId;
        project.Settings = SongClipProject.DefaultDenoSettings() with
        {
            Deno = selected, Prompt = project.Settings.Prompt, Seed = project.Settings.Seed
        };
        project.UltraSettings = selected;
    }

    internal static bool IncompatibleReturn(SongClipProject project) =>
        project.HasDirectionCards && project.LegacyModel is { } model &&
        (model != H3MusicRunner.ModelId || project.LegacySettings?.Motion.Mode != SongClipDeno.Mode);

    internal static void Leave(SongClipProject project, bool useDeno = false)
    {
        if (!Active(project)) return;
        if (IncompatibleReturn(project))
        {
            if (useDeno)
            {
                project.LegacyModel = null;
                project.LegacySettings = null;
            }
            else throw new InvalidDataException("SongClip.Direction.Unsupported");
        }
        // A draft created directly in ULTRA can have no previous engine selection.
        var previous = project.LegacySettings ?? SongClipProject.DefaultDenoSettings();
        project.Model = project.LegacyModel ?? SongClipVariantCatalog.Default.Model;
        project.UltraSettings = project.Settings.Deno;
        project.Settings = previous with { Prompt = project.Settings.Prompt };
        project.NewDirection = project.Model == H3MusicRunner.ModelId && project.Settings.Motion.Mode == SongClipDeno.Mode;
        project.LegacySettings = null;
        project.LegacyModel = null;
    }
}
