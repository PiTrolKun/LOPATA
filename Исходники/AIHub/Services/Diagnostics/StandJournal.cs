using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using static AIHub.Services.Diagnostics.StandRecipe;

namespace AIHub.Services.Diagnostics;

// Only events and fixed recipe metadata cross the boundary from an isolated job to a report.
internal sealed partial class StandJournal : IDisposable
{
    private sealed record Entry(int Seq, DateTimeOffset Utc, long Ms, string Code, string RunId,
        string AttemptId, int Attempt, string? Step, string Status, string? Key, long? Value, string? Sha256);
    private sealed record Check(string Code, string Step, string Expected, string Actual, string? Reason);
    private sealed record Envelope(int SchemaVersion, bool Demo, string Code, string RunId, DateTimeOffset StartedUtc,
        string JobHash, bool Complete, string Status, string Comparison, string? Reason, int? FirstErrorEvent,
        string? Step, long ElapsedMs, Check[] Checks, Dictionary<string, string> Files, string? ReferenceRunId = null)
    {
        internal StandResult ToResult() => new(Code, RunId, StartedUtc, Status, Comparison, Reason, Step,
            $"LOPATA-test_{Code.Replace("@", "_r")}_{StartedUtc:yyyyMMddTHHmmssZ}_{RunId}.zip");
    }

    private readonly string _code, _folder;
    private readonly (string Hash, byte[] Manifest, bool Verified) _recipe;
    private readonly FileStream _log;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly List<Entry> _entries = [];
    private readonly object _gate = new();
    private int? _first;
    private Entry? _current;
    internal string Id { get; } = Guid.NewGuid().ToString("N");

    internal StandJournal(string store, string code, StandCase[] tests)
    {
        _code = code;
        _recipe = Create(code, tests);
        _folder = Path.GetFullPath(Path.Combine(store, Id));
        Lopata.Updates.SafeUpdatePath.RejectLinks(_folder);
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(Path.Combine(_folder, "manifest.json"), _recipe.Manifest);
        _staticFiles["manifest.json"] = Hash(_recipe.Manifest);
        _log = new(Path.Combine(_folder, "events.jsonl"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        try { Snapshot(); } catch { _log.Dispose(); throw; }
    }

    internal async Task InventoryAsync()
    {
        byte[] inventory;
        try { inventory = await EnvironmentAsync(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        { inventory = "{\"missing\":\"inventory-unavailable\"}"u8.ToArray(); }
        await File.WriteAllBytesAsync(Path.Combine(_folder, "environment.json"), inventory);
        _staticFiles["environment.json"] = Hash(inventory);
        Snapshot();
    }

    private void Save(Envelope data)
    {
        var path = Path.Combine(_folder, "result.json");
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(data, Json));
        File.Move(tmp, path, true);
    }

    private void Snapshot() => Save(new(1, false, _code, Id, _started, _recipe.Hash, false,
        "interrupted", "unverified", "Interrupted", null, _current?.Step, _clock.ElapsedMilliseconds, [], _staticFiles));

    internal void Record(string code, string? step, int attempt, string status, string? key, long? value, string? sha256)
    {
        lock (_gate)
        {
            var entry = new Entry(_entries.Count + 1, DateTimeOffset.UtcNow, _clock.ElapsedMilliseconds,
                code, Id, $"{Id}-{code}-{attempt}", attempt, step, status, key, value, sha256);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, Json);
            _log.Write(bytes);
            _log.WriteByte(10);
            _entries.Add(entry);
            if (status is "started" or "passed" or "retry") _current = entry;
            if (status is "metric" or "sha256") _log.Flush();
            else
            {
                _log.Flush(true);
                if (status is "started" or "passed") Snapshot();
            }
        }
    }

    internal void Stop(string status, string why)
    {
        lock (_gate)
        {
            _first ??= _entries.Count + 1;
            Record(_current?.Code ?? _code, _current?.Step, _current?.Attempt ?? 1, status, StandRun.Key(why), null, null);
        }
    }

    internal StandResult Finish(string status, string? reason)
    {
        Record(_code, null, 1, "finished", status, null, null);
        _log.Dispose();
        var comparison = status == "mismatch" ? "mismatch" :
            _recipe.Verified && status == "passed" && _entries.All(e => e.Key != "components.full_audit" || e.Value == 0) ? "matched" : "unverified";
        var data = new Envelope(1, false, _code, Id, _started, _recipe.Hash, true,
            status, comparison, reason, _first, _first.HasValue ? _entries[_first.Value - 1].Step : null,
            _clock.ElapsedMilliseconds, [], []);
        var files = Content(_folder, data, out var saved);
        foreach (var name in new[] { "checks.json", "Итог.txt" })
            File.WriteAllBytes(Path.Combine(_folder, name), files[name]);
        Save(saved);
        return saved.ToResult();
    }

    private static Check[] Checks(byte[] manifest, List<Entry> events, bool complete)
    {
        using var doc = JsonDocument.Parse(manifest);
        var result = new List<Check>();
        foreach (var item in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var code = item.GetProperty("code").GetString()!;
            foreach (var stage in item.GetProperty("steps").EnumerateArray())
            {
                var step = stage.GetString()!;
                var last = events.LastOrDefault(e => e.Code == code && e.Step == step &&
                    e.Status is "started" or "passed" or "failed" or "cancelled" or "mismatch");
                var actual = last switch { null => "skipped", {Status: "started"} => "unknown", _ => last.Status };
                result.Add(new(code, step, "passed", actual,
                    last == null ? complete ? "not-reached" : "interrupted" : last.Key));
            }
        }
        return result.ToArray();
    }

    public void Dispose() => _log.Dispose();
}
