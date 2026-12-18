using System.IO;
using System.Text.Json;

namespace AIHub.Services;

public static class MusicFlashRuntime
{
    internal const string Ggml = "9b044a1dabb929ba14444fab3fdff5ddebe067ee";
    internal const string Adapter = "lopata-1";
    internal const string Executable = "am-synth.exe";
    internal const string Transcriber = "am-transcribe.exe";
    internal const string Tokenizer = "am-tokenize.exe";
    internal const string Codec = "neural-codec.exe";
    public static string DirectoryPath => Path.Combine(AppDataPaths.ProjectRoot is null ? AppContext.BaseDirectory :
        AppDataPaths.RuntimeDirectory, "MusicFlash", MusicFlashCatalog.SourceRevision[..12]);
    public static bool Available => File.Exists(Path.Combine(DirectoryPath, "manifest.json"));

    public static Task VerifyAsync(CancellationToken token) => VerifyAsync([], token);
    internal static Task VerifyTranscriberAsync(CancellationToken token) => VerifyAsync([Transcriber], token);
    internal static Task VerifyAudioInputAsync(CancellationToken token) => VerifyAsync([Codec, Tokenizer], token);

    private static async Task VerifyAsync(string[] tools, CancellationToken token)
    {
        var path = Path.Combine(DirectoryPath, "manifest.json");
        await using var file = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(file, cancellationToken: token);
        var root = document.RootElement;
        if (root.GetProperty("Revision").GetString() != MusicFlashCatalog.SourceRevision ||
            root.GetProperty("Adapter").GetString() != Adapter || root.GetProperty("Ggml").GetString() != Ggml)
            throw new InvalidDataException("Unsupported ACE Music runtime.");
        var files = root.GetProperty("Files").EnumerateArray().Select(f => new PinnedTreeFile(
            f.GetProperty("Name").GetString()!, f.GetProperty("Bytes").GetInt64(), f.GetProperty("Sha256").GetString()!)).ToArray();
        var names = files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] required = [Executable, "ggml.dll", "ggml-base.dll", "ggml-cpu-x64.dll", "ggml-vulkan.dll",
            "ggml-cuda.dll", "cublas64_12.dll", "cublasLt64_12.dll", "cudart64_12.dll"];
        if (names.Count != files.Length || !required.All(names.Contains) ||
            names.Any(n => string.IsNullOrEmpty(n) || Path.GetFileName(n) != n || n.Contains(':')))
            throw new InvalidDataException("Invalid ACE Music runtime manifest.");
        // GGML discovers plug-ins automatically in the directory containing the executable.
        if (Directory.EnumerateFiles(DirectoryPath, "*.dll").Any(p => !names.Contains(Path.GetFileName(p))))
            throw new InvalidDataException("Unexpected ACE Music runtime library.");
        // Cover tools are optional. Old installs and existing songs use the same synthesizer.
        var revision = MusicFlashCatalog.SourceRevision + Ggml + Adapter;
        string[] optional = [Transcriber, Tokenizer, Codec];
        var core = files.Where(f => !optional.Contains(f.Path, StringComparer.OrdinalIgnoreCase)).ToArray();
        await RuntimeFileAudit.VerifyAsync(MusicFlashCatalog.RuntimeId, DirectoryPath, revision, core, token);
        foreach (var name in tools)
        {
            if (!names.Contains(name))
                throw new FileNotFoundException("Missing ACE Music cover tool.", name);
            var tool = files.Single(f => f.Path.Equals(name, StringComparison.OrdinalIgnoreCase));
            await RuntimeFileAudit.VerifyAsync(MusicFlashCatalog.RuntimeId, DirectoryPath, revision + name, [tool], token);
        }
    }

    internal static async Task<string> VerifyModelsAsync(string root, CancellationToken token)
    {
        var card = MusicFlashCatalog.Cards(root).Single();
        await RuntimeFileAudit.VerifyAsync(card.ModelArtifactId, card.InstallDirectory, card.Revision,
            card.Files.Select(f => new PinnedTreeFile(f.RelativePath, f.SizeBytes, f.Sha256)).ToArray(), token);
        return card.InstallDirectory;
    }
}
