using System.IO;
using AIHub.Models;

namespace AIHub.Services.SongClip;

/// <summary>Checks the immutable attempt before it enters the background queue.</summary>
internal static class SongClipAutomaticPreparation
{
    internal static bool NeedsDownload(IEnumerable<ManagedModelArtifactCard> cards) =>
        SongClipVariantCatalog.Files(cards).Any(file => !File.Exists(file.Path)
            || new FileInfo(file.Path).Length != file.File.SizeBytes);

    internal static ManagedModelArtifactCard[] CardsFor(SongClipAttempt attempt, SongClipVariant variant)
    {
        var cards = SongClipVariantCatalog.Cards(variant.Id, attempt.ModelsRoot, SongClipDeno.Accelerated(attempt), attempt.MaintenanceComfy);
        if (attempt.NewDirection)
        {
            if (variant.Id != SongClipDeno.Mode) throw new InvalidDataException("SongClip.InvalidSettings");
            if (attempt.LightPro && attempt.ApprovedScript is null)
            {
                var preparation = attempt.References is { Length: > 0 }
                    ? SongClipDirectionReference.VisionCards(attempt.ModelsRoot)
                    : [ManagedModelCatalog.CreateLetItOut(attempt.ModelsRoot)];
                cards = preparation.Concat(cards).DistinctBy(card => card.ModelArtifactId).ToArray();
            }
            else if (attempt.ApprovedScript is null)
                cards = SongClipFilmier.Cards(attempt.ModelsRoot).Concat(cards).DistinctBy(card => card.ModelArtifactId).ToArray();
        }
        if (attempt.Settings.Deno?.UltraProfile is { } profile)
        {
            if (variant.Id != SongClipDeno.Mode || !SongClipDeno.Accelerated(attempt))
                throw new InvalidDataException("SongClip.InvalidSettings");
            return [.. cards, .. SongClipUltraComponents.Extras(attempt.ModelsRoot, profile, attempt.UltraImprovementRevision)];
        }
        return attempt.ManagedCodecOpsd && SongClipDenoCodecOpsd.IsSelected(attempt) && !SongClipDeno.IsSituational(attempt)
            ? [.. cards, SongClipDenoCodecOpsd.Card(attempt.ModelsRoot)] : cards;
    }

    internal static bool PrepareIfNeeded(SongClipAttempt attempt, Func<SongClipVariant, bool> prepare)
    {
        var variant = SongClipVariantCatalog.Current(attempt.Model, attempt.Settings.Motion.Mode);
        if (SongClipVariantCatalog.IsRetired(attempt)) throw new InvalidOperationException(SongClipVariantCatalog.RetiredMessageKey);
        if (variant.Model != attempt.Model || !variant.Available) throw new InvalidDataException("SongClip.InvalidSettings");
        var cards = CardsFor(attempt, variant);
        if (cards.Length == 0) throw new InvalidDataException("SongClip.DownloadRequired");
        return !NeedsDownload(cards) || prepare(variant);
    }
}
