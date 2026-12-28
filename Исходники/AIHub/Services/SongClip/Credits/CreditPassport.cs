using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal static class CreditPassport
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winbrand.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr BrandingFormatString(string format);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);

    private static string MarketingName()
    {
        try
        {
            var name = BrandingFormatString("%WINDOWS_LONG%");
            try { return Marshal.PtrToStringUni(name) ?? ""; }
            finally { if (name != IntPtr.Zero) GlobalFree(name); }
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { return ""; }
    }

    internal static string WindowsName(string? caption)
    {
        var match = Regex.Match(caption ?? "", @"\bWindows(?:®)?\s+(\d+(?:\.\d+)?|XP|Vista|Me)\b", RegexOptions.IgnoreCase);
        return match.Success ? "Windows " + match.Groups[1].Value : "Windows";
    }

    internal static string Capture(Func<string, string> localize)
    {
        ComputerPassport? passport = null;
        try
        {
            passport = JsonSerializer.Deserialize<ComputerPassport>(File.ReadAllText(AppDataPaths.ComputerPassportPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            OwnedProcessRegistry.Log("song_clip_credit_passport_missing", "SongClip");
        }
        return Format(passport, MarketingName(), localize);
    }

    internal static string Format(ComputerPassport? pc, string caption, Func<string, string> localize)
    {
        string Label(string key) => localize("SongClip.Credits." + key);
        string os = WindowsName(caption);
        if (os == "Windows") os = WindowsName(pc?.WindowsVersion);
        var groups = new List<string> { Label("Generated") + "\n" + os };
        static bool Known(string? value) => !string.IsNullOrWhiteSpace(value) &&
            !value.Equals("unknown", StringComparison.OrdinalIgnoreCase) && !value.Contains('\\') && !value.Any(char.IsControl);
        if (pc != null)
        {
            var cpu = new List<string>();
            if (Known(pc.CpuName)) cpu.Add(pc.CpuName);
            if (pc.RamTotalGb > 0) cpu.Add(string.Format(Label("Ram"), pc.RamTotalGb));
            if (cpu.Count > 0) groups.Add(Label("Cpu") + "\n" + string.Join('\n', cpu));
            foreach (var gpu in pc.Gpus ?? [])
            {
                if (gpu == null || !Known(gpu.Name)) continue;
                groups.Add(Label("Gpu") + "\n" + gpu.Name +
                    (gpu.VramGb > 0 ? "\n" + string.Format(Label("Vram"), gpu.VramGb) : ""));
            }
        }
        return string.Join("\n\n", groups);
    }
}
