using System.Buffers.Binary;
using System.IO;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameExportImage
{
    internal static void Copy(string source, string destination, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(source);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (!Path.GetExtension(source).Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(source, destination, overwrite: true);
            return;
        }

        using var input = File.OpenRead(source);
        using var output = File.Create(destination);
        Span<byte> header = stackalloc byte[8];
        input.ReadExactly(header);
        if (!header.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("ThrowingGames.Export.SceneMissing");
        output.Write(header);
        var buffer = new byte[65536];
        while (input.Position < input.Length)
        {
            token.ThrowIfCancellationRequested();
            input.ReadExactly(header);
            var remaining = (long)BinaryPrimitives.ReadUInt32BigEndian(header) + 4;
            if (remaining > input.Length - input.Position) throw new InvalidDataException("ThrowingGames.Export.SceneMissing");
            switch (System.Text.Encoding.ASCII.GetString(header[4..]))
            {
                case "IHDR": case "PLTE": case "IDAT": case "tRNS": case "sRGB": case "gAMA": case "cHRM": case "iCCP":
                case "pHYs": case "acTL": case "fcTL": case "fdAT": case "IEND":
                    output.Write(header);
                    while (remaining > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var count = (int)Math.Min(remaining, buffer.Length);
                        input.ReadExactly(buffer.AsSpan(0, count));
                        output.Write(buffer, 0, count);
                        remaining -= count;
                    }
                    if (header[4..].SequenceEqual("IEND"u8)) return;
                    break;
                default:
                    input.Seek(remaining, SeekOrigin.Current);
                    break;
            }
        }
        throw new InvalidDataException("ThrowingGames.Export.SceneMissing");
    }
}
