using System.IO;
using System.Security.Cryptography;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services.Characters;

internal sealed record CharacterSelection(CharacterCard Card, CharacterImage[] Images)
{
    internal static CharacterImage[] Available(CharacterCard card, IEnumerable<string?> existing, bool alreadyAdded)
    {
        var imported = existing.ToHashSet(StringComparer.Ordinal);
        return (alreadyAdded ? card.Additional.AsEnumerable() : card.Additional.Prepend(card.Main))
            .Where(image => !imported.Contains(image.Id)).ToArray();
    }

    internal static void ApplyPerformer(MusicPreferences preferences, CharacterCard card)
    {
        var index = preferences.Performers.FindIndex(performer => performer.Id == card.Id);
        var name = card.Performer.Name;
        for (var suffix = 2; !MusicPreferences.ValidPerformerName(name, preferences.Performers, card.Id); suffix++)
            name = $"{card.Performer.Name} {suffix}";
        var performer = card.Performer.Copy() with { Name = name };
        if (index >= 0) preferences.Performers[index] = performer;
        else preferences.Performers.Add(performer);
    }

    internal string Description(CharacterImage image, Func<string, string> localize)
    {
        if (!string.IsNullOrWhiteSpace(image.Description)) return image.Description.Trim();
        return image.Id == Card.Main.Id
            ? localize("Characters.DefaultTemplate").Replace(CharacterLibrary.NameToken, Card.Performer.Name, StringComparison.Ordinal)
            : string.Format(localize("Characters.ReferenceFallback"), Array.FindIndex(Card.Additional, item => item.Id == image.Id) + 1, Card.Performer.Name);
    }

    internal static async Task<string> CopyImageAsync(CharacterImage image, CharacterLibrary library, string folder, CancellationToken token)
    {
        var source = library.ImagePath(image);
        var target = Path.Combine(folder, Path.GetFileName(source));
        SafeUpdatePath.RejectLinks(target);
        if (File.Exists(target))
        {
            await Match(target);
            return target;
        }
        Directory.CreateDirectory(folder);
        var staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var input = File.OpenRead(source))
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await input.CopyToAsync(output, token); await output.FlushAsync(token); }
            await Match(staging);
            token.ThrowIfCancellationRequested();
            try { File.Move(staging, target); }
            catch (IOException) when (File.Exists(target)) { await Match(target); }
            return target;
        }
        finally { File.Delete(staging); }

        async Task Match(string path)
        {
            await using var input = File.OpenRead(path);
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token)) != image.Hash)
                throw new InvalidDataException("Characters.InvalidImage");
        }
    }
}
