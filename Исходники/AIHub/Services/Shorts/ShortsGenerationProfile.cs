using AIHub.Models;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.Shorts;

internal readonly record struct ShortsGenerationProfile(bool FromSong, bool Deno, bool Accelerate, bool Turbo = false,
    bool ManagedCodecOpsd = false, string? VisualEnhancerVersion = null, bool MaintenanceComfy = false, bool Gemma = false)
{
    internal static ShortsGenerationProfile FromDraft(ShortsDraft draft) =>
        draft.FromSong ? new(true, true, true, draft.TurboDeno,
                SongClipDenoCodecOpsd.NeedsManagedBundle(draft.TurboDeno, draft.Images.Length),
                MaintenanceComfy: VideoH3RuntimeCatalog.UsesMaintenanceComfy)
            : new(false, draft.UseDeno, draft.UseDeno && (draft.AccelerateDeno || draft.TurboDeno), draft.UseDeno && draft.TurboDeno,
                VisualEnhancerVersion: draft.UseDeno ? null : UpscaleComponents.VisualEnhancerCurrent,
                MaintenanceComfy: VideoH3RuntimeCatalog.UsesMaintenanceComfy, Gemma: draft.Timing != ShortsTiming.Legacy);

    internal static ShortsGenerationProfile FromJob(ShortsJob job) =>
        job.FromSong
            ? new(true, job.Song is { } song && SongClipModes.IsDeno(song),
                job.Song is { } attempt && SongClipDeno.Accelerated(attempt),
                job.Song is { } turbo && SongClipDeno.IsTurbo(turbo),
                job.Song is { ManagedCodecOpsd: true } codec && SongClipDenoCodecOpsd.IsSelected(codec),
                MaintenanceComfy: job.Song?.MaintenanceComfy == true)
            : new(false, job.Description?.Deno is not null,
                job.Description?.Deno?.UsesAcceleration == true, job.Description?.Deno?.Turbo == true,
                VisualEnhancerVersion: job.VisualEnhancerVersion, MaintenanceComfy: job.Description?.MaintenanceComfy == true,
                Gemma: job.NeedsScript);

    internal ManagedModelArtifactCard[] Cards(string root)
    {
        if (FromSong)
        {
            var cards = SongClipVariantCatalog.Cards(Deno ? SongClipDeno.Mode : SongClipModes.Montage, root, Accelerate, MaintenanceComfy);
            return Deno && Turbo && ManagedCodecOpsd ? [.. cards, SongClipDenoCodecOpsd.Card(root)] : cards;
        }
        var baseCards = VideoH3Catalog.RuntimeCards(root, MaintenanceComfy);
        if (Gemma) baseCards = [ManagedModelCatalog.CreateLetItOut(root), .. baseCards];
        return Deno ? [.. baseCards, .. SongClipDenoComponents.Cards(root, Accelerate)] : [.. baseCards];
    }
}
