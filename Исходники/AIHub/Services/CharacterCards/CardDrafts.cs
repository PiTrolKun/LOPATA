using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lopata.Updates;

namespace AIHub.Services.CharacterCards;

internal sealed record CardDraft(string Id, string Name, int Age, bool Beige, DateTimeOffset Created,
    bool ExternalAgentProject, CardGender Gender = CardGender.Female);

// Drafts are local form values. An actual project starts only after the user creates its first card.
internal static class CardDrafts
{
    private const string Scenario = "character-cards/draft";
    private sealed record Entry(int Schema, CardDraft Draft, OutputProvenance Provenance);
    private static readonly JsonSerializerOptions Json = new()
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static string LocalFolder => Path.Combine(AppDataPaths.BaseDirectory, "CharacterCardLibrary", "Drafts");

    private static bool ValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 200 && name.Trim() == name
        && !name.Any(c => char.IsControl(c) || c is '/' or '\\');

    // The optional local directory comes from the host (isolated test store), never the agent's data.
    internal static CardDraft Create(string name, int age, bool beige, string? localDirectory = null, CardGender gender = CardGender.Female)
    {
        if (!ValidName(name)) throw new InvalidDataException("title must be the full character name without paths or surrounding spaces.");
        if (age is < 1 or > 999) throw new InvalidDataException("age must be from 1 to 999.");
        if (gender is not (CardGender.Male or CardGender.Female)) throw new InvalidDataException("Invalid gender.");
        var draft = new CardDraft(Guid.NewGuid().ToString("N"), name, age, age < 18 || beige, DateTimeOffset.UtcNow, true, gender);
        var receipt = new OutputProvenance { Scenario = Scenario, CreatedUtc = draft.Created };
        var directory = localDirectory ?? LocalFolder;
        SafeUpdatePath.RejectLinks(directory);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, draft.Id + ".json");
        var temp = path + ".tmp";
        SafeUpdatePath.RejectLinks(path);
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                JsonSerializer.Serialize(stream, new Entry(1, draft, receipt), Json);
                stream.Flush(true);
            }
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        return draft;
    }

    internal static IReadOnlyList<CardDraft> List() => List(LocalFolder);

    internal static IReadOnlyList<CardDraft> List(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        SafeUpdatePath.RejectLinks(directory);
        var drafts = new List<CardDraft>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try
            {
                SafeUpdatePath.RejectLinks(path);
                using var file = File.OpenRead(path);
                if (file.Length is < 1 or > 8192) continue;
                var entry = JsonSerializer.Deserialize<Entry>(file, Json);
                if (entry is not { Schema: 1, Draft: { ExternalAgentProject: true, Age: >= 1 and <= 999 } item,
                    Provenance: { Program: "LOPATA", Scenario: Scenario } receipt }) continue;
                if (item.Id == id && item.Gender is CardGender.Female or CardGender.Male && ValidName(item.Name) && (item.Age >= 18 || item.Beige)
                    && item.Created != default && receipt.CreatedUtc == item.Created)
                    drafts.Add(item);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                // A damaged draft must not hide other entries in the library.
            }
        }
        return drafts.OrderByDescending(item => item.Created).ToArray();
    }
}
