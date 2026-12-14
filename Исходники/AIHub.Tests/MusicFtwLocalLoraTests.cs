using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.MusicLora;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFtwLocalLoraTests
{
    [TestMethod]
    public async Task TrainingExportCopiesRegisteredAdapterAndCanBeImportedOnAnotherInstallation()
    {
        using var files = new MusicProjectTests.Files();
        var source = Path.Combine(files.Root, "generated.safetensors");
        WriteFixture(source, layer: 0, revision: MusicFtwLoraFormat.BaseRevision);
        var registered = await MusicLocalLoraCatalog.RegisterGeneratedAsync(files.Root, source, "Vocal / Studio", "", default);
        var destination = Path.Combine(files.Root, "Share");
        var id = Guid.NewGuid().ToString("N");

        var exported = await MusicLoraTrainingSession.ExportAdapterAsync(registered, destination, "Vocal / Studio", id, default);
        Assert.AreEqual(destination, Path.GetDirectoryName(exported));
        Assert.AreEqual(".safetensors", Path.GetExtension(exported));
        CollectionAssert.AreEqual(File.ReadAllBytes(registered), File.ReadAllBytes(exported));
        Assert.AreEqual(exported, await MusicLoraTrainingSession.ExportAdapterAsync(registered, destination, "Vocal / Studio", id, default));

        var imported = await MusicLocalLoraCatalog.ImportAsync(Path.Combine(files.Root, "OtherLibrary"), exported, default);
        Assert.AreEqual(new FileInfo(exported).Length, imported.Bytes);
    }

    [TestMethod]
    public async Task TrainingExportPreservesAnExistingDifferentFile()
    {
        using var files = new MusicProjectTests.Files();
        var source = Path.Combine(files.Root, "registered.safetensors");
        var destination = Path.Combine(files.Root, "Share");
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(files.Root);
        await File.WriteAllTextAsync(source, "registered");
        var exported = await MusicLoraTrainingSession.ExportAdapterAsync(source, destination, "Vocal", id, default);
        await File.WriteAllTextAsync(exported, "different");

        await Assert.ThrowsExactlyAsync<IOException>(() =>
            MusicLoraTrainingSession.ExportAdapterAsync(source, destination, "Vocal", id, default));

        Assert.AreEqual("different", await File.ReadAllTextAsync(exported));
        Assert.AreEqual("registered", await File.ReadAllTextAsync(source));
        CollectionAssert.AreEqual(new[] { exported }, Directory.GetFiles(destination));
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public async Task CompletedTrainingReportsTheFileAvailableForSharing(bool exportRequested, bool destinationAvailable)
    {
        using var files = new MusicProjectTests.Files();
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new()));
        var id = Guid.NewGuid().ToString("N");
        var work = ManagedWorkStorage.Current.Job("MusicLoraTraining", id, temporary: true);
        Directory.CreateDirectory(work);
        WriteFixture(Path.Combine(work, "output.safetensors"), layer: 0, revision: MusicFtwLoraFormat.BaseRevision);
        await File.WriteAllTextAsync(Path.Combine(work, "candidate-ready.json"), "{}");
        var destination = Path.Combine(files.Root, "Share");
        if (exportRequested && !destinationAvailable) await File.WriteAllTextAsync(destination, "existing file");
        var models = Path.Combine(files.Root, "Models");
        var options = new MusicLoraTrainingOptions("Vocal", "Rock", "", [Path.Combine(files.Root, "reference.wav")], [], 50, 50)
            { OutputDirectory = exportRequested ? destination : null };
        var session = new MusicLoraTrainingSession(models, options, id);
        var progress = new CapturedTrainingUpdates();

        await session.RunAsync(progress, default);

        var path = progress.Updates.Single(update => update.Stage == "export_path").Message;
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual(destinationAvailable, Directory.Exists(destination));
        Assert.AreEqual(destinationAvailable, Path.GetDirectoryName(path) == destination);
        Assert.AreEqual(exportRequested && !destinationAvailable, progress.Updates.Any(update => update.Stage == "export_failed"));
        Assert.AreEqual("completed", progress.Updates.Last().Stage);
        Assert.HasCount(1, MusicLocalLoraCatalog.List(models));
    }

    private sealed class CapturedTrainingUpdates : IProgress<MusicLoraTrainingUpdate>
    {
        internal List<MusicLoraTrainingUpdate> Updates { get; } = [];
        public void Report(MusicLoraTrainingUpdate value) => Updates.Add(value);
    }

    [TestMethod]
    public void EmptySelectionDoesNotRequireLocalStorageOrAddNativeAdapterFields()
    {
        Assert.HasCount(0, MusicLoraCatalog.Capture(new(), MusicFtwCatalog.Bf16));
        var old = new MusicLoraUse("older-catalog-id", "old-model-revision", .25);
        Assert.DoesNotContain("Local", JsonSerializer.Serialize(old));

        var expert = MusicFtwCatalog.Defaults(MusicFtwCatalog.Bf16);
        var request = new MusicYueRequest("rock", "Words", 1, 2, 8) { Expert = expert };
        request.Validate();
        using var native = JsonDocument.Parse(JsonSerializer.Serialize(MusicFtwWorker.BuildNativeRequest(request, expert.Ftw!)));
        Assert.IsFalse(native.RootElement.TryGetProperty("loras", out _));
    }

    [TestMethod]
    public async Task ImportChecksFtwArchitectureAndPreservesOriginalBytes()
    {
        using var files = new MusicProjectTests.Files();
        var source = Path.Combine(files.Root, "acoustic.safetensors");
        WriteFixture(source, layer: 37, revision: null);
        var imported = await MusicLocalLoraCatalog.ImportAsync(files.Root, source, default);
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), true);
        var installed = await MusicLocalLoraCatalog.VerifiedPathAsync(files.Root, imported.Use(.25), MusicFtwCatalog.Q8, default);
        CollectionAssert.AreEqual(File.ReadAllBytes(source), File.ReadAllBytes(installed));
        Assert.IsFalse(imported.Info.Generated);
        Assert.ThrowsExactly<InvalidDataException>(() => MusicLoraCatalog.Validate([imported.Use(.25)], MusicStudioRuntime.Variation));

        var incompatible = Path.Combine(files.Root, "old-model.safetensors");
        WriteFixture(incompatible, layer: 27, revision: null);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MusicLocalLoraCatalog.ImportAsync(files.Root, incompatible, default));
        WriteFixture(incompatible, layer: 37, revision: MusicFtwLoraFormat.BaseRevision, shiftedEnd: 1);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MusicLocalLoraCatalog.ImportAsync(files.Root, incompatible, default));
        Assert.HasCount(1, MusicLocalLoraCatalog.List(files.Root));
    }

    [TestMethod]
    public async Task GeneratedAdapterCanBeRegisteredAgainAndStagedForNativeNARUse()
    {
        using var files = new MusicProjectTests.Files();
        var source = Path.Combine(files.Root, "generated.safetensors");
        WriteFixture(source, layer: 0, revision: MusicFtwLoraFormat.BaseRevision);
        await MusicLocalLoraCatalog.RegisterGeneratedAsync(files.Root, source, "Texture", "Raspy vocal", default);
        var registered = MusicLocalLoraCatalog.List(files.Root).Single();
        await MusicLocalLoraCatalog.RegisterGeneratedAsync(files.Root, source, "Texture", "Raspy vocal", default);
        Assert.AreEqual(registered, MusicLocalLoraCatalog.List(files.Root).Single());
        Assert.IsTrue(registered.Info.Generated);

        var selection = new MusicLoraSelection { ByModel = new() { [MusicFtwCatalog.Bf16] = [new(registered.Id, .75)] } };
        var use = MusicLoraCatalog.Capture(selection, MusicFtwCatalog.Bf16, files.Root).Single();
        Assert.AreEqual("Raspy vocal", use.Local!.Style);
        Assert.AreEqual("Original prompt", MusicLoraCatalog.EffectiveStyle("Original prompt", [use]));
        Assert.AreEqual(MusicScoreVersion.Bind("Original prompt", "Words", "full", []),
            MusicScoreVersion.Bind("Original prompt", "Words", "full", [use]));

        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), true);
        var stage = Path.Combine(files.Root, "stage");
        var request = await MusicFtwLoraServer.StageAsync(files.Root, MusicFtwCatalog.Bf16, stage, [use], default);
        Assert.AreEqual(0, request[0]!["ar"]!.GetValue<int>());
        Assert.AreEqual(.75, request[0]!["nar"]!.GetValue<double>());
        var relative = request[0]!["id"]!.GetValue<string>();
        await using var saved = File.OpenRead(Path.Combine(stage, relative));
        var size = new byte[8];
        await saved.ReadExactlyAsync(size);
        var header = new byte[(int)BinaryPrimitives.ReadInt64LittleEndian(size)];
        await saved.ReadExactlyAsync(header);
        using var doc = JsonDocument.Parse(header);
        var metadata = doc.RootElement.GetProperty("__metadata__");
        Assert.AreEqual("LOPATA", metadata.GetProperty("lopata_product").GetString());
        Assert.AreEqual("music.lora.train", metadata.GetProperty("lopata_operation").GetString());
        Assert.AreEqual(MusicFtwLoraFormat.BaseRevision, metadata.GetProperty("base_revision").GetString());
        Assert.IsFalse(metadata.ToString().Contains(files.Root, StringComparison.OrdinalIgnoreCase));
    }

    private static void WriteFixture(string path, int layer, string? revision, int shiftedEnd = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const int half = 2048 * 2;
        var prefix = $"diffusion_model.model.layers.{layer}.self_attn.o_proj.lora_";
        var fields = new Dictionary<string, object>
        {
            [prefix + "A.weight"] = new { dtype = "BF16", shape = new[] { 1, 2048 }, data_offsets = new[] { 0, half } },
            [prefix + "B.weight"] = new { dtype = "BF16", shape = new[] { 2048, 1 },
                data_offsets = new[] { half, 2 * half + shiftedEnd } }
        };
        if (revision is not null) fields["__metadata__"] = new { base_revision = revision };
        var json = JsonSerializer.SerializeToUtf8Bytes(fields);
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(size, json.Length);
        using var stream = File.Create(path);
        stream.Write(size);
        stream.Write(json);
        stream.Write(new byte[2 * half]);
    }
}
