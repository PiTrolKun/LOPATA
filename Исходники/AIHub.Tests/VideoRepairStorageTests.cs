using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Services.VideoRepair;
using Microsoft.Data.Sqlite;

namespace AIHub.Tests;

[TestClass]
public sealed class VideoRepairStorageTests
{
    // Storage tests exercise opaque bytes across SQLite chunk boundaries, not a decoder.
    private readonly string _root = Directory.CreateTempSubdirectory("LopataVrp-").FullName;
    private string Package => Path.Combine(_root, "Проба с пробелами" + VrpStore.Extension);

    [TestCleanup]
    public void Cleanup()
    {
        if (Path.GetDirectoryName(_root) != Path.TrimEndingDirectorySeparator(Path.GetTempPath()) ||
            !Path.GetFileName(_root).StartsWith("LopataVrp-", StringComparison.Ordinal))
            throw new IOException("Unexpected temporary test root");
        Directory.Delete(_root, true);
    }

    private string Material(string name, int length)
    {
        string path = Path.Combine(_root, name);
        var data = new byte[length];
        new Random(length).NextBytes(data);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static VrpLayer Import(VrpStore store, string source)
    {
        var p = store.Project;
        p.SourceId = store.AddFile(source);
        p.SourceName = Path.GetFileName(source);
        p.Width = 3840;
        p.Height = 2160;
        p.Times = [0, .04, .075, .12];
        p.FrameCount = 3;
        p.Fps = 25;
        var layer = new VrpLayer { Name = "Куртка", Edit = new() { EndFrame = 3 } };
        p.Layers.Add(layer);
        p.SelectedLayerId = layer.Id;
        return layer;
    }

    private static SqliteConnection Database(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    [TestMethod]
    public void RollbackJournalSupportsLongUnicodePathsAndRejectsAlternateStreams()
    {
        var folder = _root;
        while (folder.Length < 300) folder = Path.Combine(folder, "Видеопроекты и новые испытания");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "Работа с видео" + VrpStore.Extension);
        using (var store = VrpStore.Create(file))
        {
            store.Project.Title = "Длинное имя";
            store.Save();
        }
        using var check = VrpStore.Open(file);
        Assert.AreEqual("Длинное имя", check.Project.Title);
        Assert.Throws<InvalidDataException>(() => VrpStore.Create(file + ":stream" + VrpStore.Extension));
    }

    [TestMethod]
    public void FinishingJobCannotCollectAnImportInProgressOnAnotherLayer()
    {
        using var store = VrpStore.Create(Package);
        var layer = Import(store, Material("source.mp4", 1024));
        store.Save();
        var sample = store.AddFile(Material("ref.png", 2048));
        store.Save();
        store.CollectUnused();
        layer.Edit.SampleId = sample;
        store.Save();
        store.CollectUnused();
        Assert.IsTrue(File.Exists(store.Extract(sample, Path.Combine(_root, "cache"))));
        layer.Edit.SampleId = "";
        store.Save();
        store.CollectUnused();
        Assert.Throws<InvalidDataException>(() => store.Extract(sample, _root));
    }

    [TestMethod]
    public async Task SingleFileSurvivesRelocationAndOrderedAutosaves()
    {
        var source = Material("клип.mp4", 2 * 1024 * 1024 + 39);
        var hash = SHA256.HashData(File.ReadAllBytes(source));
        using (var store = VrpStore.Create(Package))
        {
            var layer = Import(store, source);
            layer.Edit.Method = "detail";
            layer.Edit.Expression = true;
            layer.Edit.Anchors.Add(new() { Frame = 0, Strokes = [new() { Protect = true, Points = [new(.1, .2)] }] });
            layer.Edit.Anchors.Add(new() { Frame = 2, Invisible = true });
            store.Project.Job = new() { LayerId = layer.Id, InputId = store.Project.SourceId, Stage = "Generating",
                Paused = true, Edit = layer.Edit.Clone(), ContextEnd = 3 };
            store.Save();
            long before = new FileInfo(Package).Length;
            Assert.AreEqual(store.Project.SourceId, store.AddFile(source));
            var pending = new List<Task>();
            for (int i = 0; i < 50; i++)
            {
                layer.Edit.Anchors[0].Strokes[0].Points.Add(new(i / 50d, .7));
                pending.Add(store.SaveAsync());
            }
            layer.Edit.Prompt = "Синий";
            layer.Edit.Expression = false;
            store.Save();
            await Task.WhenAll(pending);
            Assert.IsLessThan(before + 256 * 1024, new FileInfo(Package).Length);
        }
        File.Delete(source);
        Assert.HasCount(1, Directory.GetFiles(_root));
        string moved = Path.Combine(_root, "После переноса" + VrpStore.Extension);
        File.Move(Package, moved);
        using var restored = VrpStore.Open(moved);
        var p = restored.Project;
        Assert.AreEqual("клип.mp4", p.SourceName);
        var draft = p.Layers.Single().Edit;
        Assert.AreEqual("Синий", draft.Prompt);
        Assert.HasCount(51, draft.Anchors[0].Strokes.Single().Points);
        Assert.IsTrue(draft.Anchors[1].Invisible);
        Assert.IsTrue(p.Job!.Paused);
        Assert.IsTrue(p.Job.Edit.Expression);
        Assert.IsFalse(draft.Expression);
        Assert.HasCount(1, p.Job.Edit.Anchors[0].Strokes.Single().Points);
        CollectionAssert.AreEqual(new[] { 0, .04, .075, .12 }, p.Times);
        var extracted = restored.Extract(p.Job.InputId, Path.Combine(_root, "Кэш"));
        CollectionAssert.AreEqual(hash, SHA256.HashData(File.ReadAllBytes(extracted)));
    }

    [TestMethod]
    public void OnlyUnsharedBytesOfAnUnusedVariantCanBeFreed()
    {
        using var store = VrpStore.Create(Package);
        var layer = Import(store, Material("source.mp4", 8192));
        var sample = store.AddFile(Material("ref.png", 256));
        var version = new VrpVariant { VideoId = store.AddFile(Material("output.mp4", 1024 * 1024)),
            Edit = new() { SampleId = sample } };
        var accepted = new VrpVariant { VideoId = store.Project.SourceId, Edit = version.Edit.Clone() };
        layer.Variants.AddRange([version, accepted]);
        layer.AcceptedId = accepted.Id;
        var other = new VrpLayer();
        store.Project.Layers.Add(other);
        store.Project.Job = new() { LayerId = other.Id, IncludedIds = [version.Id] };
        store.Save();
        Assert.Throws<InvalidOperationException>(() => store.DeleteVariant(layer, accepted));
        Assert.Throws<InvalidOperationException>(() => store.DeleteVariant(layer, version));
        store.Project.Job = null;
        Assert.AreEqual(1024 * 1024L, store.RemovableBytes(version));
        long before = new FileInfo(Package).Length;
        store.DeleteVariant(layer, version);
        Assert.IsLessThan(before, new FileInfo(Package).Length);
        Assert.AreEqual(accepted, layer.Variants.Single());
        Assert.IsTrue(File.Exists(store.Extract(sample, Path.Combine(_root, "cache"))));
        Assert.Throws<InvalidDataException>(() => store.Extract(version.VideoId, _root));
    }

    [TestMethod]
    public async Task FailedAutosaveAndConcurrentWriterLeaveLastCommitIntact()
    {
        using var store = VrpStore.Create(Package);
        using var concurrent = VrpStore.Open(Package);
        store.Project.Title = "Сохранено";
        store.Save();
        concurrent.Project.Title = "Устарело";
        Assert.Throws<IOException>(() => concurrent.Save());
        store.Project.Title = "Отменено";
        await Assert.ThrowsAsync<OperationCanceledException>(() => store.SaveAsync(new CancellationToken(true)));
        store.Project.Layers.Add(new VrpLayer { Edit = new() { SampleId = new string('a', 64) } });
        Assert.Throws<InvalidDataException>(() => store.Save());
        using var reader = VrpStore.Open(Package);
        Assert.AreEqual("Сохранено", reader.Project.Title);
        Assert.IsEmpty(reader.Project.Layers);
        Assert.Throws<IOException>(() => VrpStore.Create(Package));
    }

    [TestMethod]
    [DataRow("PRAGMA user_version=2")]
    [DataRow("UPDATE media SET suffix='/../test.mp4'")]
    [DataRow("UPDATE parts SET data=zeroblob(length(data))")]
    [DataRow("UPDATE project SET digest='different'")]
    [DataRow("UPDATE project SET provenance='{}'")]
    [DataRow("UPDATE timing SET times=zeroblob(32)")]
    [DataRow("CREATE TRIGGER unexpected AFTER INSERT ON media BEGIN DELETE FROM project; END")]
    public void TamperingOrUnsupportedVersionIsRejectedWithoutOverwrite(string change)
    {
        using (var store = VrpStore.Create(Package))
        {
            Import(store, Material("data.mp4", 3333));
            store.Save();
        }
        using (var db = Database(Package))
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = change;
            cmd.ExecuteNonQuery();
        }
        var original = File.ReadAllBytes(Package);
        Assert.Throws<InvalidDataException>(() => VrpStore.Open(Package));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(Package));
    }

    [TestMethod]
    public void ProvenanceIsReadableWithoutTheApplication()
    {
        using (var store = VrpStore.Create(Package))
        {
            var layer = Import(store, Material("data.mp4", 1024));
            layer.Variants.Add(new VrpVariant { VideoId = store.Project.SourceId, ModelIds = ["H3", "ControlNet"],
                ModelRevisions = ["a", "b"], ModelRoles = ["Diffusion", "Control"] });
            layer.Variants.Add(new VrpVariant { VideoId = store.Project.SourceId, Model = "Surface", Edit = new() { Method = "surface" } });
            store.Project.Job = new() { LayerId = layer.Id, Paused = true, RawId = store.Project.SourceId,
                ModelIds = ["H3-Lite"], ModelRevisions = ["c"], ModelRoles = ["Diffusion"] };
            store.Save();
        }
        using var db = Database(Package);
        using var sql = db.CreateCommand();
        sql.CommandText = "SELECT provenance FROM project";
        using var doc = JsonDocument.Parse((string)sql.ExecuteScalar()!);
        var facts = doc.RootElement;
        Assert.AreEqual("LOPATA", facts.GetProperty("Program").GetString());
        Assert.IsFalse(string.IsNullOrEmpty(facts.GetProperty("ProgramVersion").GetString()));
        Assert.AreEqual("video_repair/project", facts.GetProperty("Scenario").GetString());
        Assert.AreEqual(3, facts.GetProperty("Models").GetArrayLength());
        Assert.AreEqual("c", facts.GetProperty("Models").EnumerateArray().Single(m =>
            m.GetProperty("Id").GetString() == "H3-Lite").GetProperty("Revision").GetString());
        Assert.AreEqual("b", facts.GetProperty("Models").EnumerateArray().Single(m =>
            m.GetProperty("Role").GetString() == "Control").GetProperty("Revision").GetString());
        Assert.DoesNotContain(_root, facts.ToString());
    }
}
