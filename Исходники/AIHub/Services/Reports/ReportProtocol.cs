using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AIHub.Services.Reports;

[Flags]
internal enum ReportFlags { None=0, General=1, Hardware=2, Usage=4, Performance=8, Errors=16, Timings=32, Basic=31, All=63 }
internal enum ReportActivity
{
    Idle, Collecting, Sending, Waiting, Offline, Delivered, Retry, Invalid, Conflict, Error,
    Checking, Ready, Disabled, Timeout, Unavailable, Expired, Overflow
}
internal sealed record ReportChoice(bool Decided, ReportFlags Flags, string Alias, string? InstallId);
internal sealed record ReportHistory(DateTimeOffset Date, ReportFlags Flags, ReportActivity Result);
internal sealed record ReportGeneral(string Version, string Os, string Lang, string InstallId);
internal sealed record ReportHardware(string? Cpu, string? Gpu, int? RamGiB, int? VramGiB);
internal sealed record ReportReference(string Type,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? Width = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? Height = null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] double? DurationSec = null);
internal sealed record ReportTiming(string Scenario, double ActiveSec, bool HadPause, ReportReference[] References);
internal sealed record ReportMetric(string Tool, string Engine, string Mode, string Output, string Result,
    int Jobs, double ActiveSec, [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] double? ClipSec);
internal sealed record ReportIssue(string Tool, string Stage, string Code, string Recovery, int Count = 1);

// Only these DTOs go on the wire. The local journal, its keys, and all application objects stay local.
internal sealed class ReportBatch
{
    public string PacketId { get; set; } = Guid.NewGuid().ToString("N");
    public DateOnly Day { get; set; }
    public string Version { get; set; } = "";
    public string Alias { get; set; } = "";
    public ReportGeneral? General { get; set; }
    public ReportHardware? Hardware { get; set; }
    public Dictionary<string,int> Usage { get; set; } = [];
    public List<ReportMetric> Performance { get; set; } = [];
    public List<ReportIssue> Errors { get; set; } = [];
    public List<ReportTiming> Timings { get; set; } = [];

    internal ReportFlags Flags =>
        (General is null ? 0 : ReportFlags.General) | (Hardware is null ? 0 : ReportFlags.Hardware) |
        (Usage.Count == 0 ? 0 : ReportFlags.Usage) | (Performance.Count == 0 ? 0 : ReportFlags.Performance) |
        (Errors.Count == 0 ? 0 : ReportFlags.Errors) | (Timings.Count == 0 ? 0 : ReportFlags.Timings);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict
    };
    internal const int Limit = 32768;
    internal string Body()
    {
        var data = new Dictionary<string,object> { ["schema"]=2, ["packetId"]=PacketId, ["day"]=Day };
        if (Alias.Length != 0) data["alias"] = Alias;
        if (General != null) data["general"] = General;
        if (Hardware != null) data["hardware"] = Hardware;
        if (Usage.Count != 0) data["usage"] = Usage;
        if (Performance.Count != 0) data["performance"] = Performance;
        if (Errors.Count != 0) data["errors"] = Errors;
        if (Timings.Count != 0) data["timings"] = Timings;
        return JsonSerializer.Serialize(data, Json);
    }

    // Split before adding a row. A single row is bounded (at most 128 numeric references).
    internal bool Full => Timings.Count >= 256 || Performance.Count >= 256 || Errors.Count >= 256
        || Encoding.UTF8.GetByteCount(Body()) > Limit - 12800;

    internal void Add(ReportIssue issue)
    {
        int i = Errors.FindIndex(x => x with { Count=1 } == issue && x.Count < 1_000_000);
        if (i < 0) Errors.Add(issue);
        else Errors[i] = issue with { Count = Errors[i].Count + 1 };
    }
    internal void Add(ReportMetric metric)
    {
        int i = Performance.FindIndex(x => x.Tool == metric.Tool && x.Engine == metric.Engine && x.Mode == metric.Mode
            && x.Output == metric.Output && x.Result == metric.Result && x.Jobs < 1_000_000
            && x.ActiveSec + metric.ActiveSec <= 31536000 && x.ClipSec.HasValue == metric.ClipSec.HasValue
            && (x.ClipSec ?? 0) + (metric.ClipSec ?? 0) <= 31536000);
        if (i < 0) { Performance.Add(metric); return; }
        var previous = Performance[i];
        Performance[i] = metric with { Jobs = previous.Jobs + 1, ActiveSec = Math.Round(previous.ActiveSec + metric.ActiveSec, 3),
            ClipSec = metric.ClipSec is double clip ? Math.Round(clip + previous.ClipSec!.Value, 3) : null };
    }
}

internal static class ReportProtocol
{
    internal static string Ping(string id) => JsonSerializer.Serialize(new { schema=2, type="ping", packetId=id });
    internal static ReportActivity Reply(string reply, string id, bool ping)
    {
        try
        {
            using var doc = JsonDocument.Parse(reply);
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty("ok",out var ok)) return ReportActivity.Unavailable;
            int fields = obj.EnumerateObject().Count();
            if (ok.ValueKind == JsonValueKind.False && fields == 2 && obj.TryGetProperty("error",out var error))
                return error.GetString() switch
                {
                    "invalid" => ReportActivity.Invalid, "conflict" => ReportActivity.Conflict,
                    "disabled" => ReportActivity.Disabled, "retry" => ReportActivity.Retry, _ => ReportActivity.Unavailable
                };
            if (ok.ValueKind != JsonValueKind.True || !obj.TryGetProperty("id",out var value) || value.GetString() != id)
                return ReportActivity.Unavailable;
            if (!ping && fields == 2) return ReportActivity.Delivered;
            if (ping && fields == 3 && obj.TryGetProperty("ready",out var ready))
                return ready.GetBoolean() ? ReportActivity.Ready : ReportActivity.Disabled;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return ReportActivity.Unavailable;
    }
    internal static double? Seconds(double? n) => n is >= .001 and <= 31536000 ? Math.Round(n.Value,3) : null;
    internal static string? Chip(string? name)
    {
        if (name is null || name.Length is < 3 or > 100) return null;
        return Regex.IsMatch(name, @"\A(?:(?:[0-9]{1,2})(?:th|st|nd|rd) Gen )?(?:AMD|Intel|NVIDIA|Qualcomm|Snapdragon|Apple|ARM|Radeon|GeForce|Microsoft Basic)\b[A-Za-z0-9 ./()@+_-]*\z", RegexOptions.CultureInvariant)
            ? name : null;
    }
}
