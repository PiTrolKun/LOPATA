using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using AIHub.Services.VideoEditor;

namespace AIHub.Services.PhotoNarrator;

internal sealed class PhotoNarratorComponentsRequiredException() : IOException("PhotoNarrator.ComponentsRequired");

internal static class PhotoNarratorRuntime
{
    internal const string FaceId = "model.photo-narrator.face-landmarker";
    internal const string FaceRevision = "float16-1";
    private const string FaceFile = "face_landmarker.task";
    private const string FaceHash = "64184e229b263107bc2b804c6625db1341ff2bb731874b0bcc2fe6544e0bc9ff";
    private const int FaceBytes = 3758596;
    internal static ComponentCatalogEntry Face { get; } = new()
    {
        Id = FaceId, Name = "Google MediaPipe Face Landmarker", Version = FaceRevision,
        Description = "Local detection of mouth and eyelid landmarks in still images.",
        DeliveryKind = ComponentDeliveryKinds.File, FileName = FaceFile,
        DownloadUrl = "https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task",
        Sha256 = FaceHash, InstalledSizeBytes = FaceBytes, DownloadSizeBytes = FaceBytes,
        HealthCheckRelativePath = FaceFile, License = "Apache-2.0", LicenseIds = [FaceId],
        Source = "https://ai.google.dev/edge/mediapipe/solutions/vision/face_landmarker"
    };

    internal static string Ffmpeg => Path.Combine(VideoRuntime.DirectoryPath, "ffmpeg.exe");
    internal static string FacePath(ComponentManager manager) => Path.Combine(manager.GetInstallDirectory(Face), FaceFile);

    internal static async Task PrepareImagesAsync(bool download, CancellationToken token,
        IProgress<ManagedModelDownloadProgress>? progress = null)
    {
        if (!await LayerRasterRuntime.PrepareAsync(download, progress, token, portrait: true))
            throw new PhotoNarratorComponentsRequiredException();
        var manager = new ComponentManager();
        await ComponentLicenseGate.EnsureAsync(FaceId, token);
        var faceProgress = progress is null ? null : new Progress<ComponentDownloadProgress>(item =>
            progress.Report(new(FaceId, FaceFile, item.DownloadedBytes, item.TotalBytes, item.BytesPerSecond, item.Stage)));
        if (download && !File.Exists(FacePath(manager)))
            await manager.DownloadAndInstallAsync(FaceId, faceProgress, token);
        if (!File.Exists(FacePath(manager)))
            throw new PhotoNarratorComponentsRequiredException();
        try { await VerifyModelAsync(manager, token); }
        catch (Exception error) when (download && error is IOException or InvalidDataException)
        {
            await manager.DownloadAndInstallAsync(FaceId, faceProgress, token, forceReinstall: true);
            await VerifyModelAsync(manager, token);
        }
    }

    private static Task VerifyModelAsync(ComponentManager manager, CancellationToken token) =>
        RuntimeFileAudit.VerifyAsync(FaceId, manager.GetInstallDirectory(Face), FaceRevision,
            [new(FaceFile, FaceBytes, FaceHash)], token);

    internal static async Task InstallAsync(CancellationToken token)
    {
        await PrepareImagesAsync(true, token);
        await MusicStemsCatalog.PrepareAsync(true, null, token, verifyPython: false);
    }

    internal static async Task<JsonElement> CallAsync(string folder, object request,
        Action<string> log, CancellationToken token)
    {
        var work = Directory.CreateDirectory(Path.Combine(folder, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            foreach (var name in new[] { "worker.py", "composition.py", "markings.py", "motion.py", "portrait.py" })
            {
                using var source = typeof(PhotoNarratorRuntime).Assembly.GetManifestResourceStream("AIHub.PhotoNarrator." + name)
                    ?? throw new InvalidDataException("PhotoNarrator.WorkerMissing");
                await using var target = File.Create(Path.Combine(work, name));
                await source.CopyToAsync(target, token);
            }
            var file = Path.Combine(work, "job.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(request), token);
            var result = await MusicLyricsWorkerProcess.RunAsync(LayerRasterRuntime.PortraitPython,
                Path.Combine(work, "worker.py"), file, log, token, "PhotoNarrator.Worker", TimeSpan.FromHours(2));
            if (result.ExitCode != 0)
                throw new IOException("Photo narrator worker failed: " + result.Error);
            using var receipt = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(work, "job.result.json"), token));
            return receipt.RootElement.Clone();
        }
        finally { Clean(work); }
    }

    internal static void Clean(string path)
    {
        try { Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
