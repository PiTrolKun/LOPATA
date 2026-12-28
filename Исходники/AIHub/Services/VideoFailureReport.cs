using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AIHub.Models;
using AIHub.Services.SongClip;
using AIHub.Services.VideoConverter;

namespace AIHub.Services;

internal sealed class VideoFailureReport : IDisposable
{
    private static readonly AsyncLocal<VideoFailureReport?> Current = new();
    private const int MaxEntries = 24;
    private const int MaxEntryLength = 16_384;
    private static readonly Regex Credentials = new(
        @"(?i)(\b(?:authorization\s*[:=]\s*(?:bearer\s+)?|(?:api[_-]?key|access[_-]?token|password)\s*[:=]\s*)[""']?)[^\s,;""']+|\b(?:hf_|sk-)[a-z0-9_-]{16,}",
        RegexOptions.CultureInvariant);

    private readonly string _kind;
    private readonly string _operation;
    private readonly string? _directory;
    private readonly DateTimeOffset _started = DateTimeOffset.Now;
    private readonly Queue<string> _entries = new();
    // A worker can emit more than MaxEntries between failures. Keep attempt boundaries
    // separate from the tail. Only the controller's technical, text-free records go here.
    private readonly List<string> _attempts = [];
    internal static void Recovery(string entry)
    {
        if (Current.Value is not { } report) return;
        lock (report._entries)
            report._attempts.Add($"[{DateTimeOffset.Now:HH:mm:ss.fff}] {Tail(entry)}");
    }
    private bool _executed;
    private int _handled;
    internal const string SavedPath = "VideoFailureReport.Path";
    private SongClipWriterJournal? _writer;
    internal static SongClipWriterJournal? Writer => Current.Value?._writer;

    internal static void StartWriter(Func<Guid, SongClipWriterJournal> create)
    {
        if (Current.Value is { _kind: SongClipScreenwriter.Kind } report)
            report._writer = create(SongClipWriterJournal.Id(report._operation));
    }

    private VideoFailureReport(string kind, string operation, string? directory)
    { _kind = kind; _operation = operation; _directory = directory; }

    internal static bool Supports(string kind) => VideoGenerationWorkerCrashException.SupportsRetry(kind)
        || kind.StartsWith("video.", StringComparison.Ordinal) || kind is ConversionBatch.Kind or SongClipScreenwriter.Kind;

    internal static VideoFailureReport? Enter(string kind, string operation, string? directory = null)
    {
        if (Current.Value is not null || !Supports(kind)) return null;
        return Current.Value = new(kind, operation, directory);
    }

    internal void MarkStarted() => _executed = true;

    internal static bool IsCapturing => Current.Value is not null;

    internal static void Record(string entry)
    {
        if (Current.Value is not { } report || report._kind == SongClipScreenwriter.Kind || string.IsNullOrWhiteSpace(entry)) return;
        lock (report._entries)
        {
            if (report._entries.Count == MaxEntries) report._entries.Dequeue();
            report._entries.Enqueue($"[{DateTimeOffset.Now:HH:mm:ss.fff}] {Tail(entry)}");
        }
    }

    internal static void RecordHandled(string stage, Exception error)
    {
        if (Current.Value is not { } report) return;
        Interlocked.Increment(ref report._handled);
        Record(stage + Environment.NewLine + error);
    }

    internal async Task SaveAsync(Exception? error = null)
    {
        if (!_executed || error is OperationCanceledException || _kind == SongClipScreenwriter.Kind && error is null ||
            error is BackgroundOperationWaitingException waiting && !VideoGenerationWorkerCrashException.IsWaitingStatus(waiting.Message) ||
            error is null && _handled == 0) return;

        var now = DateTimeOffset.Now;
        var kind = string.Concat(_kind.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        var name = $"LOPATA-video-{kind}-{now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.txt";
        string[] entries;
        lock (_entries) entries = [.. _attempts, .. _entries];
        var body = new StringBuilder()
            .AppendLine($"LOPATA {ApplicationBuildVersion.Value}")
            .AppendLine($"Scenario: {_kind}").AppendLine($"Operation: {_operation}")
            .AppendLine($"Started: {_started:O}").AppendLine($"Failure: {now:O}")
            .AppendLine($"OS: {Environment.OSVersion.VersionString}").AppendLine($"Handled errors: {_handled}")
            .AppendLine(_kind == SongClipScreenwriter.Kind ? _writer?.Failure(error!) ?? error!.GetType().Name
                : error is null ? "Some steps failed." : Tail(error.ToString()))
            .AppendLine().AppendJoin(Environment.NewLine, entries).ToString();
        body = Credentials.Replace(body, "${1}[redacted]");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0) body = body.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        var desktop = _directory ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var fallback = Path.Combine(AppDataPaths.BaseDirectory, "Diagnostics", "Video");
        var path = await TryWriteAsync(desktop, name, body) ? Path.Combine(desktop, name)
            : _directory is null && await TryWriteAsync(fallback, name, body) ? Path.Combine(fallback, name) : "";
        if (error is not null && SongClipRecovery.Supports(_kind)) error.Data[SavedPath] = path;
        if (path.Length == 0) OwnedProcessRegistry.Log("video_failure_report_write_failed", _kind);
    }

    private static string Tail(string value) => value.Length <= MaxEntryLength ? value
        : value[..1024] + Environment.NewLine + "…" + Environment.NewLine + value[^(MaxEntryLength - 1024)..];

    private static async Task<bool> TryWriteAsync(string directory, string name, string body)
    {
        if (directory.Length == 0) return false;
        var path = Path.Combine(directory, name);
        var temporary = path + ".writing";
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(temporary, body, Encoding.UTF8).ConfigureAwait(false);
            File.Move(temporary, path);
            OwnedProcessRegistry.Log("video_failure_report_saved", "Video", detail: path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    public void Dispose() => Current.Value = null;
}
