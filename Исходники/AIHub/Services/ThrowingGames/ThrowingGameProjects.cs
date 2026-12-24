using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Lopata.Updates;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGamePerspective { Side, Top }

internal sealed record ThrowingGameWorldSettings(ThrowingGamePerspective? Perspective = null, bool ExpandWorld = false,
    bool CorrectPerspective = false, bool RefineWithAi = false);

internal sealed record ThrowingGameProject
{
    public required int Schema { get; init; }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string ImageModelId { get; init; } = VisualComponents.Turbo;
    public required OutputProvenance Provenance { get; init; }
    public JsonObject Scene { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? AutomaticNumber { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExampleId { get; init; }

    [JsonIgnore]
    public DateTimeOffset CreatedUtc => Provenance.CreatedUtc.GetValueOrDefault();

    [JsonIgnore]
    public ThrowingGameWorldSettings WorldSettings => ThrowingGameProjects.ReadWorldSettings(this);

    [JsonIgnore]
    public string? WorldImageName => ThrowingGameProjects.ReadWorldImageName(this);

    [JsonIgnore]
    public ThrowingGameLayout WorldLayout => ThrowingGameProjects.ReadWorldLayout(this);
}

internal sealed partial class ThrowingGameProjects(ManagedWorkStorage? storage = null)
{
    internal const string Extension = ".LOPATAGUN";
    internal const int MaxTitleLength = 160;

    private const string Family = "ThrowingGames/Projects";
    private const string Scenario = "throwing-games/project";
    private const string WorldKey = "world";
    private const string SourceImageKey = "sourceImage";
    private const string SourceImageNameKey = "sourceImageName";
    private const string WorldImagesDirectory = "world-images";
    private const string TimestampFormat = "yyyy-MM-dd_HH-mm-ss";
    private const string NumberSeparator = " - ";
    private const int CurrentSchema = 1;
    // Keep the entire scene in one atomic manifest, including up to 64 parts with 64 primitives each.
    private const int MaxFileBytes = 3 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<ThrowingGamePerspective>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    internal IReadOnlyList<ThrowingGameProject> List() =>
        ReadProjects(storage ?? ManagedWorkStorage.Current)
            .OrderByDescending(project => project.CreatedUtc)
            .ThenBy(project => project.Id, StringComparer.Ordinal)
            .ToArray();

    private static IEnumerable<ThrowingGameProject> ReadProjects(ManagedWorkStorage work)
    {
        foreach (var (id, path) in ProjectFiles(work))
        {
            ThrowingGameProject project;
            try
            {
                project = ReadProject(id, path);
            }
            catch (Exception error) when (IsUnreadableProject(error))
            {
                TraceUnreadableProject(id, error);
                continue;
            }
            yield return project;
        }
    }

    internal static bool IsValidRequestedTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) || IsSafeFileName(title.Trim());

    internal ThrowingGameProject Create(string? title, string? author = null)
    {
        if (!IsValidRequestedTitle(title))
            throw new ArgumentException("Некорректное название проекта.", nameof(title));

        var work = storage ?? ManagedWorkStorage.Current;
        var createdUtc = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(title))
            return SaveNew(work, title.Trim(), author, createdUtc);

        // Hold the number through the final file move, including when another app process creates a draft.
        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProjects");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                throw new IOException("Список проектов занят.");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }

        try
        {
            var previousNumber = ReadProjects(work).Select(project => project.AutomaticNumber ?? 0).DefaultIfEmpty().Max();
            if (previousNumber == long.MaxValue) throw new IOException("Номера проектов закончились.");
            var number = previousNumber + 1;
            var automaticTitle = createdUtc.ToLocalTime().ToString(TimestampFormat, CultureInfo.InvariantCulture)
                + NumberSeparator + number.ToString("D3", CultureInfo.InvariantCulture);
            return SaveNew(work, automaticTitle, author, createdUtc, number);
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static ThrowingGameProject SaveNew(ManagedWorkStorage work, string title, string? author,
        DateTimeOffset createdUtc, long? automaticNumber = null)
    {
        var project = new ThrowingGameProject
        {
            Schema = CurrentSchema,
            Id = Guid.NewGuid().ToString("N"),
            Title = title,
            AutomaticNumber = automaticNumber,
            Provenance = new OutputProvenance
            {
                Scenario = Scenario,
                Author = string.IsNullOrWhiteSpace(author) ? null : author.Trim(),
                CreatedUtc = createdUtc,
                ExportedUtc = createdUtc
            }
        };

        var directory = work.Job(Family, project.Id);
        Directory.CreateDirectory(directory);
        SaveManifest(Path.Combine(directory, title + Extension), project);
        return project;
    }

    internal static bool SupportsImageModel(string id) => id is VisualComponents.Turbo or VisualComponents.Realism;

    internal static AIHub.Models.ImageGenerationModel ImageModel(string id) => SupportsImageModel(id)
        ? ImageGenerationCatalog.Get(id) : throw new InvalidDataException("Generation.InvalidInput");

    internal ThrowingGameProject SaveImageModel(ThrowingGameProject project, string modelId)
    {
        if (!SupportsImageModel(modelId)) throw new ArgumentOutOfRangeException(nameof(modelId));
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + project.Id);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Проект занят.");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
        try
        {
            var updated = ReadProject(project.Id, manifest) with { ImageModelId = modelId };
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal ThrowingGameProject Load(string id)
    {
        var path = FindProjectFile(storage ?? ManagedWorkStorage.Current, id);
        return ReadProject(id, path);
    }

    internal static ThrowingGameWorldSettings ReadWorldSettings(ThrowingGameProject project) =>
        ReadWorld(project)?.Deserialize<ThrowingGameWorldSettings>(Json) ?? new();

    internal static string? ReadWorldImageName(ThrowingGameProject project) =>
        ReadWorld(project)?[SourceImageNameKey] is JsonValue value && value.TryGetValue<string>(out var name)
            ? Path.GetFileName(name)
            : null;

    internal string? GetWorldImagePath(ThrowingGameProject project) =>
        GetWorldAssetPath(project, SourceImageKey, WorldImagesDirectory, @"\A[0-9a-f]{64}\.(png|jpg|bmp|tif|gif)\z");

    private string? GetWorldAssetPath(ThrowingGameProject project, string key, string directory, string namePattern)
    {
        if (ReadWorld(project)?[key] is not { } image) return null;
        if (image is not JsonValue value || !value.TryGetValue<string>(out var name)
            || !Regex.IsMatch(name, namePattern))
            throw new InvalidDataException("Некорректная ссылка на изображение мира.");

        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        var path = WorldImagePath(manifest, directory, name);
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("Изображение мира отсутствует в папке проекта.", path);

        return path;
    }

    internal ThrowingGameProject SaveWorld(ThrowingGameProject project, ThrowingGameWorldSettings settings, string? newImagePath,
        ThrowingGameLayout? layout = null, string? expandedImagePath = null, bool useOriginalImage = false,
        ThrowingGamePerspectiveChange? perspective = null)
    {
        if (!IsProjectId(project.Id))
            throw new InvalidDataException("Некорректный идентификатор проекта.");
        if (settings.Perspective is not (null or ThrowingGamePerspective.Side or ThrowingGamePerspective.Top))
            throw new ArgumentException("Некорректный вид игрового мира.", nameof(settings));
        if (layout is not null && !IsValidWorldLayout(layout))
            throw new ArgumentOutOfRangeException(nameof(layout), "Область кадра или положение игровых объектов выходит за границы мира.");
        if (useOriginalImage && expandedImagePath is not null)
            throw new ArgumentException("Нужно выбрать одно изображение мира.", nameof(expandedImagePath));

        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + project.Id);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                throw new IOException("Проект занят.");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }

        try
        {
            var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
            var current = ReadProject(project.Id, manifest);
            if ((layout is not null || perspective is not null)
                && (ActivePerspective(current) != ActivePerspective(project)
                    || !JsonNode.DeepEquals(ReadWorld(current)?[SourceImageKey], ReadWorld(project)?[SourceImageKey])
                    || !JsonNode.DeepEquals(ReadWorld(current)?[ExpandedImageKey], ReadWorld(project)?[ExpandedImageKey])))
                throw new InvalidDataException("Фон проекта изменился в другом окне.");
            var updated = current with { Scene = (JsonObject)current.Scene.DeepClone() };
            var world = ReadWorld(updated);
            if (world is null)
            {
                world = new JsonObject();
                updated.Scene[WorldKey] = world;
            }

            var values = JsonSerializer.SerializeToNode(settings, Json)!.AsObject();
            foreach (var (key, value) in values)
                world[key] = value?.DeepClone();

            if (newImagePath is not null)
            {
                var sourceName = StoreWorldImage(manifest, newImagePath, WorldImagesDirectory);
                if (world[SourceImageKey] is not JsonValue previousSource
                    || !previousSource.TryGetValue<string>(out var previousName) || sourceName != previousName)
                {
                    ResetWorldLayout(world);
                    ResetPerspective(world);
                }

                world[SourceImageKey] = sourceName;
                world[SourceImageNameKey] = Path.GetFileName(newImagePath);
            }

            SaveWorldLayout(world, manifest, layout, expandedImagePath, useOriginalImage);
            if (perspective is not null) SelectPerspective(world, manifest, perspective);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static JsonObject? ReadWorld(ThrowingGameProject project) =>
        project.Scene[WorldKey] switch
        {
            null => null,
            JsonObject world => world,
            _ => throw new InvalidDataException("Некорректные настройки игрового мира.")
        };

    private static string StoreWorldImage(string manifest, string source, string directory, string? requiredExtension = null,
        string? expectedName = null)
    {
        using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var extension = ReadImageExtension(file);
        if (requiredExtension is not null && extension != requiredExtension)
            throw new InvalidDataException("Расширенный мир должен быть изображением PNG.");
        var checksum = Convert.ToHexStringLower(SHA256.HashData(file));
        var name = checksum + extension;
        if (expectedName is not null && !string.Equals(name, expectedName, StringComparison.Ordinal))
            throw new InvalidDataException("Содержимое выбранного изображения изменилось.");
        var target = WorldImagePath(manifest, directory, name);
        SafeUpdatePath.RejectLinks(target);
        if (File.Exists(target))
        {
            using var existing = File.OpenRead(target);
            if (Convert.ToHexStringLower(SHA256.HashData(existing)) != checksum)
                throw new InvalidDataException("Сохранённая копия изображения мира повреждена.");
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            file.Position = 0;
            WriteAtomic(target, file.CopyTo);
        }

        return name;
    }

    private static string WorldImagePath(string manifest, string directory, string name) =>
        Path.Combine(Path.GetDirectoryName(manifest)!, directory, name);

    private static string ReadImageExtension(Stream file)
    {
        Span<byte> buffer = stackalloc byte[8];
        ReadOnlySpan<byte> header = buffer[..file.ReadAtLeast(buffer, buffer.Length, false)];
        file.Position = 0;
        if (header.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return ".png";
        if (header.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return ".jpg";
        if (header.StartsWith("BM"u8)) return ".bmp";
        if (header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8)) return ".tif";
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return ".gif";
        throw new InvalidDataException("Файл должен быть изображением PNG, JPEG, BMP, TIFF или GIF.");
    }

    private static IEnumerable<(string Id, string Path)> ProjectFiles(ManagedWorkStorage work)
    {
        foreach (var id in work.Jobs(Family).Concat(RecoverableExampleIds(work)).Distinct(StringComparer.Ordinal))
        {
            if (!IsProjectId(id)) continue;
            string path;
            try
            {
                path = FindProjectFile(work, id);
            }
            catch (Exception error) when (IsUnreadableProject(error))
            {
                TraceUnreadableProject(id, error);
                continue;
            }

            yield return (id, path);
        }
    }

    private static string FindProjectFile(ManagedWorkStorage work, string id)
    {
        if (!IsProjectId(id))
            throw new InvalidDataException("Некорректный идентификатор проекта.");

        var directory = work.ManagedFolder(Family, id) ?? work.LegacyJob(Family, id);
        if (!Path.IsPathFullyQualified(directory))
            throw new InvalidDataException("Некорректный путь к проекту.");

        SafeUpdatePath.RejectLinks(directory);
        RecoverExampleReset(directory, id);
        var files = Directory.EnumerateFiles(directory, "*" + Extension).Take(2).ToArray();
        if (files.Length != 1)
            throw new InvalidDataException("В папке проекта ожидается один файл " + Extension + ".");

        return files[0];
    }

    private static ThrowingGameProject ReadProject(string id, string path)
    {
        SafeUpdatePath.RejectLinks(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is > MaxFileBytes or 0)
            throw new InvalidDataException("Некорректный размер файла проекта.");

        var project = JsonSerializer.Deserialize<ThrowingGameProject>(file, Json);
        if (project is not { Schema: CurrentSchema, Scene: not null, Provenance: { Program: "LOPATA", Scenario: Scenario, CreatedUtc: not null } }
            || project.Id != id || !IsValidTitle(project.Title) || project.CreatedUtc == default
            || !SupportsImageModel(project.ImageModelId) || project.AutomaticNumber is <= 0
            || string.IsNullOrWhiteSpace(project.Provenance.ProgramVersion))
            throw new InvalidDataException("Некорректный или неподдерживаемый проект.");

        return project;
    }

    private static void SaveManifest(string path, ThrowingGameProject project, bool overwrite = false)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(project, Json);
        if (data.Length > MaxFileBytes)
            throw new InvalidDataException("Сведения о проекте слишком велики.");
        WriteAtomic(path, file => file.Write(data), overwrite);
    }

    private static void WriteAtomic(string path, Action<FileStream> write, bool overwrite = false)
    {
        SafeUpdatePath.RejectLinks(path);
        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var ownsStaging = false;
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                ownsStaging = true;
                write(file);
                file.Flush(flushToDisk: true);
            }

            File.Move(staging, path, overwrite);
        }
        finally
        {
            if (ownsStaging) File.Delete(staging);
        }
    }

    private static bool IsSafeFileName(string title)
    {
        if (!IsValidTitle(title) || title.EndsWith('.') || title.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        var stem = title.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            && !Regex.IsMatch(stem, @"^(COM|LPT)[0-9¹²³]$");
    }

    private static bool IsUnreadableProject(Exception error) =>
        error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException;

    private static void TraceUnreadableProject(string id, Exception error) =>
        Trace.TraceWarning("Throwing game project {0} could not be loaded ({1}).", id, error.GetType().Name);

    private static bool IsProjectId(string id) =>
        Guid.TryParseExact(id, "N", out var value) && value != Guid.Empty && id == value.ToString("N");

    private static bool IsValidTitle(string? title) =>
        title is { Length: > 0 and <= MaxTitleLength } && !string.IsNullOrWhiteSpace(title) && !title.Any(char.IsControl);
}
