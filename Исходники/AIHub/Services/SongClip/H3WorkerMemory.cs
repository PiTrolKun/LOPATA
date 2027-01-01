using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

// Keep measured bytes distinct from rounded amounts printed by PyTorch. Never
// copy the exception, paths, prompts or arbitrary worker fields into recovery.
internal sealed partial class H3WorkerMemory
{
    internal static long? Count(JsonElement value, string key) =>
        value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number
        && item.TryGetInt64(out var n) && n >= 0 ? n : null;

    internal static bool? Flag(JsonElement value, string key) =>
        value.TryGetProperty(key, out var item) && item.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? item.GetBoolean() : null;

    internal static object Sol(JsonElement value) => new
    {
        index = Count(value, "index"), passIndex = Count(value, "passIndex"),
        step = Count(value, "step"), evaluation = Count(value, "evaluation"), block = Count(value, "block"),
        tokens = Count(value, "tokens"), solHeadsPerGroup = Count(value, "solHeadsPerGroup"),
        rows = Count(value, "rows"), free = Count(value, "free"), allocated = Count(value, "allocated"),
        reserved = Count(value, "reserved"), peak = Count(value, "peak"), limit = Count(value, "limit"),
        requested = Count(value, "requested"), hostFree = Count(value, "hostFree"),
        hostRequired = Count(value, "hostRequired"), retryHeadsPerGroup = Count(value, "retryHeadsPerGroup"),
        retryBlocker = value.TryGetProperty("retryBlocker", out var reason) && reason.ValueKind == JsonValueKind.String
            && reason.GetString() is "minimum-group" or "already-retried" or "host-pressure" or "host-unavailable"
                or "unsupported-layout" or "unchanged-group" ? reason.GetString() : null
    };

    internal long? Requested { get; }
    internal long? Allocated { get; }
    internal long? Reserved { get; }
    internal long? Free { get; }
    internal long? Limit { get; }
    internal long? Peak { get; }
    internal long? Capacity { get; }
    internal long? ReservedUnused { get; }
    internal bool? RetryPossible { get; private set; }

    // Require a strictly smaller supported head group. Reducing the MLP row count
    // alone does not reduce a SOL allocation. Older non-SOL events keep their policy.
    internal int? FirstSolRetry(JsonElement item, int? scene, bool retry)
    {
        if (!retry && RetryPossible == true && scene is > 0 && Count(item, "index") == scene
            && Count(item, "passIndex") == 1 && Count(item, "tokens") is > 0 and <= int.MaxValue
            && Count(item, "solHeadsPerGroup") is 28 or 56 && Count(item, "retryHeadsPerGroup") == 14
            && Count(item, "hostRequired") is long required && required > 0 && Count(item, "hostFree") >= required)
            return item.GetProperty("tokens").GetInt32();
        RetryPossible = false;
        return null;
    }
    internal Dictionary<string, string> FromMessage { get; } = [];
    internal List<string> Approximate { get; } = [];
    internal Dictionary<string, string> Missing { get; } = [];

    // Capture only known unit-bearing values. "Reserved but unallocated" is
    // neither the allocator's total reservation nor a contiguous free buffer.
    [GeneratedRegex(@"(?<![0-9.])(?<number>[0-9]{1,19}(?:\.[0-9]{1,9})?) (?<unit>[KMGT]iB|bytes?)\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex Amount();

    internal H3WorkerMemory(JsonElement value, string? message)
    {
        var text = message is { Length: > 4096 } ? message[..4096] : message ?? "";
        var cuda = text.Contains("CUDA out of memory", StringComparison.OrdinalIgnoreCase);
        if (value.TryGetProperty("requested", out var item) && item.ValueKind == JsonValueKind.String
            && item.GetString() is { Length: <= 32 } raw && Amount().Match(raw) is { Success: true } match
            && match.Length == raw.Length)
            FromMessage["requested"] = raw;
        if (cuda)
        {
            foreach (Match amount in Amount().Matches(text))
            {
                var before = text.AsSpan(0, amount.Index);
                var after = text.AsSpan(amount.Index + amount.Length);
                string? field = before.EndsWith("Tried to allocate ", StringComparison.Ordinal) ? "requested"
                    : before.EndsWith("total capacity of ", StringComparison.Ordinal) ? "capacity"
                    : after.StartsWith(" is free", StringComparison.Ordinal) ? "free"
                    : after.StartsWith(" is allocated by PyTorch", StringComparison.Ordinal) ? "allocated"
                    : after.StartsWith(" is reserved by PyTorch but unallocated", StringComparison.Ordinal) ? "reservedUnused"
                    : null;
                if (field is not null) FromMessage.TryAdd(field, amount.Value);
            }
        }

        long? Read(string key, bool optional = false)
        {
            if (Count(value, key) is long measured) return measured;
            if (FromMessage.TryGetValue(key, out var amount))
            {
                var parts = Amount().Match(amount);
                var power = parts.Groups["unit"].Value switch
                {
                    "KiB" => 10, "MiB" => 20, "GiB" => 30, "TiB" => 40, _ => 0
                };
                if (decimal.TryParse(parts.Groups["number"].Value, NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var n) && n <= (decimal)long.MaxValue / (1L << power))
                {
                    if (power > 0) Approximate.Add(key);
                    return (long)decimal.Round(n * (1L << power));
                }
            }
            if (optional) return null;
            Missing[key] = value.TryGetProperty(key, out var field) && field.ValueKind != JsonValueKind.Null
                ? "invalid-value" : "not-reported";
            return null;
        }

        Requested = Read("requested");
        Allocated = Read("allocated");
        Reserved = Read("reserved");
        Free = Read("free");
        Limit = Read("limit");
        Peak = Read("peak");
        Capacity = Read("capacity", optional: true);
        ReservedUnused = Read("reservedUnused", optional: true);
        RetryPossible = Flag(value, "retryPossible");
    }
}
