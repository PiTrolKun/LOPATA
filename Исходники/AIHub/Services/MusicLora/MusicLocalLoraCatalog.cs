using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lopata.Updates;

namespace AIHub.Services.MusicLora;

public sealed record MusicLocalLoraInfo(string Name, string Style, bool Generated);

internal sealed record MusicLocalLoraEntry(string Id, string Revision, long Bytes, DateTimeOffset Created,
    MusicLocalLoraInfo Info)
{
    internal MusicLoraUse Use(double strength) => new(Id, Revision, strength) { Local = Info };
}

public static partial class MusicLocalLoraCatalog
{
    private const string AdapterFile = "adapter.safetensors";
    private const string ManifestFile = "manifest.json";
    private const string IdPrefix = "local-ftw-";
    private static readonly SemaphoreSlim Writes = new(1, 1);

    [GeneratedRegex(@"\A[a-f0-9]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();

    public static async Task<string> RegisterGeneratedAsync(string modelsRoot, string adapterPath, string name, string style,
        CancellationToken token)
    {
        var entry = await RegisterAsync(modelsRoot, adapterPath, new(name.Trim(), style.Trim(), true), token)
            .ConfigureAwait(false);
        return Path.Combine(Library(modelsRoot), entry.Id, AdapterFile);
    }

    internal static Task<MusicLocalLoraEntry> ImportAsync(string root, string source, CancellationToken token) =>
        RegisterAsync(root, source, new(Path.GetFileNameWithoutExtension(source).Trim(), "", false), token);

    internal static MusicLocalLoraEntry[] List(string root)
    {
        var library = Library(root);
        SafeUpdatePath.RejectLinks(library);
        if (!Directory.Exists(library)) return [];
        return Directory.EnumerateDirectories(library).Select(directory => Load(root, Path.GetFileName(directory)))
            .OfType<MusicLocalLoraEntry>().OrderByDescending(entry => entry.Created).ThenBy(entry => entry.Id).ToArray();
    }

    internal static MusicLocalLoraEntry LoadRequired(string root, string id) =>
        Load(root, id) ?? throw new InvalidDataException("Music.Lora.Missing");

    internal static bool ValidId(string? id) =>
        id is not null && id.StartsWith(IdPrefix, StringComparison.Ordinal) && Digest().IsMatch(id[IdPrefix.Length..]);

    internal static void Validate(MusicLoraUse use, string variation)
    {
        if (!MusicFtwCatalog.IsFtw(variation) || use.Local is null || !ValidId(use.Id) ||
            use.Revision is null || !Digest().IsMatch(use.Revision) || !ValidInfo(use.Local) || !double.IsFinite(use.Strength) ||
            use.Strength is <= 0 or > 1)
            throw new InvalidDataException("Music.Lora.Incompatible");
    }

    internal static async Task<string> VerifiedPathAsync(string root, MusicLoraUse use, string variation,
        CancellationToken token)
    {
        Validate(use, variation);
        var entry = LoadRequired(root, use.Id);
        if (entry.Info != use.Local || entry.Revision != use.Revision)
            throw new InvalidDataException("Music.Lora.Incompatible");
        var directory = Path.Combine(Library(root), entry.Id);
        await RuntimeFileAudit.VerifyAsync(use.Id, directory, entry.Revision,
            [new(AdapterFile, entry.Bytes, entry.Revision)], token);
        return Path.Combine(directory, AdapterFile);
    }

    private static string Library(string root) => Path.GetFullPath(Path.Combine(
        string.IsNullOrWhiteSpace(root) ? throw new InvalidDataException("Music.StorageRequired") : root,
        "MusicLoRA", "FTW"));

    private static bool ValidInfo(MusicLocalLoraInfo info) => !string.IsNullOrWhiteSpace(info.Name) &&
        info.Name.Length <= 200 && info.Name.All(c => !char.IsControl(c)) && info.Style is { Length: <= 2000 } &&
        !info.Style.Contains('\0');

    private static MusicLocalLoraEntry? Load(string root, string id)
    {
        if (!ValidId(id)) return null;
        var directory = Path.Combine(Library(root), id);
        var manifest = Path.Combine(directory, ManifestFile);
        var adapter = Path.Combine(directory, AdapterFile);
        try
        {
            SafeUpdatePath.RejectLinks(manifest);
            SafeUpdatePath.RejectLinks(adapter);
            if (!File.Exists(adapter) || !File.Exists(manifest) || new FileInfo(manifest).Length is <= 0 or > 32_768)
                return null;
            using var file = File.OpenRead(manifest);
            var entry = JsonSerializer.Deserialize<MusicLocalLoraEntry>(file);
            return entry is not null && entry.Id == id && entry.Revision is not null && Digest().IsMatch(entry.Revision) &&
                entry.Bytes is > 8 and <= MusicFtwLoraFormat.MaxFileBytes && entry.Info is not null && ValidInfo(entry.Info)
                ? entry : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task<MusicLocalLoraEntry> RegisterAsync(string root, string source,
        MusicLocalLoraInfo info, CancellationToken token)
    {
        if (!ValidInfo(info) || !Path.GetExtension(source).Equals(".safetensors", StringComparison.OrdinalIgnoreCase))
            throw MusicFtwLoraFormat.Invalid();
        await Writes.WaitAsync(token);
        try
        {
            var library = Library(root);
            SafeUpdatePath.RejectLinks(library);
            Directory.CreateDirectory(library);
            var staging = Path.Combine(library, ".incoming-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            var adapter = Path.Combine(staging, AdapterFile);
            var manifest = Path.Combine(staging, ManifestFile);
            try
            {
                var created = DateTimeOffset.UtcNow;
                string? generatedId = null;
                await using (var original = File.OpenRead(source))
                {
                    if (original.Length is <= 8 or > MusicFtwLoraFormat.MaxFileBytes) throw MusicFtwLoraFormat.Invalid();
                    if (info.Generated)
                    {
                        var inputHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(original, token));
                        original.Position = 0;
                        var identity = JsonSerializer.Serialize(new { inputHash, info.Name, info.Style });
                        generatedId = IdPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                        if (Load(root, generatedId) is { } repeated && repeated.Info == info) return repeated;
                    }
                    await using var output = new FileStream(adapter, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, true);
                    await MusicFtwLoraFormat.CopyAsync(original, output, info.Generated, created, token);
                }
                string revision;
                long length;
                await using (var saved = File.OpenRead(adapter))
                {
                    revision = Convert.ToHexStringLower(await SHA256.HashDataAsync(saved, token));
                    length = saved.Length;
                }
                var id = generatedId ?? IdPrefix + revision;
                var target = Path.Combine(library, id);
                SafeUpdatePath.RejectLinks(target);
                if (Load(root, id) is { } existing) return existing;
                var entry = new MusicLocalLoraEntry(id, revision, length, created, info);
                await using (var output = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                    await JsonSerializer.SerializeAsync(output, entry, cancellationToken: token);
                token.ThrowIfCancellationRequested();
                Directory.Move(staging, target);
                return entry;
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    File.Delete(adapter);
                    File.Delete(manifest);
                    Directory.Delete(staging);
                }
            }
        }
        finally { Writes.Release(); }
    }
}
