using System.Windows.Media.Imaging;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageRegion(int X, int Y, int Width, int Height, string? MaskSha256 = null)
{
    internal bool Fits(int width, int height) =>
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
        (long)X + Width <= width && (long)Y + Height <= height;

    internal ProfessionalImageRegion Translate(int x, int y) =>
        this with { X = checked(X + x), Y = checked(Y + y) };

    // This intersection only narrows the bounding rectangle. The store resolves the exact mask.
    internal ProfessionalImageRegion? Intersect(ProfessionalImageRegion other)
    {
        var left = Math.Max(X, other.X);
        var top = Math.Max(Y, other.Y);
        var right = Math.Min((long)X + Width, (long)other.X + other.Width);
        var bottom = Math.Min((long)Y + Height, (long)other.Y + other.Height);
        return right > left && bottom > top ? new(left, top, (int)(right - left), (int)(bottom - top)) : null;
    }
}

internal sealed record ProfessionalImageProvenance(string Operation, string ModelId, string Provider, string Prompt)
{
    public long? Seed { get; init; }
    public string? EngineSet { get; init; }
    public string? EngineRevision { get; init; }
    public string? ModelRevision { get; init; }
    public IReadOnlyList<string> References { get; init; } = [];
    public IReadOnlyDictionary<string, string> Parameters { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
    public IReadOnlyDictionary<string, string> Components { get; init; } =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>());
}

internal sealed record ProfessionalImageAsset(string Sha256, int Width, int Height);

internal sealed record ProfessionalImageVersion(
    string Id, string? ParentId, string Name, DateTimeOffset CreatedAt, ProfessionalImageAsset Asset,
    string? CandidateId = null, ProfessionalImageRegion? AppliedRegion = null, bool PreferCandidate = false,
    ProfessionalImageProvenance? Provenance = null, int ChangedPixels = 0, int ProtectedPixels = 0, int OverlapPixels = 0)
{
    public int Width => Asset.Width;
    public int Height => Asset.Height;
    public int OriginX { get; init; }
    public int OriginY { get; init; }
    public string? PreviousBasisId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AIHub.Services.CharacterCards.CardShapeOrigin? ShapeOrigin { get; init; }
    internal string? UndoTargetId => ParentId ?? PreviousBasisId;
    internal ProfessionalImageCanvas Canvas => new(OriginX, OriginY, Width, Height);
    public IReadOnlyList<ProfessionalImageRegion> ProtectedRegions { get; init; } = [];
    public IReadOnlyList<ProfessionalImageLayer>? Layers { get; init; }
}

internal sealed record ProfessionalImageCandidate(
    string Id, string? SourceVersionId, string Name, DateTimeOffset CreatedAt, ProfessionalImageAsset Asset,
    ProfessionalImageRegion? AllowedRegion, ProfessionalImageProvenance Provenance)
{
    public int Width => Asset.Width;
    public int Height => Asset.Height;
    public ProfessionalImageExpansion? Expansion { get; init; }
    public bool TransparentLayer { get; init; }
}

internal sealed record ProfessionalImagePin(string Id, string VersionId, ProfessionalImageRegion Region, string Label);

internal sealed record ProfessionalImageReference(
    string Id, string Name, string Role, ProfessionalImageAsset Asset, ProfessionalImageRegion? TargetRegion,
    ProfessionalImageObjectOrigin? ObjectOrigin = null);

internal sealed record ProfessionalImageAppearance(string VersionId, ProfessionalImageRegion Region, string Description);

internal sealed record ProfessionalImageAcceptancePreview(BitmapSource Bitmap, int ChangedPixels, int ProtectedPixels, int OverlapPixels);

internal sealed record ProfessionalImageDocument(
    int Schema, long Revision, string Id, string Name, string ModelId, DateTimeOffset CreatedAt, DateTimeOffset ModifiedAt,
    string? CurrentVersionId, IReadOnlyList<ProfessionalImageVersion> Versions, IReadOnlyList<ProfessionalImageCandidate> Candidates,
    IReadOnlyList<ProfessionalImagePin> Pins, IReadOnlyList<ProfessionalImageReference> References,
    Dictionary<string, string> Overrides, ProfessionalImageAppearance? Appearance);

internal sealed class ProfessionalImageProject
{
    internal ProfessionalImageProject(string folder, ProfessionalImageDocument document)
    {
        RootFolder = folder;
        Document = document;
    }

    internal object Gate { get; } = new();
    internal ProfessionalImageDocument Document { get; set; }
    public string RootFolder { get; }
    public string Folder => RootFolder;
    public string Id => Document.Id;
    public DateTimeOffset CreatedAt => Document.CreatedAt;
    public DateTimeOffset ModifiedAt => Document.ModifiedAt;
    public string Name
    {
        get => Document.Name;
        set => Document = Document with { Name = value };
    }
    public string ModelId
    {
        get => Document.ModelId;
        set => Document = Document with { ModelId = value };
    }

    public string? CurrentVersionId => Document.CurrentVersionId;
    public ProfessionalImageVersion? CurrentVersion => Versions.FirstOrDefault(item => item.Id == CurrentVersionId);
    public IReadOnlyList<ProfessionalImageVersion> Versions => Document.Versions;
    public IReadOnlyList<ProfessionalImageCandidate> Candidates => Document.Candidates;
    public IReadOnlyList<ProfessionalImagePin> Pins => Document.Pins;
    public IReadOnlyList<ProfessionalImageReference> References => Document.References;
    public Dictionary<string, string> Overrides => Document.Overrides;

    public ProfessionalImageAppearance? Appearance
    {
        get => Document.Appearance;
        set => Document = Document with { Appearance = value };
    }
}
