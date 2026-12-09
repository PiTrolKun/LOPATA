using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Services.LiteraryImport;

namespace AIHub.Services;

public sealed record LiteraryWorkManifest(string PartId, string Revision, string Collection, int Points, string ModelRevision);

public sealed class LiteraryWorkIndex(LiteraryProjectLayout layout, ILiterarySourceEmbedding? embedding = null)
{
    public static string Revision(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    public static string Folder(LiteraryProjectLayout layout, string id) => Path.Combine(layout.Rag, "Work", Guid.Parse(id).ToString("N"));
    internal static string ArtifactFolder(LiteraryProjectLayout layout, string id, string revision, string eligibility) =>
        Path.Combine(Folder(layout, id), revision + (eligibility.Length > 0 ? "-" + ImportSession.Hash(eligibility)[..12] : ""));
    public static LiteraryWorkManifest? Current(LiteraryProjectLayout layout, LiterarySource source, string text)
    {
        var path = Path.Combine(Folder(layout, source.Id), "manifest.json");
        if (!File.Exists(path)) return null;
        var value = JsonSerializer.Deserialize<LiteraryWorkManifest>(LiteraryChapterFiles.Read(path));
        return value is not null && value.PartId == source.Id && value.Revision == Revision(text)
            && value.ModelRevision == GigaEmbeddingInstallation.Revision + ImportEligibility.Fingerprint(layout.Root, source.Id) ? value : null;
    }
    public async Task PrepareAsync(IProgress<LiteraryPreparationProgress> progress, CancellationToken ct)
    {
        layout.EnsurePresent();
        var store = new LiteraryChapterStore(layout.Root); store.Open();
        var snapshot = LiteraryEditorSnapshot.Capture(layout.ProjectId, layout.Root, store.Index, store.Load(), false);
        var runtime = layout.CreateRuntime();
        try
        {
            foreach (var source in snapshot.Sources.Where(s => s.Id != snapshot.ActiveId))
            {
                ct.ThrowIfCancellationRequested(); layout.EnsurePresent();
                var path = Path.Combine(layout.Root, "chapters", source.FileName);
                var text = LiteraryChapterFiles.Read(path);
                if (string.IsNullOrWhiteSpace(text) || Current(layout, source, text) is not null) continue;
                var revision = Revision(text);
                var eligibility = ImportEligibility.Fingerprint(layout.Root, source.Id);
                var allowed = ImportEligibility.AllowedSpans(layout.Root, source.Id, text);
                if (allowed.Count == 0) continue;
                var folder = layout.EnsureFolder(Path.Combine("Rag", "Work", source.Id));
                var staging = ArtifactFolder(layout, source.Id, revision, eligibility); Directory.CreateDirectory(staging);
                var input = Path.Combine(staging, "text.json"); var output = Path.Combine(staging, "vectors.jsonl");
                LiteraryChapterFiles.Write(input, JsonSerializer.Serialize(allowed.Select(segment => new { source = source.Id, section = source.Number,
                    text = segment.Text, offset = text[..segment.Start].EnumerateRunes().Count(), kind = "project" })));
                LiteraryChapterFiles.Write(Path.Combine(folder, "pending.json"), JsonSerializer.Serialize(new { revision, partId = source.Id }));
                await (embedding ?? new GigaSourceEmbedding(projectRoot: layout.Root)).EmbedAsync(input, output, progress, ct);
                if (embedding is null or GigaSourceEmbedding) LiteraryModelHistory.Record(layout.Root, LiteraryModelHistory.Embeddings);
                layout.EnsurePresent();
                if (Revision(LiteraryChapterFiles.Read(path)) != revision || ImportEligibility.Fingerprint(layout.Root, source.Id) != eligibility) throw new IOException("The fixed text changed during indexing.");
                var collection = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Id + revision + eligibility)))[..32].ToLowerInvariant();
                var points = await LiteraryRagImport.ReplaceAsync(runtime, collection, output, progress, ct);
                // A manifest is the commit point. Old versions remain unavailable unless their hash matches.
                var manifestPath = Path.Combine(folder, "manifest.json");
                var old = File.Exists(manifestPath) ? JsonSerializer.Deserialize<LiteraryWorkManifest>(LiteraryChapterFiles.Read(manifestPath)) : null;
                layout.EnsurePresent();
                LiteraryChapterFiles.Write(manifestPath, JsonSerializer.Serialize(new LiteraryWorkManifest(source.Id, revision, collection, points, GigaEmbeddingInstallation.Revision + eligibility)));
                File.Delete(Path.Combine(folder, "pending.json"));
                if (old is not null && old.Collection != collection) await runtime.DeleteLiteraryIndexAsync(old.Collection, ct);
            }
        }
        finally { await runtime.StopAsync(); }
        progress.Report(new("Ready", 100, ""));
    }
}
