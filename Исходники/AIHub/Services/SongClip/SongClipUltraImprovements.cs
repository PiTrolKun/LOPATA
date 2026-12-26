using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal static class SongClipUltraImprovements
{
    internal const string Worker = "song_clip_ultra3.py";
    internal const string RevisionPin = "lopata-ultra-improvements";
    internal const string WasId = "song-clip-ultra-was";
    internal const string RestoreId = "song-clip-ultra-v1";
    internal static int RevisionFor(string? profile) => profile is "SS12" or "RG91" or "RV91" ? 1 : 0;
    internal static bool IsUltra(string? worker) => worker is Worker or SongClipUltra.Worker;

    internal static IEnumerable<(string File, string Resource)> Scripts(SongClipAttempt attempt)
    {
        if (attempt.UltraImprovementRevision == 0) yield break;
        foreach (var suffix in new[] { "", "_grid", "_forecast" })
            yield return Script(suffix);
        if (attempt.Settings.Deno?.UltraProfile == "RV91")
            foreach (var suffix in new[] { "_mask", "_post", "_restore", "_stream", "_faces" })
                yield return Script(suffix);

        static (string, string) Script(string suffix)
        {
            var name = $"song_clip_ultra3{suffix}.py";
            return (name, "AIHub.SongClip." + name);
        }
    }

    private sealed record Pin(string File, string Url, long Bytes, string Hash, string Key);
    private static readonly Pin[] Files = ReadManifest();
    private static Pin[] ReadManifest()
    {
        using var stream = typeof(SongClipUltraImprovements).Assembly.GetManifestResourceStream("AIHub.SongClip.Ultra3Files")
            ?? throw new InvalidDataException("SongClip.DownloadRequired");
        return JsonSerializer.Deserialize<Pin[]>(stream) ?? throw new InvalidDataException("SongClip.DownloadRequired");
    }

    internal static ManagedModelArtifactCard Was(string root) => Card(root, WasId, "H3 Singularity V3 · r16",
        "WAS", "WAS/Minimax-h3_Singularity_v3_lora", "ecc94c1e266895c801c6ac4e3c5facd349afd8fc",
        "MiniMax H3 Community License");
    internal static ManagedModelArtifactCard Restore(string root) => Card(root, RestoreId, "VOVR V1 · DINOv2 · MediaPipe · YuNet",
        "PolyU-VCLab / Meta / Google / OpenCV", "VCLab-PolyU/VOVR", "525d81109ca516d555732b3c3ba673502e7e50b8",
        "VOVR (MIT) / third-party component terms");

    private static ManagedModelArtifactCard Card(string root, string id, string name, string author,
        string repository, string revision, string license)
    {
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("VideoEditor.StorageRequired");
        return ModelStorageAddresses.Current.Resolve(new ManagedModelArtifactCard
        {
            ModelArtifactId = id, Family = "MiniMax H3", DisplayName = name,
            Role = ManagedModelRoles.Tool, Provider = author, RepositoryId = repository,
            Revision = revision, License = license, SourcePage = $"https://huggingface.co/{repository}/tree/{revision}",
            IsManaged = true, IsPinned = true, Origin = ManagedModelOrigins.PredefinedScenario,
            ModelsRoot = root, InstallDirectory = Path.Combine(root, "Video", "SongClip", id, revision),
            Files = Files.Where(file => (id == WasId) == (file.Key == "was")).Select(file =>
                new ManagedModelArtifactFile { RelativePath = file.File, SourceUrl = file.Url,
                    SizeBytes = file.Bytes, Sha256 = file.Hash }).ToList(),
            Consumers = [new() { Id = "song_clip", DisplayName = SongClipUltra.Title, Kind = "scenario" }]
        });
    }

    internal static string Role(string id, string profile) => id switch
    {
        WasId => $"ULTRA LOPATA {profile} first pass",
        RestoreId => $"ULTRA LOPATA {profile} scene restoration",
        _ => $"ULTRA LOPATA {profile} final pass"
    };

    internal static void Bind(JsonObject request, SongClipAttempt attempt, string profile)
    {
        if (attempt.UltraImprovementRevision == 0 || profile == "SS12") return;
        request["ultraWas"] = SongClipVariantCatalog.Files([Was(attempt.ModelsRoot)]).Single().Path;
        if (profile != "RV91") return;
        var paths = new JsonObject();
        foreach (var file in SongClipVariantCatalog.Files([Restore(attempt.ModelsRoot)]))
        {
            var pin = Files.Single(p => p.File == file.File.RelativePath);
            paths[pin.Key] = new JsonObject { ["path"] = file.Path, ["sha256"] = pin.Hash };
        }
        request["ultraRestore"] = paths;
    }
}
