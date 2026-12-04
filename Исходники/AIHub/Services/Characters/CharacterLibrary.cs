using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VectorGraphics;
using Lopata.Updates;

namespace AIHub.Services.Characters;

internal sealed record CharacterImage(string Id, string Hash, string Description = "");
internal sealed record CharacterCard(string Id, MusicPerformer Performer, CharacterImage Main, CharacterImage[] Additional);

internal sealed class CharacterLibrary(string directory, ImageUtilityProcessor? decoder = null)
{
    internal static CharacterLibrary Default { get; } = new(Path.Combine(AppDataPaths.BaseDirectory, "Characters"));
    internal const string NameToken = "{name}";
    private string Cards => Path.Combine(directory, "Cards");
    private string TemplatePath => Path.Combine(directory, "description-template.json");
    private string CardPath(string id) => Path.Combine(Cards, CheckId(id) + ".json");

    internal CharacterCard[] List()
    {
        SafeUpdatePath.RejectLinks(Cards);
        if (!Directory.Exists(Cards)) return [];
        return Directory.EnumerateFiles(Cards, "*.json").Select(Path.GetFileNameWithoutExtension)
            .OfType<string>().Select(Load).OrderBy(card => card.Performer.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal CharacterCard Load(string id)
    {
        var path = CardPath(id);
        SafeUpdatePath.RejectLinks(path);
        var card = JsonSerializer.Deserialize<CharacterCard>(File.ReadAllBytes(path), BackgroundOperationStore.Options);
        if (card?.Id != id) throw new InvalidDataException("Characters.InvalidCard");
        Validate(card);
        return card;
    }

    internal void Save(CharacterCard card)
    {
        Validate(card);
        using var lease = new BackgroundOperationStore(Path.Combine(directory, "write")).TryOwnOperation()
            ?? throw new IOException("Characters.Busy");
        if (!MusicPreferences.ValidPerformerName(card.Performer.Name, List().Select(item => item.Performer), card.Id))
            throw new InvalidDataException("Music.Wishes.NameError");
        BackgroundOperationStore.SaveAtomic(CardPath(card.Id), card);
    }

    internal void Remove(string id)
    {
        var path = CardPath(id);
        using var lease = new BackgroundOperationStore(Path.Combine(directory, "write")).TryOwnOperation()
            ?? throw new IOException("Characters.Busy");
        SafeUpdatePath.RejectLinks(path);
        File.Delete(path);
    }

    internal string ReadTemplate(string defaultTemplate)
    {
        SafeUpdatePath.RejectLinks(TemplatePath);
        return File.Exists(TemplatePath) ? JsonSerializer.Deserialize<string>(File.ReadAllBytes(TemplatePath)) ?? defaultTemplate : defaultTemplate;
    }

    internal void SaveTemplate(string? value)
    {
        SafeUpdatePath.RejectLinks(TemplatePath);
        if (value is null) File.Delete(TemplatePath);
        else if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Characters.EmptyTemplate");
        else BackgroundOperationStore.SaveAtomic(TemplatePath, value.Trim());
    }

    internal async Task<CharacterImage> ImportAsync(string source, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(directory);
        byte[] png;
        if (Path.GetExtension(source).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            await using var input = File.OpenRead(source);
            var (svg, width, height) = ProfessionalImageStore.ReadSvgViewport(input);
            var render = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".render.png");
            try
            {
                await VectorRenderer.RenderFrameAsync(svg, render, width, height, token);
                png = await File.ReadAllBytesAsync(render, token);
            }
            finally { File.Delete(render); }
        }
        else
        {
            var image = await ProfessionalImageImport.ReadAsync(source, decoder ?? new ImageUtilityProcessor(), token);
            png = image.Encode(image.Frame, forModel: false);
        }
        var reference = new CharacterImage(Guid.NewGuid().ToString("N"), Convert.ToHexStringLower(SHA256.HashData(png)));
        var target = ImagePath(reference);
        if (File.Exists(target)) return reference;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, png, token);
            token.ThrowIfCancellationRequested();
            try { File.Move(temporary, target); }
            catch (IOException) when (File.Exists(target)) { }
        }
        finally { File.Delete(temporary); }
        return reference;
    }

    internal string ImagePath(CharacterImage image)
    {
        if (!ValidImage(image)) throw new InvalidDataException("Characters.InvalidCard");
        var path = Path.Combine(directory, "Images", image.Hash + ".png");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private void Validate(CharacterCard card)
    {
        CheckId(card.Id);
        if (card.Performer is null || card.Performer.Id != card.Id || string.IsNullOrWhiteSpace(card.Performer.Name) ||
            card.Performer.Name.Length > 120 || card.Performer.Name.Any(char.IsControl) ||
            card.Performer.Timbres is null || card.Performer.Delivery is null ||
            card.Main is null || card.Additional is null ||
            card.Additional.Prepend(card.Main).Any(image => !ValidImage(image) || image.Description.Length > 4000 || !File.Exists(ImagePath(image))) ||
            card.Additional.Prepend(card.Main).Select(image => image.Id).Distinct().Count() != card.Additional.Length + 1)
            throw new InvalidDataException("Characters.InvalidCard");
    }

    private static bool ValidImage(CharacterImage? image) => image is { Hash.Length: 64, Description: not null } &&
        Guid.TryParseExact(image.Id, "N", out _) && image.Hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string CheckId(string id) => Guid.TryParseExact(id, "N", out _) ? id : throw new InvalidDataException("Characters.InvalidCard");
}
