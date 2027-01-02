namespace AIHub.Models;

public sealed record ImageGenerationManifest(int Schema, string BackendCommit,
    ImageGenerationArtifact[] Artifacts, ImageGenerationModel[] Models);
public sealed record ImageGenerationArtifact(string Id, string Name, string Repository,
    string Revision, string License, ManagedModelArtifactFile[] Files);
public sealed record ImageGenerationModel(string Id, string Name, string[] Components,
    int Steps, double Cfg, string Sampler, int ClipSkip, int DefaultWidth, int DefaultHeight, int MaximumSide)
{
    public string? Family { get; init; }
    public string? Variant { get; init; }
    public string? Sigmas { get; init; }
    public double? AdapterStrength { get; init; }
    public bool RequiresGpu { get; init; }
    public string? RequiredEngineSet { get; init; }
}
public enum ImageGenerationFileFormat { Png, Jpeg, WebP }

public sealed record ImageGenerationRequest(string Id, string ModelId, string Prompt,
    int Width, int Height, long[] Seeds, string ModelsRoot, string SessionDirectory)
{
    // Optional metadata keeps earlier checkpoints readable. Old sessions are not exported retroactively.
    public string OutputFolder { get; init; } = "";
    public ImageGenerationFileFormat OutputFormat { get; init; }
    public DateTimeOffset? SubmittedAt { get; init; }
    public int FirstGenerationNumber { get; init; } = 1;
    // Null for pre-metadata sessions: their existing PNG files remain untouched.
    public ImageGenerationMetadataOptions? Metadata { get; init; }
    // Zero preserves legacy delivery; the preset is fixed at submission time.
    public int OutputLongestSide { get; init; }
    // Captured when submitted. A resumed native job cannot silently change executors.
    public string? EngineSetId { get; init; }
    public AIHub.Services.ImageLora.ImageLoraUse[] Loras { get; init; } = [];
    public string[] ReferenceImages { get; init; } = [];
    // Only the 3D caller can opt in. Resuming a 3D job rebuilds this request from its owned inputs.
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool PoseReferences { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImageGenerationInitialization? Initialization { get; init; }
    public string? OutputName { get; init; }
}
public sealed record ImageGenerationInitialization(string ImagePath, double Strength);
public sealed record ImageGenerationRuntimeReceipt(string? EngineSetId, string RuntimeVersion,
    string BackendCommit, string Backend, string ComponentId)
{
    public string? Placement { get; init; }
    public string? Schedule { get; init; }
    public string? ArtistRevision { get; init; }
    public ImageLoraApplied[] Loras { get; init; } = [];
}
public sealed record ImageLoraApplied(string Id, string Repository, string Revision, string Sha256, double Strength, string Trigger);
public sealed record ImageGenerationMetadataOptions(string Author, string Scenario = "image-generation/simple")
{
    public AIHub.Services.OutputModelUse[] AdditionalModels { get; init; } = [];
    public string? ArtistRevision { get; init; }
}
public sealed record ImageGenerationResult(int Index, string FileName, long Seed, bool Reviewed = false)
{
    public string? ExportPath { get; init; }
    public bool Exported { get; init; }
    public string? ExportError { get; init; }
    public string? ProcessingError { get; init; }
    public ImageGenerationRuntimeReceipt? Runtime { get; init; }
}
public sealed record ImageGenerationTurn(ImageGenerationRequest Request, ImageGenerationResult[] Results);
public sealed record ImageGenerationSession(string Id, ImageGenerationTurn[] Turns);
