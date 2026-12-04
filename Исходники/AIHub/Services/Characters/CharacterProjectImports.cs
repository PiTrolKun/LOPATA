using System.IO;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.Characters;

internal static class CharacterProjectImports
{
    internal static async Task<SongClipReference[]> SongClipAsync(SongClipStore store, SongClipProject project, CharacterSelection selection,
        bool montage, Func<string, string> localize, CancellationToken token, CharacterLibrary? library = null)
    {
        var existing = SongClipReferences.For(project);
        var previous = existing.Where(item => item.CharacterId == selection.Card.Id).ToArray();
        var candidates = Select(selection, previous.Select(item => item.CharacterImageId), previous.Length != 0);
        var additions = candidates.Where(image => existing.All(item => item.File != $"attachments/{image.Hash}.png")).ToArray();
        if (!montage && existing.Length + additions.Length > SongClipReferences.MaximumCount)
            throw new InvalidDataException("SongClip.ReferenceLimit");
        var updated = existing.ToList();
        var folder = Path.Combine(store.Folder(project.Id), "attachments");
        foreach (var image in additions)
        {
            var file = await CharacterSelection.CopyImageAsync(image, library ?? CharacterLibrary.Default, folder, token);
            updated.Add(new("attachments/" + Path.GetFileName(file), "performer", selection.Description(image, localize))
            { CharacterId = selection.Card.Id, CharacterImageId = image.Id });
        }
        return updated.ToArray();
    }

    internal static async Task<ShortsReference[]> ShortsAsync(ShortsProjects store, ShortsProject project, ShortsDraft draft,
        CharacterSelection selection, Func<string, string> localize, CancellationToken token, CharacterLibrary? library = null)
    {
        var existing = draft.Images;
        var previous = existing.Where(item => item.CharacterId == selection.Card.Id).ToArray();
        var candidates = Select(selection, previous.Select(item => item.CharacterImageId), previous.Length != 0);
        var folder = store.CharacterAttachments(project.Id, draft.OutputPath);
        var additions = candidates.Where(image => existing.All(item => !string.Equals(
            item.Path, Path.Combine(folder, image.Hash + ".png"), StringComparison.OrdinalIgnoreCase))).ToArray();
        if (!draft.FromSong && existing.Length + additions.Length > ShortsJob.DescriptionImageLimit)
            throw new InvalidDataException("Shorts.ImageLimit");
        var updated = existing.ToList();
        foreach (var image in additions)
        {
            var file = await CharacterSelection.CopyImageAsync(image, library ?? CharacterLibrary.Default, folder, token);
            updated.Add(new(file, selection.Description(image, localize)) { CharacterId = selection.Card.Id, CharacterImageId = image.Id });
        }
        return updated.ToArray();
    }

    internal static CharacterImage[] Select(CharacterSelection selection, IEnumerable<string?> imported, bool alreadyAdded)
    {
        var selected = selection.Images.Select(image => image.Id).ToHashSet(StringComparer.Ordinal);
        return CharacterSelection.Available(selection.Card, imported, alreadyAdded)
            .Where(image => image.Id == selection.Card.Main.Id || selected.Contains(image.Id))
            .DistinctBy(image => image.Hash).ToArray();
    }

    internal static void AttachVideoReference(VideoPreparationProject project, VideoReferenceFile file,
        CharacterSelection selection, CharacterImage image, Func<string, string> localize)
    {
        var references = VideoReferences.Ensure(project);
        file.Image.Name = selection.Card.Performer.Name;
        file.Image.CharacterId = selection.Card.Id;
        file.Image.CharacterImageId = image.Id;
        project.Attachments.Add(new(file.Path, file.Image.AttachmentRole));
        references.Images.Add(file.Image);
        VideoReferences.Bind(project, file.Image.Id, "", "appearance", selection.Description(image, localize));
        references.SelectedImageId = file.Image.Id;
    }
}
