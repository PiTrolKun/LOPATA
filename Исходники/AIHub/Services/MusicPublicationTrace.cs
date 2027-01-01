using System.Diagnostics;
using System.IO;

namespace AIHub.Services;

/// <summary>Correlates publication steps with owned codec processes without recording project text or paths.</summary>
internal sealed class MusicPublicationTrace : IDisposable
{
    private static readonly AsyncLocal<MusicPublicationTrace?> Active = new();
    private readonly MusicPublicationTrace? _previous = Active.Value;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private readonly string _key;
    private readonly string _output;
    private string _step = "wav_checkpoint";

    private MusicPublicationTrace(MusicGenerationJob job, int variant)
    {
        _key = $"job={job.Id} variant={variant}";
        _output = job.OutputFolder;
        Active.Value = this;
    }

    internal static MusicPublicationTrace Begin(MusicGenerationJob job, MusicGenerationVariant variant, int index)
    {
        var trace = new MusicPublicationTrace(job, index);
        trace.Write("music_publication_begin", $"format={job.Output?.Format ?? MusicAudioFormat.Wav} " +
            $"additional={job.Output?.AdditionalFormat} separate={job.SeparateTracks} seconds={variant.DurationSeconds} " +
            $"runtime={job.RuntimeRevision} codec={MusicAudioRuntime.Revision} free_bytes={trace.FreeSpace()}");
        return trace;
    }

    internal static void Step(string step)
    {
        if (Active.Value is not { } trace) return;
        trace._step = step;
        trace.Write("music_publication_step");
    }

    internal static void Codec(bool probe, int pid, string status) =>
        Active.Value?.Write("music_publication_process", $"tool={(probe ? "ffprobe" : "ffmpeg")} {status}", pid);

    internal static void Failed(Exception error)
    {
        if (Active.Value is not { } trace) return;
        var cause = error.GetBaseException();
        trace.Write(error is OperationCanceledException ? "music_publication_cancelled" : "music_publication_failed",
            $"error={cause.GetType().Name} hr={cause.HResult:X8} free_bytes={trace.FreeSpace()}");
    }

    private long FreeSpace()
    {
        try {
            var root = Path.GetPathRoot(_output);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return -1;
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Fixed ? drive.AvailableFreeSpace : -1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return -1; }
    }

    private void Write(string kind, string detail = "", int? pid = null) =>
        OwnedProcessRegistry.Log(kind, "Music.Audio", pid,
            $"{_key} stage={_step} ms={_elapsed.ElapsedMilliseconds} working_set={Environment.WorkingSet} {detail}");

    public void Dispose() => Active.Value = _previous;
}
