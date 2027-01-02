using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIHub.Services.Reports;

// A single transaction covers the decision, unfinished work, pending packets and receipts.
// A torn write or an unknown schema never restores a permissive default.
internal sealed class ReportStore(string directory)
{
    private readonly string _file = Path.Combine(directory,"reports-v2.local");
    internal ReportLedger Read()
    {
        if (!File.Exists(_file)) return new();
        var bytes = File.ReadAllBytes(_file);
        if (bytes.Length <= 32 || !SHA256.HashData(bytes.AsSpan(32)).AsSpan().SequenceEqual(bytes.AsSpan(0,32)))
            throw new InvalidDataException();
        var state = JsonSerializer.Deserialize<ReportLedger>(bytes.AsSpan(32),ReportBatch.Json) ?? throw new InvalidDataException();
        var choice = state.Choice;
        if (!choice.Decided || (choice.Flags & ~ReportFlags.All) != 0 ||
            !ReportCenter.ValidAlias(choice.Alias) || choice.Flags.HasFlag(ReportFlags.General) != (choice.InstallId != null) ||
            choice.InstallId != null && !Guid.TryParseExact(choice.InstallId,"N",out _) ||
            state.Queue.Any(p => !Allowed(p,choice)) || state.Current is { } current &&
            ((current.Flags & ~choice.Flags) != 0 || current.Alias != choice.Alias ||
            current.General != null && current.General.InstallId != choice.InstallId))
            throw new InvalidDataException();
        return state;
    }
    internal static bool Allowed(ReportPacket packet,ReportChoice choice)
    {
        if (packet.Flags == ReportFlags.None || (packet.Flags & ~choice.Flags) != 0 ||
            Encoding.UTF8.GetByteCount(packet.Body) > ReportBatch.Limit) return false;
        using var doc = JsonDocument.Parse(packet.Body);
        var obj = doc.RootElement;
        ReportFlags flags = 0;
        foreach (var field in obj.EnumerateObject())
        {
            switch(field.Name)
            {
                case "packetId": case "schema": case "day": case "alias": break;
                case "general":
                    flags |= ReportFlags.General;
                    if (field.Value.GetProperty("installId").GetString() != choice.InstallId) return false;
                    break;
                case "hardware": flags |= ReportFlags.Hardware; break;
                case "usage": flags |= ReportFlags.Usage; break;
                case "performance": flags |= ReportFlags.Performance; break;
                case "errors": flags |= ReportFlags.Errors; break;
                case "timings": flags |= ReportFlags.Timings; break;
                default: return false;
            }
        }
        return flags == packet.Flags && obj.GetProperty("schema").GetInt32() == 2 &&
            obj.GetProperty("packetId").GetString() == packet.Id &&
            (obj.TryGetProperty("alias",out var alias) ? alias.GetString() : "") == choice.Alias;
    }

    internal void InvalidateDecision()
    {
        // A new file may fail on a full disk while unlinking the old consent still works.
        try { File.Delete(_file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal void Write(ReportLedger ledger)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(ledger,ReportBatch.Json);
        Directory.CreateDirectory(directory);
        var temp = _file + ".new";
        try
        {
            using (var stream = new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {
                stream.Write(SHA256.HashData(bytes));
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp,_file,true);
        }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }
}
