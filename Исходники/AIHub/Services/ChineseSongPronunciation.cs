using System.Runtime.InteropServices;
using System.Text;

namespace AIHub.Services;

// Only comparison keys leave this class. Never write romanized or converted text into lyrics.
// The optional transliterator is supplied by Windows and is owned by a single alignment.
internal sealed class ChineseSongPronunciation : IDisposable
{
    private const uint Simplified = 0x02000000;
    private IntPtr _transliterator;

    internal ChineseSongPronunciation()
    {
        try
        {
            var status = 0;
            var handle = utrans_openU("Han-Latin; Latin-ASCII; Lower", -1, 0, IntPtr.Zero, 0, IntPtr.Zero, ref status);
            if (status <= 0) _transliterator = handle;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Older Windows installations can still compare simplified and traditional spelling.
        }
    }

    internal static string Spelling(string text)
    {
        var han = new string(text.Where(ChineseSongTiming.IsHan).ToArray());
        if (han.Length is < 2 or > 96) return "";
        var output = new char[han.Length];
        var size = LCMapStringEx("zh-CN", Simplified, han, han.Length, output, output.Length, 0, 0, 0);
        return size > 0 ? new string(output, 0, size) : han;
    }

    internal string Pinyin(string spelling)
    {
        if (_transliterator == 0 || spelling.Length == 0) return "";
        var capacity = spelling.Length * 10 + 1;
        var buffer = new StringBuilder(spelling, capacity);
        int length = spelling.Length, limit = length, status = 0;
        utrans_transUChars(_transliterator, buffer, ref length, capacity, 0, ref limit, ref status);
        if (status > 0 || length <= 0 || length >= capacity) return "";
        var result = buffer.ToString();
        return result.All(c => char.IsAsciiLetterLower(c) || c == ' ') ? result : "";
    }

    public void Dispose()
    {
        if (_transliterator == 0) return;
        utrans_close(_transliterator);
        _transliterator = 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LCMapStringEx(string locale, uint flags, string source, int length, [Out] char[] target,
        int size, nint version, nint reserved, nint sortHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr utrans_openU(string id, int length, int direction, nint rules, int rulesLength,
        nint parseError, ref int status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void utrans_transUChars(nint handle, [In, Out] StringBuilder text, ref int length, int capacity,
        int start, ref int limit, ref int status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void utrans_close(nint handle);
}
