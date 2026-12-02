using System.IO;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed class ImageGenerationNativeFiles : IDisposable
{
    internal const string InputUnreadable = "Generation.NativeInputUnreadable";
    internal const string PathTooLong = "Generation.NativePathTooLong";
    private const int Win32PathLimit = 260;

    private string? _directory;
    private readonly string _originalOutput;
    internal ImageGenerationRequest Request { get; private set; }
    internal string Prompt { get; private set; }
    internal string Output { get; private set; }

    private ImageGenerationNativeFiles(ImageGenerationRequest request, string prompt, string output)
    {
        Request = request;
        Prompt = prompt;
        Output = _originalOutput = output;
    }

    internal static bool IsFileFailure(string? reason) => reason is InputUnreadable or PathTooLong;

    internal static bool ReportsUnreadableImage(string log) => log.Split('\n').Any(line =>
        line.Contains("[E] load image from ", StringComparison.OrdinalIgnoreCase) &&
        line.Contains(" failed", StringComparison.OrdinalIgnoreCase));

    internal static async Task<ImageGenerationNativeFiles> PrepareAsync(ImageGenerationRequest request, string prompt,
        string output, CancellationToken token)
    {
        var files = new ImageGenerationNativeFiles(request, prompt, output);
        try
        {
            files.Prompt = await files.StageInputAsync(prompt, "prompt.txt", token);
            var references = request.ReferenceImages;
            for (var index = 0; index < references.Length; ++index)
            {
                var original = request.ReferenceImages[index];
                if (!NeedsStaging(original)) continue;
                if (ReferenceEquals(references, request.ReferenceImages)) references = (string[])references.Clone();
                references[index] = await files.StageInputAsync(original, $"ref-{index}" + Path.GetExtension(original), token);
            }

            var initialization = request.Initialization;
            if (initialization is not null && NeedsStaging(initialization.ImagePath))
            {
                SafeUpdatePath.RejectLinks(initialization.ImagePath);
                var path = await files.StageInputAsync(initialization.ImagePath, "init" + Path.GetExtension(initialization.ImagePath), token);
                initialization = initialization with { ImagePath = path };
            }

            if (NeedsStaging(output)) files.Output = files.TemporaryPath("output.png");
            files.Request = request with { ReferenceImages = references, Initialization = initialization };
            return files;
        }
        catch
        {
            files.Dispose();
            throw;
        }
    }

    internal void PublishOutput(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Output == _originalOutput || !File.Exists(Output)) return;
        SafeUpdatePath.RejectLinks(_originalOutput);
        File.Move(Output, _originalOutput, overwrite: true);
    }

    private static bool NeedsStaging(string path) => Path.GetFullPath(path).Length >= Win32PathLimit;

    private async Task<string> StageInputAsync(string original, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!NeedsStaging(original)) return original;
        var path = TemporaryPath(name);
        try
        {
            using var source = File.OpenRead(original);
            using var copy = File.Create(path);
            await source.CopyToAsync(copy, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new BackgroundOperationFailedException(InputUnreadable, error);
        }
        return path;
    }

    private string TemporaryPath(string name)
    {
        _directory ??= Directory.CreateTempSubdirectory("lopata-sd-").FullName;
        var path = Path.Combine(_directory, name);
        if (NeedsStaging(path)) throw new BackgroundOperationFailedException(PathTooLong);
        return path;
    }

    public void Dispose()
    {
        if (_directory is null) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory)) File.Delete(file);
            Directory.Delete(_directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
