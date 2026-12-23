using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal static class SongClipLibraryMetadata
{
    // Only the small metadata boxes of our own historical MP4s are needed.
    // Avoid starting a video tool or reading the media data for every card.
    internal static string? Version(SongClipStore store, SongClipProject project, SongClipResult result)
    {
        if (result.GeneratedWith is { } known) return known;
        if (!Guid.TryParseExact(result.Id, "N", out _) ||
            result.File != $"results/{result.Id}.mp4" && result.File != $"attempts/{result.Id}/clip.mp4") return null;
        try
        {
            var path = store.Resolve(project.Id, result.File);
            SafeUpdatePath.RejectLinks(path);
            using var stream = File.OpenRead(path);
            var end = stream.Length;
            foreach (var key in new[] { "moov", "udta", "meta" })
            {
                if (!Find(stream, end, key, out end)) return null;
            }
            if (end - stream.Position is < 12 or > 1024 * 1024) return null;
            stream.Position += 4;
            if (!Find(stream, end, "keys", out var keysEnd) || keysEnd - stream.Position < 8) return null;
            stream.Position += 4;
            var count = ReadInt(stream);
            if (count is <= 0 or > 512) return null;
            int video = 0, operation = 0;
            for (int i = 1; i <= count; ++i)
            {
                var len = ReadInt(stream) - 8;
                if (len is < 0 or > 256 || stream.Position + 4 + len > keysEnd) return null;
                if (ReadText(stream, 4) != "mdta") return null;
                var tag = ReadText(stream, len);
                if (tag == "LOPATA_VIDEO") video = i;
                if (tag == "LOPATA_OPERATION") operation = i;
            }
            if (video == 0 || operation == 0 || !Find(stream, end, "ilst", out var until)) return null;
            string? json = null, id = null;
            for (int i = 0; i < count && stream.Position + 8 <= until; ++i)
            {
                var start = stream.Position;
                var size = ReadInt(stream);
                var index = ReadInt(stream);
                if (size < 24 || start + size > until) return null;
                if ((index == video || index == operation) && Find(stream, start + size, "data", out var dataEnd))
                {
                    var bytes = (int)(dataEnd - stream.Position) - 8;
                    if (bytes is < 0 or > 65536) return null;
                    stream.Position += 8;
                    if (index == video) json = ReadText(stream, bytes);
                    else id = ReadText(stream, bytes);
                }
                stream.Position = start + size;
            }
            if (json == null || id != result.Id) return null;
            using var facts = JsonDocument.Parse(json);
            var obj = facts.RootElement;
            return obj.ValueKind == JsonValueKind.Object &&
                obj.TryGetProperty("Program", out var program) && program.ValueEquals("LOPATA") &&
                obj.TryGetProperty("ProgramVersion", out var v) && v.GetString() is { Length: > 0 and < 48 } version &&
                version.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '+') ? version : null;
        }
        catch (Exception e) when (SongClipStore.LibraryReadError(e) || e is InvalidOperationException) { return null; }
    }

    private static bool Find(Stream stream, long limit, string key, out long end)
    {
        end = 0;
        for (int n = 0; n < 512 && stream.Position + 8 <= limit; n++)
        {
            var start = stream.Position;
            long size = (uint)ReadInt(stream);
            var type = ReadText(stream, 4);
            if (size == 1) size = ((long)ReadInt(stream) << 32) | (uint)ReadInt(stream);
            if (size < stream.Position - start || size > limit - start) return false;
            end = start + size;
            if (type == key) return true;
            stream.Position = end;
        }
        return false;
    }

    private static int ReadInt(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[4];
        stream.ReadExactly(bytes);
        return BinaryPrimitives.ReadInt32BigEndian(bytes);
    }

    private static string ReadText(Stream stream, int size)
    {
        byte[] bytes = new byte[size];
        stream.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes);
    }
}
