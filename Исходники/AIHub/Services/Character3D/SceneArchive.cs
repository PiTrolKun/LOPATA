using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace AIHub.Services.Character3D;

internal sealed class FutureSceneException(int schema, string title) : NotSupportedException("schema")
{
    internal int Schema { get; } = schema;
    internal string Title { get; } = title;
}

// Imported packages never supply file names, output paths or executable content.
internal sealed class SceneArchive(string root)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 32 };
    private static readonly JsonSerializerOptions ProjectJson = new(Json)
    {
        AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict
    };
    private const int ManifestLimit = 64 << 20;
    private const int ResourceLimit = 64 << 20;
    private const int TotalLimit = 512 << 20;
    private const int GeometryLimit = 32 << 20;
    private const string DigestPrefix = "LOPATA3D-SHA256:";
    private readonly Dictionary<string,(long Bytes, DateTime Write)> _verified = new();
    private static readonly Regex AssetKey = new(@"\A[a-f0-9]{64}\.(png|jpg|webp|glb)\z", RegexOptions.CultureInvariant);
    internal static bool ValidAsset(string key) => key != null && AssetKey.IsMatch(key);
    internal string Recovery => Path.Combine(root, "scene.json");
    internal string Previous => Path.Combine(root, "scene.previous.json");
    internal bool RestoredMissingFiles { get; private set; }
    internal string PathFor(string key) => ValidAsset(key) ? Path.Combine(root, "assets", key) :
        throw new InvalidDataException("asset");

    internal string Add(byte[] bytes, string ext)
    {
        if (bytes.Length is 0 or > ResourceLimit) throw new InvalidDataException("size");
        var key = Convert.ToHexStringLower(SHA256.HashData(bytes)) + ext;
        var path = PathFor(key);
        ValidateAsset(bytes, ext);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
            Atomic(path, stream => stream.Write(bytes));
        _verified[key] = Stamp(path);
        return key;
    }

    private static void ValidateAsset(byte[] bytes, string ext)
    {
        if (ext == ".glb")
        {
            if (bytes.Length is < 32 or > GeometryLimit || !bytes.AsSpan(0,4).SequenceEqual("glTF"u8) || BitConverter.ToUInt32(bytes,4)!=2 ||
                BitConverter.ToUInt32(bytes,8)!=bytes.Length || BitConverter.ToUInt32(bytes,16)!=0x4E4F534A)
                throw new InvalidDataException("glb");
            var size = BitConverter.ToInt32(bytes,12);
            if (size is < 4 or > 4194304 || size % 4 != 0 || size + 28 > bytes.Length ||
                BitConverter.ToUInt32(bytes,20+size) != bytes.Length-size-28 || BitConverter.ToUInt32(bytes,24+size) != 0x004e4942)
                throw new InvalidDataException("glb");
            using var doc = JsonDocument.Parse(bytes.AsMemory(20, size), new() { MaxDepth = 48, AllowDuplicateProperties = false });
            var model = doc.RootElement;
            if (model.GetProperty("asset").GetProperty("version").GetString() != "2.0" ||
                model.GetProperty("buffers").GetArrayLength() != 1 ||
                model.TryGetProperty("extensionsRequired", out var extensions) && extensions.GetArrayLength() != 0)
                throw new InvalidDataException("glb");
            foreach (var list in new[] { "buffers", "images" })
                if (doc.RootElement.TryGetProperty(list, out var elements))
                    foreach (var el in elements.EnumerateArray())
                        if (el.TryGetProperty("uri", out _)) throw new InvalidDataException("glb");
            if (doc.RootElement.TryGetProperty("nodes", out var nodes) && nodes.GetArrayLength() > 4096 ||
                doc.RootElement.TryGetProperty("accessors", out var values) &&
                (values.EnumerateArray().Any(x => x.GetProperty("count").GetInt32() is <= 0 or > 1200000) ||
                 values.EnumerateArray().Sum(x => x.GetProperty("count").GetInt64()) > 12000000))
                throw new InvalidDataException("size");
        }
        else
        {
            using var source = new MemoryStream(bytes, false);
            using var codec = SKCodec.Create(source);
            if (codec == null || (codec.EncodedFormat,ext) is not ((SKEncodedImageFormat.Png,".png") or
                (SKEncodedImageFormat.Jpeg,".jpg") or (SKEncodedImageFormat.Webp,".webp")))
                throw new InvalidDataException("image");
            var info = codec.Info;
            if ((long)info.Width * info.Height > 40_000_000 || info.Width is <= 0 or > 16384 || info.Height is <= 0 or > 16384)
                throw new InvalidDataException("size");
            using var pixels = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888,
                info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
            if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success) throw new InvalidDataException("image");
        }
    }

    private static IEnumerable<string> Keys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var p in value.EnumerateObject())
            {
                if (p.Name == "asset") yield return p.Value.GetString()!;
                else foreach (var key in Keys(p.Value)) yield return key;
            }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var e in value.EnumerateArray())
                foreach (var key in Keys(e)) yield return key;
    }

    internal static HashSet<string> Resources(CharacterProject project) =>
        project.Revisions.Values.SelectMany(r => Keys(r.Scene)).Concat(project.Results.Select(r => r.Asset))
            .Concat(project.Results.SelectMany(r => r.Inputs.Values)).ToHashSet();
    internal static void Atomic(string destination, Action<Stream> write, string? backup = null, bool overwrite = true)
    {
        var temp = destination + "." + CharacterProject.Key() + ".part";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(true);
            }
            if (backup != null && File.Exists(destination)) File.Replace(temp, destination, backup);
            else File.Move(temp, destination, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static SceneFile[] Inventory(CharacterProject project)
    {
        var files = new Dictionary<string,SortedSet<string>>(StringComparer.Ordinal);
        void Include(string key, string role)
        {
            if (!files.TryGetValue(key, out var roles)) files.Add(key, roles = new(StringComparer.Ordinal));
            roles.Add(role);
        }
        foreach (var key in project.Revisions.Values.SelectMany(r => Keys(r.Scene)))
            Include(key, key.EndsWith(".glb",StringComparison.Ordinal) ? "geometry" : "reference");
        foreach (var result in project.Results)
        {
            Include(result.Asset, result.Role);
            foreach (var (role,key) in result.Inputs) Include(key, "input/" + role);
        }
        return files.OrderBy(f => f.Key,StringComparer.Ordinal)
            .Select(f => new SceneFile("assets/" + f.Key, f.Key[..64], [..f.Value])).ToArray();
    }

    private static byte[] Serialize(CharacterProject project, SceneFile[] files)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project with { Files = files }, ProjectJson);
        if (bytes.Length > ManifestLimit) throw new InvalidDataException("size");
        return bytes;
    }

    private static CharacterProject Parse(byte[] bytes)
    {
        try
        {
            // Never mount or reinterpret geometry from an unsupported version.
            using var doc = JsonDocument.Parse(bytes,new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            var schema = doc.RootElement.GetProperty("schema").GetInt32();
            if (schema > CharacterProject.CurrentSchema)
            {
                var name = doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                    ? n.GetString() : null;
                throw new FutureSceneException(schema, name is {Length: > 0 and <= 100} && !name.Any(char.IsControl) ? name : "LOPATA 3D");
            }
            var project = doc.RootElement.Deserialize<CharacterProject>(ProjectJson) ?? throw new InvalidDataException("project");
            project.Validate();
            // Old schema 1 files did not include the index. Regenerate it only when saving a copy.
            if (project.Files is { } files)
            {
                var expected = Inventory(project);
                if (expected.Length != files.Length || !expected.Zip(files).All(p => p.First.Path == p.Second.Path &&
                    p.First.Sha256 == p.Second.Sha256 && p.First.Roles.SequenceEqual(p.Second.Roles)))
                    throw new InvalidDataException("asset index");
            }
            return project with { Files = null };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or ArgumentException or FormatException or
            OverflowException or NullReferenceException or InvalidOperationException)
        {
            throw new InvalidDataException("project", ex);
        }
    }

    private static (long Bytes, DateTime Write) Stamp(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is <= 0 or > ResourceLimit) throw new InvalidDataException("asset");
        return (file.Length, file.LastWriteTimeUtc);
    }

    private void CheckAssets(SceneFile[] files, bool strict)
    {
        foreach (var file in files)
        {
            var key = file.Path["assets/".Length..];
            var path = PathFor(key);
            var stamp = Stamp(path);
            if (!strict && _verified.TryGetValue(key,out var previous) && previous == stamp) continue;
            using var stream = File.OpenRead(path);
            if (Convert.ToHexStringLower(SHA256.HashData(stream)) != file.Sha256) throw new InvalidDataException("asset");
            _verified[key] = stamp;
        }
    }

    internal void Checkpoint(CharacterProject project, bool first = false)
    {
        project.Validate();
        var files = Inventory(project);
        CheckAssets(files, strict:false);
        var bytes = Serialize(project, files);
        Directory.CreateDirectory(root);
        Atomic(Recovery, stream => stream.Write(bytes), first ? null : Previous, overwrite:!first);
    }

    internal CharacterProject Recover() => RecoverFrom(Recovery);
    internal CharacterProject RecoverPrevious() => RecoverFrom(Previous);
    private static CharacterProject ReadDraft(string path)
    {
        if (new FileInfo(path).Length is <= 0 or > ManifestLimit) throw new InvalidDataException("size");
        return Parse(File.ReadAllBytes(path));
    }

    private CharacterProject RecoverFrom(string path)
    {
        var p = ReadDraft(path);
        CheckAssets(Inventory(p),strict:true);
        return p;
    }

    internal CharacterProject RestoreDraft(SceneArchive source, bool previous, Func<string,string?> locate)
    {
        var project = ReadDraft(previous ? source.Previous : source.Recovery);
        ImportAssets(Resources(project), key =>
        {
            var path = source.PathFor(key);
            return File.Exists(path) ? ReadFile(path) : FindOriginal(key,locate);
        });
        return project;
    }

    private static byte[] ReadFile(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > ResourceLimit) throw new InvalidDataException("size");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private byte[] FindOriginal(string key, Func<string,string?>? locate)
    {
        if (locate == null) throw new InvalidDataException("asset");
        var path = locate(key) ?? throw new OperationCanceledException();
        var bytes = ReadFile(path);
        Verify(key,bytes);
        RestoredMissingFiles = true;
        return bytes;
    }

    private static void Verify(string key, byte[] bytes)
    {
        if (!ValidAsset(key) || key[..64] != Convert.ToHexStringLower(SHA256.HashData(bytes)))
            throw new InvalidDataException("asset");
    }

    internal void Save(CharacterProject project, string path)
    {
        project.Validate();
        var files = Inventory(project);
        var keys = files.Select(f => f.Path["assets/".Length..]).ToArray();
        var manifest = Serialize(project, files);
        if (keys.Length > 1024 || keys.Sum(k => Stamp(PathFor(k)).Bytes) + manifest.Length > TotalLimit)
            throw new InvalidDataException("size");
        Atomic(path, output =>
        {
            using var archive = new ZipArchive(output, ZipArchiveMode.Create, true);
            archive.Comment = DigestPrefix + Convert.ToHexStringLower(SHA256.HashData(manifest));
            using (var entry = archive.CreateEntry("scene.json").Open()) entry.Write(manifest);
            foreach (var key in keys)
            {
                var bytes = File.ReadAllBytes(PathFor(key));
                Verify(key, bytes);
                using var media = archive.CreateEntry("assets/" + key, CompressionLevel.NoCompression).Open();
                media.Write(bytes);
            }
        });
    }

    internal CharacterProject Open(string path, Func<string,string?>? locate = null)
    {
        if (new FileInfo(path).Length > TotalLimit + 1048576) throw new InvalidDataException("size");
        using var archive = ZipFile.OpenRead(path);
        if (archive.Entries.Count is 0 or > 1025 || archive.Entries.Any(e => e.Length is <= 0 or > ResourceLimit) ||
            archive.Entries.Sum(e => e.Length) > TotalLimit) throw new InvalidDataException("size");
        var entries = new Dictionary<string,ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var e in archive.Entries)
            if (!entries.TryAdd(e.FullName,e) || e.FullName != "scene.json" &&
                (!e.FullName.StartsWith("assets/",StringComparison.Ordinal) || !ValidAsset(e.FullName["assets/".Length..])))
                throw new InvalidDataException("entry");
        static byte[] Read(ZipArchiveEntry entry)
        {
            var bytes = new byte[checked((int)entry.Length)];
            using var s = entry.Open();
            try { s.ReadExactly(bytes); }
            catch (EndOfStreamException ex) { throw new InvalidDataException("size",ex); }
            if (s.ReadByte() != -1) throw new InvalidDataException("size");
            return bytes;
        }
        if (!entries.TryGetValue("scene.json",out var scene)) throw new InvalidDataException("manifest");
        var manifest = Read(scene);
        if (archive.Comment.StartsWith(DigestPrefix,StringComparison.Ordinal) &&
            archive.Comment != DigestPrefix + Convert.ToHexStringLower(SHA256.HashData(manifest)))
            throw new InvalidDataException("manifest");
        var p = Parse(manifest);
        var keys = Resources(p);
        if (keys.Count > 1024 || entries.Keys.Any(k => k != "scene.json" && !keys.Contains(k["assets/".Length..])))
            throw new InvalidDataException("asset");
        long total = manifest.Length;
        ImportAssets(keys, key =>
        {
            var bytes = entries.TryGetValue("assets/" + key,out var entry) ? Read(entry) : FindOriginal(key,locate);
            if ((total += bytes.Length) > TotalLimit) throw new InvalidDataException("size");
            return bytes;
        });
        return p;
    }

    private void ImportAssets(IEnumerable<string> keys, Func<string,byte[]> read)
    {
        // Verify the whole incoming package before publishing the first resource.
        // Only a single file is decoded at a time, independent of archive size.
        var staged = new Dictionary<string,string>();
        try
        {
            foreach (var key in keys)
            {
                var data = read(key);
                Verify(key, data);
                ValidateAsset(data, Path.GetExtension(key));
                // WebView can be reading the current thumbnail without sharing
                // delete access. Never replace an already identical resource.
                var existing = PathFor(key);
                if (File.Exists(existing) && new FileInfo(existing).Length == data.Length &&
                    File.ReadAllBytes(existing).AsSpan().SequenceEqual(data))
                {
                    _verified[key] = Stamp(existing);
                    continue;
                }
                var pending = existing + "." + CharacterProject.Key() + ".part";
                Directory.CreateDirectory(Path.GetDirectoryName(pending)!);
                staged.Add(key,pending);
                using var sink = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                sink.Write(data);
                sink.Flush(true);
            }
            foreach (var (key,pending) in staged)
            {
                var final = PathFor(key);
                File.Move(pending, final, true);
                _verified[key] = Stamp(final);
            }
        }
        finally
        {
            foreach (var pending in staged.Values) if (File.Exists(pending)) File.Delete(pending);
        }
    }
}
