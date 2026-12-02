using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameExportResources
{
    internal static void Write(string path, ThrowingGameExportOptions options, string originalName, string attribution)
    {
        var icon = ReadIcon(options.IconPath);
        var update = BeginUpdateResource(path, false);
        if (update == 0) throw new Win32Exception();
        var discard = true;
        try
        {
            WriteResource(16, 1, VersionInfo(options, originalName, attribution));
            using var group = new MemoryStream();
            using var writer = new BinaryWriter(group);
            writer.Write(icon, 0, 6);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(icon.AsSpan(4));
            for (var index = 0; index < count; index++)
            {
                var entry = icon.AsSpan(6 + index * 16, 16);
                var length = BinaryPrimitives.ReadInt32LittleEndian(entry[8..]);
                var offset = BinaryPrimitives.ReadInt32LittleEndian(entry[12..]);
                if (offset < 6 + count * 16 || length < 8 || offset > icon.Length - length)
                    throw new InvalidDataException("ThrowingGames.Export.InvalidIcon");
                var id = (ushort)(index + 1);
                WriteResource(3, id, icon.AsSpan(offset, length).ToArray());
                writer.Write(entry[..12]);
                writer.Write(id);
            }
            WriteResource(14, 1, group.ToArray());
            discard = false;
        }
        finally
        {
            if (!EndUpdateResource(update, discard) && !discard) throw new Win32Exception();
        }

        void WriteResource(ushort type, ushort id, byte[] data)
        {
            if (!UpdateResource(update, type, id, 0, data, (uint)data.Length)) throw new Win32Exception();
        }
    }

    private static byte[] ReadIcon(string? path)
    {
        if (path is null)
        {
            using var icon = typeof(ThrowingGameExportResources).Assembly.GetManifestResourceStream("AIHub.ThrowingGames.ExportIcon")
                ?? throw new InvalidDataException("ThrowingGames.Export.InvalidIcon");
            using var output = new MemoryStream();
            icon.CopyTo(output);
            return output.ToArray();
        }

        using var source = File.OpenRead(path);
        if (source.Length is < 8 or > 16 * 1024 * 1024)
            throw new InvalidDataException("ThrowingGames.Export.InvalidIcon");
        if (Path.GetExtension(path).Equals(".ico", StringComparison.OrdinalIgnoreCase))
        {
            var data = new byte[source.Length];
            source.ReadExactly(data);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4));
            if (!data.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 0, 1, 0 })
                || count is 0 or > 32 || data.Length < 6 + count * 16)
                throw new InvalidDataException("ThrowingGames.Export.InvalidIcon");
            _ = new IconBitmapDecoder(sourceAtStart(), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.Count;
            return data;
        }
        if (!Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ThrowingGames.Export.InvalidIcon");
        var bitmap = new PngBitmapDecoder(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        if (bitmap.PixelWidth != bitmap.PixelHeight || bitmap.PixelWidth > 4096)
            throw new InvalidDataException("ThrowingGames.Export.InvalidIcon");
        using var outputPng = new MemoryStream();
        using var outputIcon = new MemoryStream();
        using var writer = new BinaryWriter(outputIcon);
        int[] sizes = [16, 32, 48, 64, 128, 256];
        var frames = new List<byte[]>(sizes.Length);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        var next = 6 + 16 * sizes.Length;
        foreach (var size in sizes)
        {
            var scale = (double)size / bitmap.PixelWidth;
            var scaled = new TransformedBitmap(bitmap, new System.Windows.Media.ScaleTransform(scale, scale));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            outputPng.SetLength(0);
            encoder.Save(outputPng);
            var frame = outputPng.ToArray();
            writer.Write((byte)(size % 256));
            writer.Write((byte)(size % 256));
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(frame.Length);
            writer.Write(next);
            frames.Add(frame);
            next += frame.Length;
        }
        foreach (var frame in frames) writer.Write(frame);
        return outputIcon.ToArray();

        Stream sourceAtStart()
        {
            source.Position = 0;
            return source;
        }
    }

    private static byte[] VersionInfo(ThrowingGameExportOptions options, string originalName, string attribution)
    {
        var version = options.FileVersion;
        var fields = new Dictionary<string, string>
        {
            ["FileDescription"] = options.Description.Length == 0 ? options.Title : options.Description,
            ["ProductName"] = options.Title,
            ["FileVersion"] = version.ToString(),
            ["ProductVersion"] = options.GameVersion,
            ["CompanyName"] = options.Studio,
            ["LegalCopyright"] = options.Copyright,
            ["Author"] = options.Author,
            ["OriginalFilename"] = originalName,
            ["InternalName"] = "Lopatomet",
            ["Comments"] = attribution
        };
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.Unicode, true);
        Block("VS_VERSION_INFO", 52, 0, () =>
        {
            var major = ((uint)version.Major << 16) | (uint)version.Minor;
            var minor = ((uint)version.Build << 16) | (uint)version.Revision;
            foreach (var value in new uint[] { 0xfeef04bd, 0x10000, major, minor, major, minor, 0x3f, 0, 0x40004, 1, 0, 0, 0 })
                writer.Write(value);
            Block("StringFileInfo", 0, 1, () => Block("040904B0", 0, 1, () =>
            {
                foreach (var (key, value) in fields)
                    Block(key, (ushort)(value.Length + 1), 1, () => WriteString(value));
            }));
            Block("VarFileInfo", 0, 1, () => Block("Translation", 4, 0, () => writer.Write(0x04b00409)));
        });
        return bytes.ToArray();

        void WriteString(string value) => writer.Write(Encoding.Unicode.GetBytes(value + "\0"));

        void Block(string key, ushort valueLength, ushort kind, Action writeBody)
        {
            while (bytes.Position % 4 != 0) writer.Write((byte)0);
            var start = bytes.Position;
            writer.Write((ushort)0);
            writer.Write(valueLength);
            writer.Write(kind);
            WriteString(key);
            while (bytes.Position % 4 != 0) writer.Write((byte)0);
            writeBody();
            var end = bytes.Position;
            bytes.Position = start;
            writer.Write(checked((ushort)(end - start)));
            bytes.Position = end;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "BeginUpdateResourceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint BeginUpdateResource(string file, [MarshalAs(UnmanagedType.Bool)] bool deleteExisting);

    [DllImport("kernel32.dll", EntryPoint = "UpdateResourceW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateResource(nint handle, nint type, nint name, ushort language, byte[] data, uint length);

    [DllImport("kernel32.dll", EntryPoint = "EndUpdateResourceW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndUpdateResource(nint handle, [MarshalAs(UnmanagedType.Bool)] bool discard);
}
