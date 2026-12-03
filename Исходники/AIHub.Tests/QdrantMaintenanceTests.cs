using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class QdrantMaintenanceTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task SwitchKeepsLegacyStorageAndRestoresNewerProjectIndexFromSavedVectors()
    {
        var fixture = Environment.GetEnvironmentVariable("LOPATA_QDRANT_MAINTENANCE_FIXTURE");
        var stand = Environment.GetEnvironmentVariable("LOPATA_UPDATE_STAND_ROOT");
        if (fixture is null || stand is null)
        {
            Assert.Inconclusive("The two verified local Qdrant binaries and an isolated profile are required.");
            return;
        }
        Assert.AreEqual(Path.GetFullPath(stand), AppDataPaths.BaseDirectory);
        var root = Path.Combine(stand, "Поиск", Guid.NewGuid().ToString("N"));
        var previous = new QdrantOptions {
            PinnedPackage = QdrantPackage.Previous, DataDirectory = root,
            InstallDirectory = Path.Combine(fixture, "qdrant-1.19.1")
        };
        var next = previous with {
            PinnedPackage = QdrantPackage.Maintenance,
            InstallDirectory = Path.Combine(fixture, "qdrant-1.20.3")
        };
        var oldRuntime = new QdrantRuntime(previous);
        var newRuntime = new QdrantRuntime(next);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = timeout.Token;
        var priorConsent = ComponentLicenseGate.ConfirmAsync;
        ComponentLicenseGate.ConfirmAsync = (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        try
        {
            var oldId = Guid.NewGuid().ToString("N");
            var newId = Guid.NewGuid().ToString("N");
            var vector = new float[1024];
            vector[0] = 1;
            var original = JsonSerializer.SerializeToElement(new { id = 1, vector, payload = new { kind = "reference", text = "Старая запись" } });
            var added = JsonSerializer.SerializeToElement(new { id = 1, vector, payload = new { kind = "reference", text = "Новая запись" } });
            await oldRuntime.CreateLiteraryIndexAsync(oldId, token);
            await oldRuntime.WriteLiteraryPointsAsync(oldId, [original], token);
            await oldRuntime.StopAsync();
            var snapshot = Inventory(Path.Combine(root, "storage"));
            Assert.IsNotEmpty(snapshot);

            using (var aborted = new CancellationTokenSource())
            {
                aborted.Cancel();
                await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => QdrantStorageUpgrade.PrepareAsync(next, aborted.Token));
            }
            Assert.IsFalse(Directory.Exists(next.RuntimeDirectory));
            var copied = await newRuntime.SearchLiteraryAsync(oldId, vector, token);
            Assert.AreEqual("Старая запись", copied.Single().GetProperty("payload").GetProperty("text").GetString());
            await newRuntime.CreateLiteraryIndexAsync(newId, token);
            await newRuntime.WriteLiteraryPointsAsync(newId, [added], token);
            await newRuntime.StopAsync();
            CollectionAssert.AreEqual(snapshot, Inventory(Path.Combine(root, "storage")));

            await oldRuntime.StartAsync(token);
            Assert.AreEqual(1L, await oldRuntime.LiteraryPointCountAsync(oldId, token));
            Assert.AreEqual(0L, await oldRuntime.LiteraryPointCountAsync(newId, token));
            var saved = Path.Combine(root, "vectors.jsonl");
            await File.WriteAllTextAsync(saved, added.GetRawText() + Environment.NewLine, token);
            await LiteraryRagImport.EnsureInSelectedDatabaseAsync(oldRuntime, newId, saved, 1, token);
            var restored = await oldRuntime.SearchLiteraryAsync(newId, vector, token);
            Assert.AreEqual("Новая запись", restored.Single().GetProperty("payload").GetProperty("text").GetString());
            await oldRuntime.StopAsync();

            var stillAvailable = await newRuntime.SearchLiteraryAsync(newId, vector, token);
            Assert.AreEqual("Новая запись", stillAvailable.Single().GetProperty("payload").GetProperty("text").GetString());
        }
        finally
        {
            try { await newRuntime.StopAsync(); }
            finally
            {
                try { await oldRuntime.StopAsync(); }
                finally { ComponentLicenseGate.ConfirmAsync = priorConsent; }
            }
        }
    }

    private static string[] Inventory(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .Select(path => Path.GetRelativePath(root, path) + "=" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
        .ToArray();
}
