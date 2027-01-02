namespace AIHub.Services.CharacterCards;

// Old archives have no gender. Keep their prompts neutral until the user chooses one.
internal enum CardGender { Unspecified, Female, Male }

internal sealed record CardLook(string Id, string Title, DateTimeOffset Created);

// 3D only supplies the immutable first sheet. No external files are required to reopen the archive.
internal sealed record CardShapeOrigin(string ProjectId, string VersionId, string ImageSha256)
{
    internal bool IsValid => Guid.TryParseExact(ProjectId, "N", out _) && Guid.TryParseExact(VersionId, "N", out _)
        && ImageSha256 is { Length: 64 } && ImageSha256.All(char.IsAsciiHexDigit);
}

internal sealed record CardMessage(string Id, string Kind, string Text, string? LookId = null, string? Prompt = null)
{
    public DateTimeOffset Created { get; init; } = DateTimeOffset.Now;
}

internal sealed class CardProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public int Age { get; set; }
    public CardGender Gender { get; set; }
    public bool Beige { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CardShapeOrigin? ShapeOrigin { get; set; }
    public List<CardLook> Looks { get; set; } = [];
    public string SelectedId { get; set; } = "";
    public List<CardMessage> Messages { get; set; } = [];
    public string? Summary { get; set; }
    public HashSet<string> Hidden { get; set; } = [];
    public string Draft { get; set; } = "";
    public string? SampleName { get; set; }
    public StudioContextMeter? AdvisorMeter { get; set; }
    public long Revision { get; set; }

    internal bool HasLook(string id) => Looks.Any(look => look.Id == id);
}
