using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIHub.Services;

internal sealed record SoundProject(SoundWorkshopSource Source, SoundPlan Plan, DateTimeOffset Saved,
    int Position = 0, int Start = 0, int End = 0, int LoopStart = 0, int LoopEnd = 0,
    string? Export = null, int Version = 1, bool WholeSong = false);

internal sealed record SoundPreset(string Name, SoundEffect[] Effects, int Version = 1, bool ExternalAgentProject = false);

internal static class SoundWorkshopStore
{
    static readonly object Gate = new();
    internal static string Root => Path.Combine(AppDataPaths.BaseDirectory, "SoundWorkshop");
    static string Key(string id) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));
    static string FileFor(string id, bool draft, string? root) =>
        Path.Combine(root ?? Root, "Projects", Key(id) + (draft ? ".draft" : ".json"));

    static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? throw new InvalidDataException();
    }

    static void Write<T>(T value, string path, bool overwrite = true) where T : class
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".writing";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(true);
            }
            if (Read<T>(temp) is null) throw new InvalidDataException();
            File.Move(temp, path, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static void Register(SoundWorkshopSource source) => Register(source, null);
    internal static void Register(SoundWorkshopSource source, string? root)
    {
        lock (Gate)
        {
            var path = FileFor(source.Id, false, root);
            if (Read<SoundProject>(path) != null) return;
            Write(new SoundProject(source, SoundPlan.Empty, source.CreatedAt ?? DateTimeOffset.Now,
                (int)(source.PositionSeconds * SoundWorkshopAudio.Rate)), path);
        }
    }

    internal static SoundProject? Get(string id, bool draft = false, string? root = null) =>
        Read<SoundProject>(FileFor(id, draft, root));

    internal static void Save(SoundProject state, bool draft, string? root = null)
    {
        lock (Gate)
        {
            Write(state, FileFor(state.Source.Id, draft, root));
            if (!draft) File.Delete(FileFor(state.Source.Id, true, root));
        }
    }

    internal static IReadOnlyList<T> List<T>(out int errors, string? root = null) where T : class
    {
        errors = 0;
        var folder = Path.Combine(root ?? Root, typeof(T) == typeof(SoundProject) ? "Projects" : "Presets");
        var items = new List<T>();
        if (Directory.Exists(folder))
            foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
                try { if (Read<T>(path) is { } item) items.Add(item); }
                catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
                { errors++; }
        return items;
    }

    internal static void SavePreset(SoundPreset preset, string? root = null)
    {
        lock(Gate) Write(preset, Path.Combine(root ?? Root, "Presets", Key(preset.Name) + ".json"));
    }

    internal static string CreatePreset(SoundPreset preset, string? root = null)
    {
        lock(Gate)
        {
            string key = Key(preset.Name);
            string path = Path.Combine(root ?? Root, "Presets", key + ".json");
            if (File.Exists(path) || List<SoundPreset>(out _,root).Any(p =>
                string.Equals(p.Name,preset.Name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("SoundWorkshop.PresetExists");
            Write(preset with { ExternalAgentProject=true },path,overwrite:false);
            return key;
        }
    }
}
