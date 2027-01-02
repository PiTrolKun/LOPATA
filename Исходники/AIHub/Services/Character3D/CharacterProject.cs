using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIHub.Services.Character3D;

internal sealed record FormRevision(string Id, string? Parent, string Label, DateTimeOffset Created, JsonElement Scene);
internal sealed record FormBranch(string Id, string Name, string Fork, string Head, string Current);
internal sealed record SceneFile(string Path, string Sha256, string[] Roles);
internal sealed record FrameSnapshot(string Job, string? Parent, int Width, int Height, string[] ReferenceOrder,
    string? EngineSet, string? ModelRevision, string? AppliedPrompt, JsonElement? Blender);
internal sealed record SceneResult(string Branch, string Revision, string Role, string Asset, DateTimeOffset Created)
{
    public FrameSnapshot? Snapshot { get; init; }
    public Dictionary<string,string> Inputs { get; init; } = new();
    public string? Prompt { get; init; }
    public ScenePoseAdvice? PoseAdvice { get; init; }
    public int? Seed { get; init; }
    public int? Samples { get; init; }
    public string? Renderer { get; init; }
}
internal sealed record CharacterProject(string Id, string Name, long Sequence, string Branch, string Main,
    Dictionary<string, FormRevision> Revisions, Dictionary<string, FormBranch> Branches, SceneResult[] Results)
{
    internal const int CurrentSchema = 1;
    [JsonRequired] public int Schema { get; init; } = CurrentSchema;
    [JsonRequired] public string Coordinates { get; init; } = "RH metres +Z up -Y forward";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SceneFile[]? Files { get; init; }
    public OutputProvenance Provenance { get; init; } = new() { Scenario = "character_3d/project", CreatedUtc = DateTimeOffset.UtcNow };
    [JsonIgnore] internal FormBranch Active => Branches[Branch];
    [JsonIgnore] internal FormRevision Tip => Revisions[Active.Current];
    internal static string Key() => Guid.NewGuid().ToString("N");
    internal static string Title(string? text) => text is { Length: > 0 and <= 100 } && !text.Any(char.IsControl) &&
        text.Trim().Length != 0 ? text.Trim() : throw new InvalidDataException("name");
    private static void Check(bool valid)
    {
        if (!valid) throw new InvalidDataException("project");
    }

    internal static CharacterProject Create(string name, string label, JsonElement scene)
    {
        CheckScene(scene);
        var first = new FormRevision(Key(), null, Title(label), DateTimeOffset.UtcNow, scene.Clone());
        var b = new FormBranch(Key(), first.Label, first.Id, first.Id, first.Id);
        return new(Key(), Title(name), 0, b.Id, b.Id, new() { [first.Id] = first }, new() { [b.Id] = b }, []);
    }

    internal IEnumerable<FormRevision> History(FormBranch branch)
    {
        string? at = branch.Head;
        var seen = new HashSet<string>();
        while (at != null)
        {
            Check(seen.Add(at) && Revisions.ContainsKey(at));
            yield return Revisions[at];
            at = Revisions[at].Parent;
        }
    }

    internal CharacterProject Apply(long sequence, string operation, string value, JsonElement? scene = null)
    {
        if (Sequence != sequence) throw new InvalidOperationException("stale");
        Check(sequence is >= 0 and < 9007199254740990);
        var b = Active;
        var next = this with { Sequence = Sequence + 1, Branches = new(Branches) };
        switch (operation)
        {
            case "edit":
                if (!scene.HasValue) throw new InvalidDataException("scene");
                CheckScene(scene.Value);
                var r = new FormRevision(Key(), b.Current, Title(value), DateTimeOffset.UtcNow, scene.Value.Clone());
                if (b.Current != b.Head)
                {
                    // Never truncate an abandoned redo tail, even after a manual jump.
                    b = new(Key(), Title(value), b.Current, b.Current, b.Current);
                    next = next with { Branch = b.Id };
                }
                next = next with { Revisions = new(Revisions) { [r.Id] = r } };
                next.Branches[b.Id] = b with { Head = r.Id, Current = r.Id };
                break;
            case "fork":
                b = new(Key(), Title(value), b.Current, b.Current, b.Current);
                next.Branches.Add(b.Id, b);
                next = next with { Branch = b.Id };
                break;
            case "rename": next.Branches[b.Id] = b with { Name = Title(value) }; break;
            case "title": next = next with { Name = Title(value) }; break;
            case "switch" when Branches.ContainsKey(value): next = next with { Branch = value }; break;
            case "main": next = next with { Main = Branch }; break;
            case "jump" when History(b).Any(x => x.Id == value):
                next.Branches[b.Id] = b with { Current = value }; break;
            default: throw new InvalidDataException("operation");
        }
        Check(next.Revisions.Count <= 5000 && next.Branches.Count <= 300);
        return next;
    }

    internal object Presentation() => new
    {
        Id, Name, Sequence, Branch, Main, revision = Tip.Id, scene = Tip.Scene,
        branches = Branches.Values, history = History(Active).Select(x => new { x.Id, x.Label, x.Created }),
        Results
    };

    internal void Validate()
    {
        Check(Schema == CurrentSchema && Coordinates == "RH metres +Z up -Y forward" && Guid.TryParseExact(Id, "N", out _) &&
            Sequence is >= 0 and < 9007199254740991 && Revisions.Count is > 0 and <= 5000 &&
            Branches.Count is > 0 and <= 300 && Branches.ContainsKey(Branch) && Branches.ContainsKey(Main) && Results.Length <= 5000);
        Check(Revisions.Values.Count(r => r.Parent == null) == 1);
        Title(Name);
        var linked = Results.ToLookup(item => item.Branch);
        var reachable = new HashSet<string>();
        foreach (var (id,b) in Branches)
        {
            Check(b.Id == id && Guid.TryParseExact(id, "N", out _));
            Title(b.Name);
            var trail = History(b).Select(x => x.Id).ToHashSet();
            Check(trail.Contains(b.Current) && trail.Contains(b.Fork) && linked[id].All(item => trail.Contains(item.Revision)));
            reachable.UnionWith(trail);
        }
        foreach (var (id,r) in Revisions)
        {
            Check(id == r.Id && Guid.TryParseExact(id, "N", out _) && reachable.Contains(id));
            Title(r.Label);
            CheckScene(r.Scene);
        }
        var frames = new HashSet<(string Branch, string Revision, string Asset)>();
        var jobs = new HashSet<string>();
        foreach (var item in Results)
        {
            Check(Branches.ContainsKey(item.Branch) && Revisions.ContainsKey(item.Revision) &&
                item.Role is "render" or "drawing" or "hybrid" or "stylized" && SceneArchive.ValidAsset(item.Asset) &&
                item.Asset.EndsWith(".png",StringComparison.Ordinal) && item.Inputs.Count <= (item.Role == "stylized" ? 4 : 3) &&
                item.Inputs.All(x=>x.Key is "portrait" or "angles" or "appearance" or "contour" or "source" or "mask" && SceneArchive.ValidAsset(x.Value) &&
                    (x.Value.EndsWith(".png",StringComparison.Ordinal) || x.Key == "appearance" && Path.GetExtension(x.Value) is ".jpg" or ".webp")) &&
                (item.Prompt?.Length ?? 0) <= 4000 &&
                (item.PoseAdvice == null || item.Role == "stylized" && item.Inputs.ContainsKey("contour") &&
                    item.PoseAdvice.Valid));
            if (item.Snapshot is { } s)
            {
                Check(Guid.TryParseExact(s.Job, "N", out _) && jobs.Add(s.Job) &&
                    (s.Parent == null || frames.Contains((item.Branch, item.Revision, s.Parent))) &&
                    s.Width is > 0 and <= 16384 && s.Height is > 0 and <= 16384 && (long)s.Width * s.Height <= 40_000_000 &&
                    s.ReferenceOrder.Length <= 3 && s.ReferenceOrder.All(item.Inputs.ContainsKey) &&
                    s.ReferenceOrder.Distinct().Count() == s.ReferenceOrder.Length &&
                    (s.AppliedPrompt?.Length ?? 0) <= 8192 && (s.EngineSet?.Length ?? 0) <= 128 &&
                    (s.ModelRevision?.Length ?? 0) <= 256 && (item.Role == "render") == s.Blender.HasValue);
                if (s.Blender is { } proof)
                {
                    Inspect(proof);
                    Check(proof.GetProperty("width").GetInt32() == s.Width && proof.GetProperty("height").GetInt32() == s.Height &&
                        proof.GetProperty("samples").GetInt32() == item.Samples);
                }
            }
            Check(frames.Add((item.Branch, item.Revision, item.Asset)));
        }
    }

    internal static void CheckScene(JsonElement scene)
    {
        Inspect(scene);
        var objects = scene.GetProperty("objects");
        Check(objects.GetArrayLength() is > 0 and <= 64);
        var ids = new HashSet<string>();
        foreach (var obj in objects.EnumerateArray())
        {
            var id = obj.GetProperty("id").GetString()!;
            Check(id.Length is > 0 and < 80 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') && ids.Add(id));
            Check(obj.GetProperty("kind").GetString() is "female" or "male" or "box" or "sphere" or "cat" or "chair" or "shelf" or "glb" or "floor" or "wall" or "table");
            foreach (var k in new[] { "position", "rotation", "scale" }) Vector(obj.GetProperty(k));
            Check(obj.GetProperty("scale").EnumerateArray().All(v => v.GetDouble() > 0));
            if (obj.GetProperty("kind").GetString() == "glb")
                Check(obj.GetProperty("asset").GetString()!.EndsWith(".glb",StringComparison.Ordinal));
            if (obj.GetProperty("kind").GetString() is "female" or "male")
            {
                if (obj.TryGetProperty("naturalPose", out var guard))
                    Check(guard.ValueKind is JsonValueKind.True or JsonValueKind.False);
                Check(obj.GetProperty("clothes").ValueKind == JsonValueKind.Object &&
                    obj.GetProperty("params").ValueKind == JsonValueKind.Object &&
                    obj.GetProperty("sculpt").GetArrayLength() <= 2000 &&
                    obj.GetProperty("pose").GetString() is "stand" or "step" or "sit" or "raised" or "lean" or "hands" or "reach" or "cross" or "stair");
                foreach (var stroke in obj.GetProperty("sculpt").EnumerateArray())
                {
                    Check(stroke.GetProperty("at").GetInt32() >= 0 && stroke.GetProperty("radius").GetDouble() > 0 &&
                        stroke.GetProperty("strength").ValueKind == JsonValueKind.Number &&
                        stroke.GetProperty("mode").GetString() is "press" or "inflate" or "pull" or "smooth" or "mask" or "erase");
                    Vector(stroke.GetProperty("delta"));
                    if (stroke.TryGetProperty("partRegion", out var part))
                        Check(part.GetString() is "build" or "height" or "hand" or "arm" or "nose" or "mouth" or "chin" or "eyes" or "brows" or "cheeks" or "ears"
                            or "head" or "shoulder" or "chest" or "tummy" or "waist" or "hip" or "thigh" or "shin" &&
                            stroke.GetProperty("partSide").GetString() is "left" or "right" or "both");
                }
            }
            if (obj.TryGetProperty("params", out var pars))
                foreach (var p in pars.EnumerateObject()) Check(Math.Abs(p.Value.GetDouble()) <= 10000);
        }
        var camera = scene.GetProperty("camera");
        Vector(camera.GetProperty("position"));
        Vector(camera.GetProperty("target"));
        Check(camera.GetProperty("orthoHeight").GetDouble() is > 0 and <= 10000);
        Check(camera.GetProperty("projection").GetString() is "perspective" or "orthographic");
        Check(scene.GetProperty("lights").GetArrayLength() <= 16);
        foreach (var light in scene.GetProperty("lights").EnumerateArray())
        {
            Vector(light.GetProperty("position"));
            Vector(light.GetProperty("target"));
        }
        if (scene.TryGetProperty("refs", out var refs)) Character3DTransfer.ValidateReferences(refs);
    }

    private static void Vector(JsonElement v) =>
        Check(v.GetArrayLength() == 3 && v.EnumerateArray().All(x => Math.Abs(x.GetDouble()) <= 10000));

    private static void Inspect(JsonElement x)
    {
        if (x.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>();
            foreach (var p in x.EnumerateObject())
            {
                Check(p.Name.Length <= 96 && p.Name is not ("__proto__" or "constructor" or "prototype") && keys.Add(p.Name));
                if (p.Name == "asset") Check(SceneArchive.ValidAsset(p.Value.GetString()!));
                Inspect(p.Value);
            }
        }
        if (x.ValueKind == JsonValueKind.Array)
            foreach (var value in x.EnumerateArray()) Inspect(value);
        if (x.ValueKind == JsonValueKind.Number) Check(Math.Abs(x.GetDouble()) < 1e12);
        if (x.ValueKind == JsonValueKind.String) Check(x.GetString()!.Length <= 8192);
    }
}
