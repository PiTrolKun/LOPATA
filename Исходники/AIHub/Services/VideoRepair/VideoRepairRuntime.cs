using System.IO;
using System.Text.Json;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VideoRepair;

internal sealed record VideoRepairEdit(string Video, string? Mask, string? Reference, string Prompt, int Seed,
    string Destination, bool Detail = false, bool Expression = false);
internal sealed record VideoRepairPortrait(string Portrait, string Face);
internal sealed record VideoRepairReceipt(int Frames, int Width, int Height, int Seed, string Prompt);

internal sealed class VideoRepairRuntime(VideoH3Environment environment, bool lite, VideoRepairPortrait? portrait = null)
    : VideoRepairMedia(environment.Libraries)
{
    internal override string Python => environment.Python.Python;
    internal OutputModelUse[] Models { get; } = VideoRepairCatalog.Models(environment, lite, portrait is not null);
    private string ModelId => lite ? VideoH3LiteCatalog.ModelId : VideoH3Catalog.ModelId;

    internal string Request(VideoRepairEdit edit, string workDirectory)
    {
        if (edit.Seed < 0 || string.IsNullOrWhiteSpace(edit.Prompt)) throw new ArgumentException(nameof(edit));
        if (edit.Expression != (portrait is not null) || edit.Expression && !edit.Detail)
            throw new InvalidOperationException("PhotoNarrator.ComponentsRequired");
        var destination = Path.GetFullPath(edit.Destination);
        if (File.Exists(destination) || Directory.Exists(destination)) throw new IOException("VideoRepair.ProjectChanged");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(workDirectory, name)).FullName;
        static string Input(string path) => File.Exists(path) ? Path.GetFullPath(path) : throw new FileNotFoundException(path);
        return JsonSerializer.Serialize(new
        {
            Id = Guid.NewGuid().ToString("N"), ModelId, Ffmpeg,
            Input = Folder("input"), Output = Folder("output"), Temp = Folder("temp"),
            Environment = new { Libraries, environment.Comfy, environment.Timeline, environment.ClipProj, environment.Python.Device, Cv,
                Portrait = portrait?.Portrait, Face = portrait?.Face },
            ModelFolders = VideoRepairCatalog.Folders(environment, lite), Models = VideoH3Profile.Models(lite),
            Provenance = new OutputProvenance { Scenario = "video_repair", CreatedUtc = DateTimeOffset.UtcNow,
                Models = Models, ModelHistory = "recorded-inference" },
            Edit = new
            {
                Video = Input(edit.Video), Mask = string.IsNullOrEmpty(edit.Mask) ? null : Input(edit.Mask),
                Reference = string.IsNullOrEmpty(edit.Reference) ? null : Input(edit.Reference),
                edit.Prompt, edit.Seed, edit.Detail, edit.Expression, Destination = destination,
                ControlNet = VideoRepairCatalog.ControlPath(environment.Cards)
            }
        });
    }

    internal async Task<VideoRepairReceipt> GenerateAsync(VideoRepairEdit edit, string workDirectory, Action<string> log,
        Action<int, int> progress, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        await VideoRepairCatalog.VerifyToolsAsync(true, token, log);
        var folder = Path.Combine(Path.GetFullPath(workDirectory), Guid.NewGuid().ToString("N"));
        var requestPath = Path.Combine(folder, "request.json");
        try { return await RunAsync(edit, folder, requestPath, log, progress, token); }
        finally
        {
            try
            {
                File.Delete(requestPath);
                foreach (var name in new[] { "input", "output", "temp" })
                {
                    var directory = Path.Combine(folder, name);
                    if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                        Directory.Delete(directory);
                }
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log(ex.Message); }
        }
    }

    internal static System.Diagnostics.ProcessStartInfo WorkerInfo(string python, string folder, string requestPath)
    {
        var info = StartInfo(python);
        var script = VideoRepairCatalog.Script("worker.py");
        if (folder.Length < 248)
        {
            info.WorkingDirectory = folder;
            ManagedPythonLaunch.ScriptArguments(info, [script, "--request", requestPath], extendedImportRoot: VideoH3Runtime.RuntimeRoot);
            return info;
        }
        // CreateProcessW rejects a working directory beyond MAX_PATH, even
        // with a long-path prefix. Change to the private job folder in Python.
        info.WorkingDirectory = Environment.SystemDirectory;
        ManagedPythonLaunch.ScriptArguments(info, ["-c", """
            import runpy
            os.chdir(sys.argv[1])
            sys.argv=sys.argv[2:]
            runpy.run_path(sys.argv[0],run_name='__main__')
            """, folder, script, "--request", requestPath],
            extendedImportRoot: VideoH3Runtime.RuntimeRoot);
        return info;
    }

    private async Task<VideoRepairReceipt> RunAsync(VideoRepairEdit edit, string folder, string requestPath,
        Action<string> log, Action<int, int> progress, CancellationToken token)
    {
        await File.WriteAllTextAsync(requestPath, Request(edit, folder), token);
        var info = WorkerInfo(Python, folder, requestPath);
        VideoRepairReceipt? done = null;
        string? failure = null;
        void Read(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            using var json = JsonDocument.Parse(line);
            var message = json.RootElement;
            switch (message.GetProperty("event").GetString())
            {
                case "done":
                    if (done is not null) throw new InvalidDataException("VideoEditor.RuntimeFailed");
                    done = new(message.GetProperty("frames").GetInt32(), message.GetProperty("width").GetInt32(),
                        message.GetProperty("height").GetInt32(), message.GetProperty("seed").GetInt32(),
                        message.GetProperty("prompt").GetString() ?? "");
                    break;
                case "error":
                    failure = message.GetProperty("text").GetString() ?? "VideoEditor.RuntimeFailed";
                    log(failure);
                    break;
                case "progress":
                    progress(message.GetProperty("value").GetInt32(), message.GetProperty("total").GetInt32());
                    break;
                default: log(line); break;
            }
        }
        async Task Validate()
        {
            if (failure is not null) throw new IOException(failure);
            if (done is null || done.Seed != edit.Seed || done.Frames is < 1 or > 243 || done.Width < 1 || done.Height < 1
                || !File.Exists(edit.Destination) || new FileInfo(edit.Destination).Length == 0)
                throw new InvalidDataException("VideoEditor.RuntimeFailed");
            using var probe = await VideoRuntime.ProbeAsync(edit.Destination, token);
            ValidateOutput(probe.RootElement, done);
        }
        await RunWorkerAsync(info, Read, log, token, environment.Python, ModelId, Validate, () => failure);
        return done!;
    }

    internal static void ValidateOutput(JsonElement probe, VideoRepairReceipt receipt)
    {
        var streams = probe.GetProperty("streams");
        if (streams.GetArrayLength() != 1 || streams[0].GetProperty("codec_name").GetString() != "h264"
            || streams[0].GetProperty("width").GetInt32() != receipt.Width
            || streams[0].GetProperty("height").GetInt32() != receipt.Height
            || streams[0].GetProperty("avg_frame_rate").GetString() != "24/1"
            || !int.TryParse(streams[0].GetProperty("nb_frames").GetString(), out var frames) || frames != receipt.Frames)
            throw new InvalidDataException("VideoEditor.RuntimeFailed");
    }
}
