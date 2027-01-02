using System.Diagnostics;
using System.IO;

namespace AIHub.Services.Reports;

// Only numeric media properties leave this boundary. A job-scoped key keeps retries and
// references repeated in several scenes from adding more rows, even after a restart.
internal static class ReportInputs
{
    internal const int Limit = 128;

    internal static void Attach(ReportLedger ledger, string key, string identity, ReportReference input,
        Func<(int Width, int Height)>? readSize = null)
    {
        if (!ledger.Choice.Flags.HasFlag(ReportFlags.Timings) ||
            !ledger.Jobs.TryGetValue(key, out var job) || !job.Allowed.HasFlag(ReportFlags.Timings) ||
            string.IsNullOrWhiteSpace(identity) || input.Type is not ("image" or "audio" or "video")) return;

        var slot = ReportTransition.LocalKey(key + "\n" + input.Type + "\n" +
            identity.Replace('/', '\\').ToUpperInvariant());
        bool known = job.Inputs.TryGetValue(slot, out var previous);
        if (!known && job.Inputs.Count >= Limit) return;

        int? width = input.Width, height = input.Height;
        if (input.Type == "image" && readSize != null && previous?.Width == null)
        {
            try { (width, height) = readSize(); }
            catch { /* Missing properties are omitted. Never block generation or log a path. */ }
        }
        bool dimensions = input.Type != "audio" && width is > 0 and <= 131072 && height is > 0 and <= 131072;
        job.Inputs[slot] = new(input.Type,
            previous?.Width ?? (dimensions ? width : null),
            previous?.Height ?? (dimensions ? height : null),
            previous?.DurationSec ?? (input.Type != "image" ? ReportProtocol.Seconds(input.DurationSec) : null));
    }
}

internal static partial class ReportEvents
{
    [Conditional("LOPATA_REPORTS")]
    internal static void Audio(string? identity, double? seconds)
    {
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
        if (!string.IsNullOrEmpty(identity)) Inputs((ledger,key) =>
            ReportInputs.Attach(ledger,key,identity,new("audio",DurationSec:seconds)));
#endif
    }

    [Conditional("LOPATA_REPORTS")]
    internal static void Video(string identity, int width, int height, double? seconds)
    {
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
        Inputs((ledger,key) => ReportInputs.Attach(ledger,key,identity,new("video",width,height,seconds)));
#endif
    }

    [Conditional("LOPATA_REPORTS")]
    internal static void Music(MusicAudioTask task, string variation)
    {
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
        if (Current.Value == null || _live?.Accepts(ReportFlags.Timings) != true) return;
        try
        {
            if (task.NeedsSource && task.Source is { } source) Audio(source.Path,source.End-source.Start);
            foreach (var input in MusicAudioInputPolicy.ActiveReferences(task,variation))
                Audio(input.Path,input.End-input.Start);
        }
        catch { /* This hook cannot change the job outcome. */ }
#endif
    }

    [Conditional("LOPATA_REPORTS")]
    internal static void ImageSize(string identity, int width, int height)
    {
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
        Inputs((ledger,key) => ReportInputs.Attach(ledger,key,identity,new("image",width,height)));
#endif
    }

    [Conditional("LOPATA_REPORTS")]
    internal static void Image(string? path, string? identity = null)
    {
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
        if (!string.IsNullOrEmpty(path)) Inputs((ledger,key) =>
            ReportInputs.Attach(ledger,key,identity ?? path,new("image"),() => Size(path)));
#endif
    }

    [Conditional("LOPATA_REPORTS")]
    internal static void Images(IEnumerable<string> paths)
    {
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
        if (Current.Value == null || _live?.Accepts(ReportFlags.Timings) != true) return;
        try
        {
            var selected = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(ReportInputs.Limit).ToArray();
            if (selected.Length > 0) Inputs((ledger,key) =>
            {
                foreach (var path in selected)
                    ReportInputs.Attach(ledger,key,path,new("image"),() => Size(path));
            });
        }
        catch { /* A missing or invalid input is handled by the model's existing validation. */ }
#endif
    }

#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
    private static void Inputs(Action<ReportLedger,string> update)
    {
        if (Current.Value is not string key || _live is not { } center || !center.Accepts(ReportFlags.Timings)) return;
        try { center.Post(ledger => { if (center.Accepts(ReportFlags.Timings)) update(ledger,key); }); }
        catch { /* A report is optional. */ }
    }

    // Only the header of an explicitly used local input. No directory scan, network path,
    // pixel decode, metadata export or external media probe.
    private static (int Width, int Height) Size(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetPathRoot(path) is not { Length: 3 } root ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable)) return default;
        // Check the ancestors in order before touching a descendant behind a junction.
        path = Path.GetFullPath(path);
        for (int end = root.Length; ; end++)
        {
            end = path.IndexOf(Path.DirectorySeparatorChar, end);
            var item = end < 0 ? path : path[..end];
            if ((File.GetAttributes(item) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0) return default;
            if (end < 0) break;
        }
        using var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
        using var codec = SkiaSharp.SKCodec.Create(stream);
        return codec == null ? default : (codec.Info.Width,codec.Info.Height);
    }
#endif
}
