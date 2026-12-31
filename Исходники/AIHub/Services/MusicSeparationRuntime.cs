using System.IO;
using System.Text.Json;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>Optional local six-stem separator. Flash synthesis still uses its existing verified binaries.</summary>
internal static class MusicSeparationRuntime
{
    internal const string RuntimeId = "runtime.music-stems.vulkan";
    internal const string ModelId = "model.music-stems.htdemucs-f16";
    internal const string Revision = "b677fc9b75177cc4cafb23a0912c0668f74039ee";
    internal const string ModelRevision = "7bf59653219e111a6850422fdbdf27faeb4c3c33";
    internal const string ModelHash = "1db9bd58af6995d8caab209c99f5a284212e5bd0654fbfd7e50ce1d5ac140ba9";
    internal const string FileName = "htdemucs-6stems-f16.gguf";
    internal const string Executable = "audiocpp_cli.exe";
    internal const string Family = "htdemucs_6stems";
    internal const string Provider = "ggml-vulkan";
    internal const string Runtime = "audio.cpp@b677fc9b7517";
    internal const long Size = 54919200;
    private const string Source = "https://huggingface.co/audio-cpp/audio.cpp-gguf";
    private const string RepoFile = "/HTDemucs-6stems-GGUF/" + FileName;

    internal static ComponentCatalogEntry Model { get; } = new()
    {
        Id = ModelId, Name = "HT-Demucs 6s · F16 · Vulkan", Version = ModelRevision,
        Description = "Optional local voice and accompaniment separation for ACE Music V1 Flash.",
        DeliveryKind = ComponentDeliveryKinds.File, FileName = FileName,
        DownloadUrl = Source + "/resolve/" + ModelRevision + RepoFile,
        InstalledSizeBytes = Size, DownloadSizeBytes = Size, Sha256 = ModelHash,
        HealthCheckRelativePath = FileName, LicenseIds = [RuntimeId, ModelId], License = "MIT",
        Source = Source + "/tree/" + ModelRevision + "/HTDemucs-6stems-GGUF"
    };

    internal static string DirectoryPath => Path.Combine(AppDataPaths.ProjectRoot is null ? AppContext.BaseDirectory :
        AppDataPaths.RuntimeDirectory, "MusicSeparation", Revision[..12]);
    internal static string ModelPath => Path.Combine(new ComponentManager().GetInstallDirectory(Model), FileName);
    internal static bool Available => File.Exists(Path.Combine(DirectoryPath, "manifest.json")) &&
        File.Exists(Path.Combine(DirectoryPath, Executable));
    internal static bool Installed => Available && File.Exists(ModelPath);

    internal static async Task PrepareAsync(bool download, IProgress<ComponentDownloadProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await ComponentLicenseGate.EnsureAsync(Model.LicenseIds, token);
        await VerifyToolsAsync(DirectoryPath, token);
        var manager = new ComponentManager();
        if (download) await manager.DownloadAndInstallAsync(ModelId, progress, token);
        try { await VerifyModelAsync(); }
        catch (IOException) when (download)
        {
            await manager.DownloadAndInstallAsync(ModelId, progress, token, forceReinstall: true);
            await VerifyModelAsync();
        }

        Task VerifyModelAsync()
        {
            var directory = manager.GetInstallDirectory(Model);
            var file = new FileInfo(Path.Combine(directory, FileName));
            if (!file.Exists || file.Length != Size) throw new IOException("Music.Resing.SeparationMissing");
            SafeUpdatePath.RejectLinks(file.FullName);
            return RuntimeFileAudit.VerifyAsync(ModelId, directory, ModelRevision, [new(FileName, Size, ModelHash)], token);
        }
    }

    private static readonly string[] Required = [Executable, "msvcp140.dll", "vcruntime140.dll",
        "vcruntime140_1.dll", "vcomp140.dll", "LICENSE-audio.cpp.txt", "LICENSE-ggml.txt",
        "LICENSE-cjson.txt", "LICENSE-libyaml.txt", "LICENSE-sentencepiece.txt", "LICENSE-utf8proc.txt"];

    internal static async Task VerifyToolsAsync(string folder, CancellationToken token)
    {
        try { await CheckManifestAsync(folder, token); }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or KeyNotFoundException or FormatException)
        {
            throw new InvalidDataException("Music.Resing.SeparationRuntime", ex);
        }
    }

    private static async Task CheckManifestAsync(string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var manifest = Path.Combine(folder, "manifest.json");
        SafeUpdatePath.RejectLinks(manifest);
        await using var file = File.OpenRead(manifest);
        using var json = await JsonDocument.ParseAsync(file, cancellationToken: token);
        var root = json.RootElement;
        if (root.GetProperty("Revision").GetString() != Revision || root.GetProperty("Adapter").GetString() != "cli-1" ||
            root.GetProperty("Family").GetString() != Family || root.GetProperty("Backend").GetString() != "vulkan")
            throw new InvalidDataException("Music.Resing.SeparationRuntime");
        var files = root.GetProperty("Files").EnumerateArray().Select(x => new PinnedTreeFile(
            x.GetProperty("Name").GetString()!, x.GetProperty("Bytes").GetInt64(), x.GetProperty("Sha256").GetString()!)).ToArray();
        if (files.Length != Required.Length || !Required.ToHashSet(StringComparer.Ordinal).SetEquals(files.Select(x => x.Path)) ||
            Directory.EnumerateFiles(folder, "*.dll").Any(p => !Required.Contains(Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("Music.Resing.SeparationRuntime");
        foreach (var item in files)
        {
            var path = Path.Combine(folder, item.Path);
            SafeUpdatePath.RejectLinks(path);
            if (item.Size <= 0 || item.Sha256 is not { Length: 64 } || !item.Sha256.All(Uri.IsHexDigit) ||
                new FileInfo(path).Length != item.Size) throw new InvalidDataException("Music.Resing.SeparationRuntime");
        }
        await RuntimeFileAudit.VerifyAsync(RuntimeId, folder, Revision + "-cli-1", files, token);
    }

    internal static bool Matches(MusicStemReceipt receipt) =>
        receipt.ModelRevision == ModelRevision && string.Equals(receipt.ModelHash, ModelHash, StringComparison.OrdinalIgnoreCase) &&
        receipt.Provider == Provider && receipt.Runtime == Runtime && VulkanSeparatorProcess.IsVulkanName(receipt.Device);
    internal static bool Classic(MusicStemReceipt receipt) =>
        receipt.ModelRevision == MusicStemsCatalog.ModelRevision && receipt.ModelHash == MusicStemsCatalog.ModelHash &&
        receipt.Provider != Provider && receipt.Runtime != Runtime;
}
