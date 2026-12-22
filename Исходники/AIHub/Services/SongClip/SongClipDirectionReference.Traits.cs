using System.Collections.ObjectModel;
using System.IO;

namespace AIHub.Services.SongClip;

// Only explicit exceptions to the overall fidelity are saved. Sorted, immutable values
// keep attempt hashes and equality stable across property ordering and JSON round trips.
internal sealed class SongClipDirectionTraits : IEquatable<SongClipDirectionTraits>
{
    public IReadOnlyDictionary<string, string> Values { get; }

    public SongClipDirectionTraits(IReadOnlyDictionary<string, string> values)
    {
        if (values is null || values.Count == 0) throw new InvalidDataException(SongClipReferences.Invalid);
        var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            if (!Names.ContainsKey(name) || !Levels.Contains(value) || value == "inherit")
                throw new InvalidDataException(SongClipReferences.Invalid);
            sorted.Add(name, value);
        }
        Values = new ReadOnlyDictionary<string, string>(sorted);
    }

    internal static SongClipDirectionTraits? From(IReadOnlyDictionary<string, string>? values)
        => values is { Count: > 0 } ? new(values) : null;

    public bool Equals(SongClipDirectionTraits? other) => other is not null && Values.SequenceEqual(other.Values);
    public override bool Equals(object? obj) => obj is SongClipDirectionTraits other && Equals(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var item in Values) hash.Add(item);
        return hash.ToHashCode();
    }

    internal static readonly string[] Levels = ["inherit", .. SongClipDirectionReference.Fidelities, "free", "ignore"];
    internal static readonly string[] GroupParts = ["all", "left", "center", "right", "foreground", "background"];
    internal static readonly Dictionary<string, string> Names = new()
    {
        ["face"] = "face", ["gender"] = "gender", ["age"] = "age", ["build"] = "build",
        ["hair"] = "hair", ["clothing"] = "outfit", ["makeup"] = "makeup", ["pose"] = "pose",
        ["background"] = "background", ["style"] = "style", ["shape"] = "shape", ["parts"] = "parts",
        ["material"] = "material", ["color"] = "color", ["state"] = "state", ["landmarks"] = "landmarks",
        ["layout"] = "layout", ["light"] = "lighting", ["time"] = "time of day",
        ["angle"] = "angle", ["texture"] = "texture", ["accessories"] = "accessories"
    };

    internal static string[] For(string category) => category switch
    {
        "object" => ["shape", "parts", "material", "color", "state", "background", "style"],
        "world" => ["landmarks", "layout", "light", "time", "style"],
        "style" => ["color", "light", "texture", "style"],
        "staging" => ["pose", "layout", "angle", "background"],
        "appearance" => ["hair", "clothing", "makeup", "accessories", "color", "material"],
        _ => ["face", "gender", "age", "build", "hair", "clothing", "makeup", "accessories", "pose", "background", "style"]
    };

    internal string H3() => string.Join(" ", Values.GroupBy(p => p.Value).Select(group =>
    {
        var verb = group.Key switch {
            "strict" => "Match exactly", "recognizable" => "Keep recognizable", "basis" => "Adapt",
            "example" => "Use as inspiration", "free" => "May change", _ => "Do not borrow"
        };
        return $"{verb}: {string.Join(", ", group.Select(p => Names[p.Key]))}.";
    }));
}
