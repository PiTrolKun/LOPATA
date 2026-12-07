using System.Diagnostics;

namespace AIHub.Services;

internal sealed record NetworkMeterReading(long SampledAt, double? ReceiveRate, double? SendRate, bool TransportMeasured,
    long ReceiveAt = 0, long SendAt = 0)
{
    internal static NetworkMeterReading Empty { get; } = new(0, null, null, false);
    internal long LastActivityAt => Math.Max(ReceiveAt, SendAt);

    internal static double? Rate(long bytes, double seconds, bool transportMeasured) =>
        seconds > 0 && (bytes > 0 || bytes == 0 && transportMeasured) ? bytes / seconds : null;

    internal static bool IsRecent(long timestamp) => timestamp > 0 && Stopwatch.GetElapsedTime(timestamp) <= TimeSpan.FromSeconds(2.5);
}
