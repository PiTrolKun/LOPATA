using AIHub.Models;
using System.IO;
using System.Text.Json;

namespace AIHub.Services;

// Optional dependency trees, never part of GigaAM or general music preparation.
internal static class QwenSongComponents
{
    internal const string Asr = "model.qwen3-asr.1.7b-hf";
    internal const string Aligner = "model.qwen3-forcedaligner.0.6b-hf";
    internal const string AsrRevision = "bcd2b5b7f32b480ab5790554cfa8347f246a14f3";
    internal const string AlignRevision = "c07281df297b9905d24a508279258cccf987a064";
    internal static string Script => Path.Combine(AppContext.BaseDirectory, "Tools", "music_lyrics_qwen.py");
    private sealed record Payload(string Id, string Name, string Version, string Url, string File, string Sha256,
        long Size, long InstalledSize, string Health, string ImportRoot, string License, List<PayloadFile> Files);
    private sealed record PayloadFile(string Path, string Sha256, long Size);
    private sealed record Asset(string Name, long Size, string Hash);
    private sealed record Model(string Id, string Repo, string Revision, Asset[] Files)
    {
        public string Key(Asset f) => f == Files[0] ? Id : Id + "." + f.Name.Replace('_', '-').Replace('.', '-');
    }
    private static readonly Model[] Models = [
        new(Aligner, "Qwen3-ForcedAligner-0.6B-hf", AlignRevision, [
            new("model.safetensors", 1835545960, "00568245ceca5af1991d28562a75fe1ddc9bfeb041c27fda66947ea05c47fb86"),
            new("tokenizer.json", 11429842, "cadfb9cbd9ff8f4e309075ec6a71b063295ff796afb4b5dbc0fd2873fbb301f2"),
            new("config.json", 248029, "82ac390b36a8f80c5a0c4e202367debd149e5d8c30abe4cf5eed439101b1c5ce"),
            new("tokenizer_config.json", 998, "945e980986de2ca7768f3326bfdbb4fbea3406f972b8ae0be233089f2b253c11"),
            new("chat_template.jinja", 551, "59b5ae119bda7c00089bba5f49af775791ea67c7aeb7d2b828cddda9463121bf"),
            new("processor_config.json", 487, "bc0b230081b44e629dd5b9045b78495615c1831b4b9f4cffe97bd37e82a6156a")]),
        new(Asr, "Qwen3-ASR-1.7B-hf", AsrRevision, [
            new("model.safetensors", 4076193080, "2db53c7d81bd9b8cbc6a074e89be2c968a0d373fb4ee68bb1b1e14f7042dfee1"),
            new("tokenizer.json", 11429653, "fe1fad59be22a41ee293363fcf95fdedbc7c93f3b49270b1d2e18bd1399a7a05"),
            new("config.json", 2399, "117ac8e63e2af7cae3665e5a632d6eb03f5f384915519ceb6403c15ec6533f63"),
            new("chat_template.jinja", 1434, "f50e6b694fbf4a683206e37869990d68333fe95d285730f084c838a34b0d98c2"),
            new("tokenizer_config.json", 998, "945e980986de2ca7768f3326bfdbb4fbea3406f972b8ae0be233089f2b253c11"),
            new("processor_config.json", 487, "bc0b230081b44e629dd5b9045b78495615c1831b4b9f4cffe97bd37e82a6156a"),
            new("generation_config.json", 165, "9939fc9388b79bd70757f938b87381e817173d6a6158f5af6506c0b73e775c3c")])
    ];
    private static readonly Payload[] Runtime = JsonSerializer.Deserialize<Payload[]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Tools", "music-lyrics-qwen-runtime.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    internal static IReadOnlyList<ComponentCatalogEntry> Entries { get; } = Catalog().ToArray();

    private static IEnumerable<ComponentCatalogEntry> Catalog()
    {
        foreach (var p in Runtime)
            yield return new() {
                Id = p.Id, Name = "Qwen3 · " + p.Name, Version = p.Version, PinArchiveVersion = true,
                Description = "Optional Chinese song recognition library.", FileName = p.File,
                DownloadUrl = p.Url, DownloadSizeBytes = p.Size, InstalledSizeBytes = p.InstalledSize,
                Sha256 = p.Sha256, License = p.License, LicenseIds = [p.Id], Source = p.Url,
                HealthCheckRelativePath = p.Health
            };
        foreach (var m in Models)
        foreach (var f in m.Files)
        {
            var main = m.Key(f) == m.Id;
            var url = "https://huggingface.co/Qwen/" + m.Repo;
            yield return new() {
                Id = m.Key(f), Name = main ? m.Repo : m.Repo + " · " + f.Name, Version = m.Revision,
                Description = "Optional Chinese song recognition component.", PinArchiveVersion = true,
                DeliveryKind = ComponentDeliveryKinds.File, FileName = m.Repo + "-" + f.Name, InstalledFileName = f.Name,
                DownloadUrl = url + "/resolve/" + m.Revision + "/" + f.Name, DownloadSizeBytes = f.Size,
                InstalledSizeBytes = f.Size, Sha256 = f.Hash, License = "Apache-2.0", LicenseIds = [m.Id],
                Source = url + "/tree/" + m.Revision, HealthCheckRelativePath = f.Name,
                Dependencies = main ? [HardwareRuntimeCatalog.PythonCpuId, .. Runtime.Select(p => p.Id),
                    .. m.Files.Skip(1).Select(m.Key)] : []
            };
        }
    }

    internal static ComponentSemanticPassport? Passport(string id) =>
        !Entries.Any(x => x.Id == id) ? null : Runtime.Any(p => p.Id == id)
            ? new("Библиотека для распознавания китайского пения и привязки строк в Qwen3.",
                "Library for Chinese song transcription and lyrics alignment with Qwen3.")
            : id.StartsWith(Asr, StringComparison.Ordinal)
            ? new("Qwen3-ASR распознаёт китайское пение без готового текста. Загружается по запросу.",
                "Qwen3-ASR transcribes Chinese singing without supplied lyrics. Downloaded on demand.")
            : new("Привязка китайских строк к записи в Qwen3. Загружается по запросу.",
                "Qwen3 time alignment for Chinese lyrics. Downloaded on demand.");

    internal static IReadOnlyList<ComponentCatalogEntry> Required(bool transcribe) =>
        ComponentCatalog.ResolveDependencies(transcribe ? [Aligner, Asr] : [Aligner]);

    internal static string DirectoryFor(ComponentManager manager, string id) =>
        manager.GetInstallDirectory(ComponentCatalog.Find(id)!);

    internal static string[] ImportRoots(ComponentManager manager) => Runtime.Select(p =>
        Path.Combine(DirectoryFor(manager, p.Id), p.ImportRoot)).ToArray();

    internal static async Task PrepareAsync(ComponentManager manager, bool transcribe,
        Func<long, CancellationToken, Task>? confirmDownload, CancellationToken token)
    {
        if (!File.Exists(Script)) throw new FileNotFoundException("ExternalSong.QwenMissing", Script);
        var required = Required(transcribe);
        var statuses = manager.GetStatus().ToDictionary(s => s.Entry.Id);
        var missing = required.Where(e => !statuses[e.Id].IsSelfAvailable).Sum(e => e.DownloadSizeBytes);
        if (missing > 0) await Confirm(missing);
        var ids = required.SelectMany(e => e.LicenseIds.Count > 0 ? e.LicenseIds : [e.Id])
            .Distinct(StringComparer.Ordinal).ToArray();
        await ComponentLicenseGate.EnsureAsync(ids, token);
        if (!statuses[Aligner].IsAvailable) await manager.DownloadAndInstallAsync(Aligner, null, token);
        if (transcribe && !statuses[Asr].IsAvailable) await manager.DownloadAndInstallAsync(Asr, null, token);
        foreach (var p in Runtime)
            await CheckOrRepair(p.Id, p.Version, p.Files.Select(x => new PinnedTreeFile(x.Path, x.Size, x.Sha256)).ToArray());

        foreach (var model in Models.Where(m => transcribe || m.Id == Aligner))
        {
            var root = DirectoryFor(manager, model.Id);
            foreach (var file in model.Files)
            {
                var id = model.Key(file);
                var expected = new PinnedTreeFile(file.Name, file.Size, file.Hash);
                await CheckOrRepair(id, model.Revision, [expected]);
                if (id == model.Id) continue;

                // Transformers requires its small sidecars alongside model.safetensors.
                // Keep the large weights in place, and validate both copies under the same audit policy.
                var destination = RuntimeFileAudit.Contained(root, file.Name);
                async Task CheckCopy() => await RuntimeFileAudit.VerifyAsync(id + ".local", root,
                    model.Revision, [expected], token);
                if (File.Exists(destination))
                {
                    try { await CheckCopy(); continue; }
                    catch (Exception ex) when (ex is IOException or InvalidDataException) { }
                }
                var src = RuntimeFileAudit.Contained(DirectoryFor(manager, id), file.Name);
                var part = destination + "." + Guid.NewGuid().ToString("N") + ".part";
                try
                {
                    File.Copy(src, part);
                    File.Move(part, destination, true);
                }
                finally { if (File.Exists(part)) File.Delete(part); }
                await CheckCopy();
            }
        }

        Task Confirm(long bytes) => confirmDownload is null
            ? throw new InvalidOperationException("ExternalSong.QwenRetry")
            : confirmDownload(bytes, token);

        async Task CheckOrRepair(string id, string version, IReadOnlyList<PinnedTreeFile> assets)
        {
            Task Verify() => RuntimeFileAudit.VerifyAsync(id, DirectoryFor(manager, id), version, assets, token);
            try { await Verify(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                await Confirm(statuses[id].Entry.DownloadSizeBytes);
                await manager.DownloadAndInstallAsync(id, null, token, forceReinstall: true);
                await Verify();
            }
        }
    }
}
