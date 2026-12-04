using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services;

public static class LiteraryStorageMigration
{
    public static async Task MigrateAsync(string directory, IProgress<LiteraryPreparationProgress> progress, CancellationToken ct)
    {
        var layout = new LiteraryProjectLayout(directory);
        var retirement = Path.Combine(layout.Root, ".legacy-rag-retirement");
        SafeUpdatePath.RejectLinks(retirement);
        if (layout.Migrated && !File.Exists(retirement)) { layout.Initialize(); return; }
        var lockPath = Path.Combine(layout.Root, ".storage-migration.lock");
        SafeUpdatePath.RejectLinks(lockPath);
        using var migrationLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (!layout.Migrated)
        {
            await LiteraryMigrationSnapshot.VerifyOrCreateAsync(layout, ct);
            layout.Initialize();
            if (ReadSourceManifest(layout) is { } manifest)
            {
                var runtime = layout.CreateRuntime();
                try
                {
                    layout.EnsurePresent();
                    var count = await LiteraryRagImport.ReplaceAsync(runtime, manifest.Id,
                        Path.Combine(layout.Rag, "Source", "vectors.jsonl"), progress, ct);
                    if (count != manifest.Points) throw new InvalidDataException("Migrated point count mismatch.");
                }
                finally { await runtime.StopAsync(); }
                LiteraryChapterFiles.Write(retirement, manifest.Id);
            }
            ct.ThrowIfCancellationRequested();
            layout.CommitLayout();
        }
        if (File.Exists(retirement)) await RetireOldIndexAsync(layout, retirement, ct);
        progress.Report(new("Ready", 100, ""));
    }

    private static LiterarySourceIndex.Manifest? ReadSourceManifest(LiteraryProjectLayout layout)
    {
        var manifestPath = Path.Combine(layout.Rag, "Source", "manifest.json");
        SafeUpdatePath.RejectLinks(manifestPath);
        if (!File.Exists(manifestPath)) return null;
        var manifest = JsonSerializer.Deserialize<LiterarySourceIndex.Manifest>(File.ReadAllText(manifestPath))
            ?? throw new InvalidDataException("Invalid source manifest.");
        if (manifest.Dimension != 1024 || manifest.ModelRevision != GigaEmbeddingInstallation.Revision || manifest.Kind != "reference")
            throw new InvalidDataException("Unsupported source index.");
        return manifest;
    }

    private static async Task RetireOldIndexAsync(LiteraryProjectLayout layout, string receipt, CancellationToken ct)
    {
        try
        {
            var manifest = ReadSourceManifest(layout);
            if (manifest is null || manifest.Id != LiteraryChapterFiles.Read(receipt))
                throw new InvalidDataException("The current literary index does not match the migration receipt.");
            var runtime = layout.CreateRuntime();
            try
            {
                await runtime.StartAsync(ct);
                if (await runtime.LiteraryPointCountAsync(manifest.Id, ct) != manifest.Points)
                    throw new InvalidDataException("Migrated point count mismatch.");
            }
            finally { await runtime.StopAsync(); }
            layout.EnsurePresent();
            try { await QdrantRuntime.Shared.DeleteLiteraryIndexAsync(manifest.Id, ct); }
            finally { await QdrantRuntime.Shared.StopAsync(); }
            File.Delete(receipt);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The new layout is committed. A failed cleanup stays queued for a later attempt.
            OwnedProcessRegistry.Log("literary_legacy_index_retirement_failed", "Literary", detail: error.GetType().Name);
        }
    }
}
