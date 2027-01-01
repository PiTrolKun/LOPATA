using System.IO;
using System.Text;
using System.Text.Json;
using static AIHub.Services.Diagnostics.StandRecipe;

namespace AIHub.Services.Diagnostics;

internal sealed partial class StandJournal
{
    // A snapshot can outlive a power loss or a change to the live recipe.
    // Carry only the exact manifest/inventory originally written for this run.
    private readonly Dictionary<string, string> _staticFiles = new();

    private static byte[] Inventory(string folder, Envelope data)
    {
        const string name = "environment.json";
        if (!data.Complete && !data.Files.ContainsKey(name))
            return "{\"missing\":\"interrupted\"}"u8.ToArray();
        var value = Read(folder, name);
        if (!data.Complete && data.Files[name] != Hash(value))
            return "{\"missing\":\"changed-after-interruption\"}"u8.ToArray();
        return value;
    }

    private static bool SafeKey(string? key) => key is null || key.Length is > 0 and <= 96 &&
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static void VerifyEvent(Entry e, Envelope data, int seq, Dictionary<string, string[]> plan)
    {
        if (e.Seq != seq || e.RunId != data.RunId || e.Ms < 0 || e.Attempt < 1 ||
            e.AttemptId != $"{data.RunId}-{e.Code}-{e.Attempt}" || e.Code == null ||
            !(e.Code == data.Code && (e.Step == null || e.Status == "metric" && plan.Values.Any(s => s.Contains(e.Step))) ||
                plan.TryGetValue(e.Code, out var steps) && (e.Step == null || steps.Contains(e.Step))) ||
            !SafeKey(e.Key) ||
            e.Status is not ("started" or "passed" or "retry" or "metric" or "sha256" or "failed"
                or "cancelled" or "mismatch" or "cleanup" or "finished") ||
            (e.Status is "metric" or "cleanup") != e.Value.HasValue ||
            (e.Status == "sha256") != (e.Sha256 != null) ||
            e.Sha256 != null && (e.Sha256.Length != 64 || !e.Sha256.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException();
    }

    private static byte[] ValidatedEvents(byte[] raw, Envelope data, JsonElement meta, List<Entry> entries)
    {
        var plan = meta.GetProperty("cases").EnumerateArray().ToDictionary(c => c.GetProperty("code").GetString()!,
            c => c.GetProperty("steps").EnumerateArray().Select(s => s.GetString()!).ToArray());
        if (!data.Complete) raw = raw[..(Array.LastIndexOf(raw, (byte)10) + 1)];
        using var buffer = new MemoryStream();
        foreach (var line in Encoding.UTF8.GetString(raw).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var e = JsonSerializer.Deserialize<Entry>(line, Json) ?? throw new InvalidDataException();
            VerifyEvent(e, data, entries.Count + 1, plan);
            entries.Add(e);
            if (!data.Complete)
            {
                JsonSerializer.Serialize(buffer, e, Json);
                buffer.WriteByte(10);
            }
        }
        return data.Complete ? raw : buffer.ToArray();
    }
}
