using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.Books.Smart;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Services;

internal sealed record FirstLaunchScenarioAsset(string[] LicenseIds, long ExtraSpace,
    Func<int, IProgress<ManagedModelDownloadProgress>, CancellationToken, Task> Acquire);

internal static class FirstLaunchScenarioDownloads
{
    internal static async Task<FirstLaunchPart[]> InspectAsync(CancellationToken token)
    {
        return [Giga(), .. LiteraryJellyInstallation.Modes.Select(Jelly), Rhyme(), await JoyTypeAsync(token),
            BookRuntime(new("paddle")), BookRuntime(new("ovis"))];
    }

    private static FirstLaunchPart Giga()
    {
        var root = GigaEmbeddingInstallation.ModelDirectory;
        var files = GigaEmbeddingInstallation.Files().Select(file => (file.Name, file.Size)).ToArray();
        var total = files.Sum(file => file.Size);
        var local = PresentBytes(root, files);
        const string id = GigaEmbeddingInstallation.LicenseId;
        return new(id, "Giga Embeddings · 480M", "huggingface.co", total, total, root, root, CompletedFiles(root, files), local,
            ScenarioAsset: new([id], 0, (_, progress, token) => GigaEmbeddingInstallation.InstallModelAsync(
                new InlineProgress<LiteraryPreparationProgress>(item => ReportRatio(progress, id, item, total)), token)));
    }

    private static FirstLaunchPart Jelly(string mode)
    {
        var root = LiteraryJellyInstallation.ModelDirectory(mode);
        var dependencies = LiteraryJellyInstallation.Dependencies(mode);
        var manifest = LiteraryJellyInstallation.Manifest(mode);
        var files = manifest.GetProperty("files").EnumerateArray().Select(file =>
            (file.GetProperty("filename").GetString()!, file.GetProperty("size").GetInt64())).ToArray();
        var total = files.Sum(file => file.Item2);
        var local = PresentBytes(root, files);
        var id = "model.jelly-" + mode;
        return new(id, manifest.GetProperty("repository").GetString()!, "Hugging Face · PyPI", total, total, root,
            dependencies, CompletedFiles(root, files) && File.Exists(Path.Combine(dependencies, "install.json")), local, Estimated: true,
            ScenarioAsset: new(LiteraryJellyInstallation.Licenses, 0,
                (_, progress, token) => LiteraryJellyInstallation.InstallAsync(mode,
                    new InlineProgress<LiteraryPreparationProgress>(item => ReportRatio(progress, id, item, total)), token)));
    }

    private static FirstLaunchPart Rhyme()
    {
        var delivery = MusicRhymeCorpus.Resource("MusicRhymeDelivery.json");
        var manifest = MusicRhymeCorpus.Resource("MusicRhymeCorpus.json");
        var root = MusicRhymeCorpus.DirectoryPath;
        var cache = Path.GetDirectoryName(root)!;
        var target = Path.Combine(cache, delivery.GetProperty("filename").GetString()!);
        var total = delivery.GetProperty("bytes").GetInt64();
        var installed = delivery.GetProperty("unpacked_bytes").GetInt64();
        var files = manifest.GetProperty("files").EnumerateArray().Select(file =>
            (file.GetProperty("path").GetString()!, file.GetProperty("bytes").GetInt64())).ToArray();
        var ready = File.Exists(Path.Combine(root, "corpus.json")) && CompletedFiles(root, files);
        const string id = MusicRhymeCorpus.ComponentId;
        return new(id, "LOPATA Rhyme RU/EN", new Uri(delivery.GetProperty("url").GetString()!).Host, total, installed,
            cache, root, ready, ExistingFileBytes(target, total), ScenarioAsset: new([id], installed,
                async (_, progress, token) => await MusicRhymeCorpus.EnsureAsync(
                    new InlineProgress<RagBookProgress>(item => progress.Report(new(id, item.Detail, item.Done,
                        item.Total, 0, item.Stage.ToLowerInvariant()))), token)));
    }

    private static async Task<FirstLaunchPart> JoyTypeAsync(CancellationToken token)
    {
        var card = await ProfessionalImageJoyType.ReadModelCardAsync(token);
        var model = FirstLaunchPlan.InspectManaged(card, new ManagedModelLibraryStore());
        var root = ProfessionalImageJoyType.OverlayDirectory;
        var wheelPath = Path.Combine(AppContext.BaseDirectory, "Tools", "JoyType", "wheels.json");
        var wheels = JsonSerializer.Deserialize<PinnedPythonArtifact[]>(await File.ReadAllTextAsync(wheelPath, token))
            ?? throw new InvalidDataException("ProfessionalImage.TextComponents");
        var wheelBytes = wheels.Sum(wheel => wheel.Bytes);
        var overlayReady = File.Exists(Path.Combine(root, "files.json"));
        return model with
        {
            Card = null,
            Source = "Hugging Face · PyPI",
            DownloadBytes = model.DownloadBytes + wheelBytes,
            InstalledBytes = model.InstalledBytes + wheelBytes,
            PartialBytes = model.PartialBytes + (overlayReady ? wheelBytes : 0),
            Available = model.Available && overlayReady,
            Estimated = true,
            ScenarioAsset = new([card.ModelArtifactId, "runtime.joytype-python"], wheelBytes,
                async (connections, progress, cancellation) =>
                {
                    if (!await ProfessionalImageJoyType.PrepareAsync(true, connections, progress, cancellation))
                        throw new IOException(card.DisplayName);
                })
        };
    }

    private static FirstLaunchPart BookRuntime(BookSmartSelection selection)
    {
        var artifacts = BookSmartRuntimeManifest.Artifacts(selection);
        var root = BookSmartOcrRuntime.DirectoryFor(selection);
        var cache = Path.Combine(AppDataPaths.ComponentDownloadsDirectory, "BookSmart", selection.OcrId);
        var files = artifacts.Select(file => (file.FileName, file.Bytes)).ToArray();
        var total = files.Sum(file => file.Bytes);
        var id = "first-launch-book-smart-" + selection.OcrId;
        var licenses = new[] { "runtime.book-smart-python",
            selection.OcrId == "paddle" ? "runtime.book-smart-paddle" : "runtime.book-smart-pillow" };
        return new(id, "Book Smart OCR · " + selection.OcrId, "python.org · PyPI", total, total * 2, cache,
            root, false, PresentBytes(cache, files), Estimated: true, ScenarioAsset: new(licenses, total * 2,
                async (_, progress, token) => await new BookSmartOcrRuntime(key => key)
                    .PrepareRuntimeAsync(selection, true,
                        new InlineProgress<string>(detail => progress.Report(new(id, detail, 0, 0, 0, "installing"))), token)));
    }

    private static void ReportRatio(IProgress<ManagedModelDownloadProgress> progress, string id,
        LiteraryPreparationProgress item, long total) =>
        progress.Report(new(id, item.Detail, (long)(Math.Clamp(item.Percent, 0, 100) * total / 100), total,
            0, item.Percent < 0 ? "installing" : "downloading"));

    private static long PresentBytes(string root, IEnumerable<(string Name, long Bytes)> files) =>
        files.Sum(file => ExistingFileBytes(RuntimeFileAudit.Contained(root, file.Name), file.Bytes));

    private static bool CompletedFiles(string root, IEnumerable<(string Name, long Bytes)> files) =>
        files.All(file =>
        {
            var actual = new FileInfo(RuntimeFileAudit.Contained(root, file.Name));
            return actual.Exists && actual.Length == file.Bytes;
        });

    private static long ExistingFileBytes(string target, long size)
    {
        var file = new FileInfo(target);
        return file.Exists && file.Length == size ? size : SegmentedModelFileDownloader.GetPartialStoredBytes(target, size);
    }
}
