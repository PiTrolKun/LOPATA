using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

// Only the measured scene work scales with the selected recipe. Startup and the final pass are shared.
internal sealed record SongClipUltraEstimate(
    string Fingerprint, string Device, DateTimeOffset MeasuredUtc, int Width, int Height,
    double SetupSeconds, double SceneSeconds, double AssemblySeconds, double ModelLoadSeconds)
{
    internal const int TestFrames = 105;
    internal const double TestSeconds = TestFrames / 24d;

    internal static double Factor(string profile) => profile switch
    {
        "SS12" => 1,
        "RV91C" => 1.274,
        "RG91" => 1.335,
        "RV91" => 1.532,
        _ => throw new InvalidDataException("SongClip.InvalidSettings")
    };

    internal bool IsSane => double.IsFinite(SetupSeconds + AssemblySeconds + SceneSeconds)
        && SetupSeconds >= 0 && SceneSeconds > 0 && AssemblySeconds >= 0
        && ModelLoadSeconds >= 0 && ModelLoadSeconds <= SceneSeconds
        && !string.IsNullOrWhiteSpace(Device)
        && SongClipDeno.Sizes.Any(x => Width == x.Width && Height == x.Height);

    // Keep in sync with shot_frames in song_clip_montage_state.py, including the fractional last frame.
    private static double WorkFrames(double start, double seconds)
    {
        var frames = Math.Ceiling((start + seconds) * 24 - 1e-7) - Math.Round(start * 24);
        return Math.Max(22, 5 + 17 * Math.Ceiling((frames - 5) / 17));
    }

    internal double Predict(string profile, double seconds, IReadOnlyList<SongClipMontageSlot>? slots = null)
    {
        if (!IsSane || !double.IsFinite(seconds) || seconds <= 0) throw new InvalidDataException("SongClip.InvalidSettings");
        var length = seconds / TestSeconds;
        var count = length;
        var work = length;
        if (slots is { Count: > 0 } && Math.Abs(slots.Sum(x => x.DurationSeconds) - seconds) <= .1
            && slots.All(x => x.DurationSeconds > 0))
        {
            count = slots.Count;
            work = slots.Sum(x => WorkFrames(x.StartSeconds, x.DurationSeconds)) / WorkFrames(0, TestSeconds);
        }
        var repeated = ModelLoadSeconds * count + (SceneSeconds - ModelLoadSeconds) * work;
        return SetupSeconds + repeated * Factor(profile) + AssemblySeconds * length;
    }

    internal static string MachineKey()
    {
        var passport = new ComputerPassportService().EnsurePassport();
        return SongClipMontageProtocol.Hash(new
        {
            Schema = 1, SongClipUltra.Revision, Build = ApplicationBuildVersion.Value,
            VideoH3RuntimeCatalog.UsesMaintenanceComfy, TestFrames, passport.CpuName, passport.LogicalProcessorCount,
            Gpus = passport.Gpus.Select(g => new { g.Name, g.VramGb }),
            Visible = Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES")
        });
    }

    private static string CacheFile(int width, int height) => Path.Combine(AppDataPaths.BaseDirectory,
        "SongClip", "Ultra", $"ss12-{width}x{height}.json");

    internal static SongClipUltraEstimate? Read(int width, int height)
    {
        var path = CacheFile(width, height);
        if (!File.Exists(path)) return null;
        try
        {
            var value = JsonSerializer.Deserialize<SongClipUltraEstimate>(File.ReadAllText(path));
            return value is { IsSane: true } && value.Width == width && value.Height == height ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal void Save()
    {
        if (!IsSane) throw new InvalidDataException("SongClip.Ultra.Failed");
        SongClipStore.Atomic(CacheFile(Width, Height), this);
    }
}
