using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using static AIHub.Services.Diagnostics.StandRecipe;

namespace AIHub.Services.Diagnostics;

internal sealed partial class StandJournal
{
    private static byte[] Read(string folder, string name, long maxBytes = 2_000_000)
    {
        var path = Path.Combine(folder, name);
        Lopata.Updates.SafeUpdatePath.RejectLinks(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > maxBytes) throw new InvalidDataException();
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static Envelope Header(string folder)
    {
        var data = JsonSerializer.Deserialize<Envelope>(Read(folder, "result.json"), Json);
        if (data is not { SchemaVersion: 1, Demo: false } || data.RunId != Path.GetFileName(folder) ||
            !Guid.TryParseExact(data.RunId, "N", out _) || string.IsNullOrEmpty(data.Code) ||
            data.Code.Length > 40 || !data.Code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '@') ||
            data.Status is not ("passed" or "failed" or "mismatch" or "cancelled" or "interrupted") ||
            data.Complete == (data.Status == "interrupted") || data.Files is null || !SafeKey(data.Step) ||
            !SafeKey(data.Reason) || data.Comparison is not ("matched" or "mismatch" or "unverified")) throw new InvalidDataException();
        return data;
    }

    internal static IReadOnlyList<StandResult> ReadHistory(string store)
    {
        var list = new List<StandResult>();
        if (Directory.Exists(store))
        foreach (var folder in Directory.EnumerateDirectories(store).Where(d => Guid.TryParseExact(Path.GetFileName(d), "N", out _)))
        {
            try
            {
                var data = Header(folder);
                if (!data.Complete)
                {
                    // A running task still owns the write handle.
                    using var closed = File.Open(Path.Combine(folder, "events.jsonl"), FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                list.Add(data.ToResult());
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or JsonException or InvalidOperationException or ArgumentException) { }
        }
        return list.OrderByDescending(r => r.StartedUtc).ToArray();
    }

    private static string Summary(Envelope data)
    {
        var status = data.Status switch
        {
            "passed" => "Все этапы пройдены", "mismatch" => "Условия расходятся с заданием",
            "failed" => "Обнаружена ошибка", "cancelled" => "Проверка отменена",
            _ => "Прогон оборвался. Причина неизвестна"
        };
        var comparison = data.Comparison switch
        {
            "matched" => "Задание и проверенные параметры совпали со стендом", "mismatch" => "Условия различаются",
            _ => "Нет подтверждённого сравнения со стендом"
        };
        var steps = data.Checks.Count(x => x.Actual == "passed");
        var result = $"{data.Code}   {data.StartedUtc:u}\n{status}. {comparison}.\nПройдено этапов {steps} из {data.Checks.Length}.\n";
        if (data.FirstErrorEvent is int seq) result += $"Первое отклонение — событие {seq}, {data.Step} ({data.Reason}).\n";
        if (!data.Complete) result += $"Последний отмеченный этап — {data.Step}. Он не доказывает причину остановки.\n";
        foreach (var check in data.Checks.Where(c => c.Actual != "passed"))
            result += $"{check.Code} · {check.Step} — {check.Actual}\n";
        return result;
    }

    private static Dictionary<string, byte[]> Content(string folder, Envelope data, out Envelope saved)
    {
        var manifest = Read(folder, "manifest.json");
        using var meta = JsonDocument.Parse(manifest);
        if (meta.RootElement.GetProperty("jobHash").GetString() != data.JobHash ||
            meta.RootElement.GetProperty("code").GetString() != data.Code) throw new InvalidDataException();
        if (!data.Complete && (!data.Files.TryGetValue("manifest.json", out var pin) || pin != Hash(manifest)))
            throw new InvalidDataException();
        var entries = new List<Entry>();
        var events = ValidatedEvents(Read(folder, "events.jsonl", 32_000_000), data, meta.RootElement, entries);
        var checks = Checks(manifest, entries, data.Complete);
        if (data.Complete && (entries.LastOrDefault()?.Status != "finished" || entries[^1].Key != data.Status ||
            data.Status == "passed" && (checks.Length == 0 || checks.Any(c => c.Actual != "passed")) ||
            data.FirstErrorEvent is int seq && (seq < 1 || seq > entries.Count || entries[seq - 1].Key != data.Reason)))
            throw new InvalidDataException();
        var referenceId = meta.RootElement.TryGetProperty("reference", out var reference) &&
            reference.ValueKind == JsonValueKind.Object ? reference.GetProperty("runId").GetString() : null;
        if (referenceId != null && !Guid.TryParseExact(referenceId, "N", out _)) throw new InvalidDataException();
        saved = data with { Checks = checks, ElapsedMs = entries.LastOrDefault()?.Ms ?? 0, ReferenceRunId = referenceId };
        var files = new Dictionary<string, byte[]>
        {
            ["manifest.json"] = manifest,
            ["environment.json"] = Inventory(folder, data),
            ["events.jsonl"] = events,
            ["checks.json"] = data.Complete && data.Files.ContainsKey("checks.json")
                ? Read(folder, "checks.json") : JsonSerializer.SerializeToUtf8Bytes(checks, Json),
            ["Итог.txt"] = data.Complete && data.Files.ContainsKey("Итог.txt")
                ? Read(folder, "Итог.txt") : Encoding.UTF8.GetBytes(Summary(saved))
        };
        saved = saved with { Files = files.ToDictionary(p => p.Key, p => Hash(p.Value)) };
        files["result.json"] = JsonSerializer.SerializeToUtf8Bytes(saved, Json);
        return files;
    }

    internal static async Task ExportAsync(string store, StandResult result, string destination, CancellationToken token)
    {
        if (!Guid.TryParseExact(result.RunId, "N", out _) || !Path.IsPathFullyQualified(destination)
            || !string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        var folder = Path.Combine(store, result.RunId);
        var original = Header(folder);
        if (original.ToResult() != result) throw new InvalidDataException();
        var files = Content(folder, original, out var saved);
        if (original.Complete && saved.Files.Any(p => !original.Files.TryGetValue(p.Key, out var h) || p.Value != h))
            throw new InvalidDataException();
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create, false, Encoding.UTF8);
                foreach (var entry in files)
                {
                    using var write = archive.CreateEntry(entry.Key, CompressionLevel.Fastest).Open();
                    await write.WriteAsync(entry.Value, token).ConfigureAwait(false);
                }
            }
            using (var zip = ZipFile.OpenRead(tmp))
            {
                if (zip.Entries.Count != files.Count) throw new InvalidDataException();
                foreach (var pair in files)
                {
                    var item = zip.GetEntry(pair.Key);
                    if (item == null || item.Length != pair.Value.Length) throw new InvalidDataException();
                    using var read = item.Open();
                    var check = new byte[pair.Value.Length];
                    await read.ReadExactlyAsync(check, token).ConfigureAwait(false);
                    if (!pair.Value.SequenceEqual(check) || read.ReadByte() != -1) throw new InvalidDataException();
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(tmp, destination);
            created = false;
        }
        finally { if (created) File.Delete(tmp); }
    }
}
