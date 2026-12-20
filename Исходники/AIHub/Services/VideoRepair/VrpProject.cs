using System.Text.Json;

namespace AIHub.Services.VideoRepair;

// Asset identifiers are SHA-256 digests, never paths. Frame ranges are [start, end).
public sealed class VrpProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    public bool ExternalAgentProject { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string SourceId { get; set; } = "";
    public string SourceName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int FrameCount { get; set; }
    public double Fps { get; set; }
    // Set on import. The frame time map is immutable for the life of this source.
    public double[] Times { get; set; } = [];
    public string SelectedLayerId { get; set; } = "";
    public List<VrpLayer> Layers { get; set; } = [];
    public VrpJob? Job { get; set; }

    internal byte[] Snapshot()
    {
        var document = (VrpProject)MemberwiseClone();
        document.Times = []; // Stored separately. No copy of the full time map per stroke.
        return JsonSerializer.SerializeToUtf8Bytes(document);
    }
}

public sealed class VrpLayer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string AcceptedId { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public VrpEdit Edit { get; set; } = new();
    public List<VrpVariant> Variants { get; set; } = [];
}

public sealed class VrpEdit
{
    public int StartFrame { get; set; }
    public int EndFrame { get; set; } = 1;
    public int Seed { get; set; }
    public string Prompt { get; set; } = "";
    public string SampleId { get; set; } = "";
    public string Method { get; set; } = "model";
    public bool Lite { get; set; }
    public bool ControlNet { get; set; }
    public bool Expression { get; set; }
    public List<VrpAnchor> Anchors { get; set; } = [];

    public VrpEdit Clone() => JsonSerializer.Deserialize<VrpEdit>(JsonSerializer.SerializeToUtf8Bytes(this))!;
}

public sealed class VrpAnchor
{
    public int Frame { get; set; }
    public bool Invisible { get; set; }
    public List<VrpStroke> Strokes { get; set; } = [];
}

public sealed class VrpStroke
{
    public string Tool { get; set; } = "brush";
    public bool Subtract { get; set; }
    public bool Protect { get; set; }
    public double Radius { get; set; } = 0.02; // Fraction of the shorter side.
    public List<VrpPoint> Points { get; set; } = [];
}

public readonly record struct VrpPoint(double X, double Y);

public sealed class VrpVariant
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string VideoId { get; set; } = "";
    public string MaskId { get; set; } = "";
    public string Model { get; set; } = "";
    public string Revision { get; set; } = "";
    public string[] ModelIds { get; set; } = [];
    public string[] ModelRevisions { get; set; } = [];
    public string[] ModelRoles { get; set; } = [];
    public VrpEdit Edit { get; set; } = new();
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public bool Rejected { get; set; }
}

public sealed class VrpJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string LayerId { get; set; } = "";
    public string[] IncludedIds { get; set; } = [];
    public string InputId { get; set; } = "";
    public string TrackId { get; set; } = "";
    public int ContextStart { get; set; }
    public int ContextEnd { get; set; }
    public string RawId { get; set; } = "";
    public string ResultId { get; set; } = "";
    public string MaskId { get; set; } = "";
    public string Stage { get; set; } = "";
    public string[] ModelIds { get; set; } = [];
    public string[] ModelRevisions { get; set; } = [];
    public string[] ModelRoles { get; set; } = [];
    public bool Paused { get; set; }
    public VrpEdit Edit { get; set; } = new();
}
