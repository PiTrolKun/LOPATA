using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string ExportSettings = "export-settings.json";
    private const string ExportTopCollision = "topCollision";
    private const string ExportSideCollision = "sideCollision";
    private const string ExportTerrainScale = "terrainScale";
    private const string ExportCalibration = "calibration";

    internal ThrowingGameExportOptions LoadExportOptions(ThrowingGameProject project)
    {
        var path = Path.Combine(Path.GetDirectoryName(FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id))!, ExportSettings);
        using var file = OpenCollisionDocument(path);
        if (file is not null && file.Length <= MaxFileBytes
            && JsonSerializer.Deserialize<ThrowingGameExportOptions>(file, Json) is { } saved)
            return saved;
        return new()
        {
            FileName = project.Title.Length <= 100 && IsSafeFileName(project.Title) ? project.Title : "Lopatomet",
            Title = project.Title,
            Folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Author = project.Provenance.Author ?? ""
        };
    }

    internal void SaveExportOptions(string projectId, ThrowingGameExportOptions options) =>
        WithStartProject(projectId, manifest =>
        {
            var path = Path.Combine(Path.GetDirectoryName(manifest)!, ExportSettings);
            WriteAtomic(path, file => JsonSerializer.Serialize(file, options, Json), overwrite: true);
            return true;
        });

    internal async Task<(IReadOnlyList<ThrowingGameExportNumber> Fields, string Revision)> ReadExportNumbersAsync(
        string projectId, CancellationToken token)
    {
        using var scope = ManagedWorkStorage.Use(storage ?? ManagedWorkStorage.Current);
        var project = Load(projectId);
        var source = await ReadExportSceneAsync(project, token).ConfigureAwait(false);
        var groups = ExportGroups(project, source);
        return (Numbers(groups).Select(item => item.Field).ToArray(), Revision(groups));
    }

    internal long EstimateExportSourceBytes(string projectId)
    {
        var root = Path.GetDirectoryName(FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId))!;
        return new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions
        { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint })
            .Sum(file => file.Length);
    }

    internal async Task WriteExportSnapshotAsync(string projectId, string data, ThrowingGameExportOptions options,
        string language, CancellationToken token)
    {
        using var sourceScope = ManagedWorkStorage.Use(storage ?? ManagedWorkStorage.Current);
        var original = Load(projectId);
        var source = await ReadExportSceneAsync(original, token).ConfigureAwait(false);
        var groups = ExportGroups(original, source);
        if (options.Values.Count > 0)
        {
            if (options.SettingsRevision != Revision(groups))
                throw new InvalidDataException("ThrowingGames.Export.SettingsChanged");
            var allowed = Numbers(groups).Where(item => item.Field.Editable)
                .ToDictionary(item => item.Field.Key, StringComparer.Ordinal);
            foreach (var (key, value) in options.Values)
            {
                if (!allowed.TryGetValue(key, out var item))
                    throw new InvalidDataException("ThrowingGames.Export.InvalidNumber");
                var replacement = item.Field.Parse(value);
                if (item.Parent is JsonObject obj) obj[item.Name] = replacement;
                else ((JsonArray)item.Parent)[int.Parse(item.Name, CultureInfo.InvariantCulture)] = replacement;
            }
        }

        var stagedStorage = new ManagedWorkStorage(data, () => new StorageCategorySettings());
        var stagedStore = new ThrowingGameProjects(stagedStorage);
        var directory = stagedStorage.LegacyJob(Family, original.Id);
        Directory.CreateDirectory(directory);
        var manifest = Path.Combine(directory, "game" + Extension);
        var originalManifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, original.Id);
        var originalRoot = Path.GetDirectoryName(originalManifest)!;
        var scene = new JsonObject();
        foreach (var (key, value) in groups)
        {
            if (key is ExportTopCollision or ExportSideCollision or ExportTerrainScale or ExportCalibration or WorldKey || value is null) continue;
            scene[key] = value.DeepClone();
        }
        var world = new JsonObject();
        scene[WorldKey] = world;
        var image = GetWorldImagePath(original) ?? throw new InvalidDataException("ThrowingGames.Export.SceneMissing");
        var basis = GetWorldBasisPath(original)!;
        var modelSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source.Scene.SourcePath };
        var variant = ActivePerspective(original);
        world[SourceImageKey] = Path.GetFileName(image);
        Copy(image);
        world[SourceImageNameKey] = "world";
        world[LayoutKey] = JsonSerializer.SerializeToNode(original.WorldLayout, Json);
        world["perspective"] = JsonSerializer.SerializeToNode(source.Scene.Camera.View, Json);
        if (variant != OriginalPerspective)
        {
            world[PerspectiveKey] = variant;
            Copy(basis);
            var selected = PerspectiveVariants(original).Single(item => item.Id == variant);
            world[VariantsKey] = new JsonObject
            {
                [variant] = new JsonObject
                {
                    ["tilt"] = JsonSerializer.SerializeToNode(selected.Tilt, Json),
                    ["fromAi"] = selected.FromAi,
                    ["horizon"] = JsonSerializer.SerializeToNode(selected.Horizon, Json)
                }
            };
        }
        if (!string.Equals(basis, source.Scene.SourcePath, StringComparison.OrdinalIgnoreCase))
        {
            var stagingImage = Path.Combine(Path.GetDirectoryName(data)!, "export-scene.png");
            ThrowingGameExportImage.Copy(source.Scene.SourcePath, stagingImage, token);
            world[ExpandedImageKey] = StoreWorldImage(manifest, stagingImage, WorldExpansionsDirectory, ".png");
            world["expandWorld"] = true;
        }

        var now = DateTimeOffset.UtcNow;
        var publicProvenance = new OutputProvenance
        {
            Scenario = "throwing-games/export/" + (source.Side ? "side" : "top"),
            Author = options.Author.Length == 0 ? null : options.Author,
            CreatedUtc = original.CreatedUtc,
            ExportedUtc = now,
            ModelHistory = "partial-legacy-history"
        };
        _ = publicProvenance.Json();
        var packaged = original with
        {
            Title = options.Title,
            Scene = scene,
            Provenance = publicProvenance with { Scenario = Scenario },
            AutomaticNumber = null
        };
        _ = ReadProjectile(packaged);
        _ = ReadLauncher(packaged);
        _ = ReadCannon(packaged);
        _ = ReadRoundTarget(packaged);
        _ = ReadCamera(packaged, source.Side);
        _ = ReadStartScreen(packaged);
        _ = ReadStandPlacements(packaged, source.Side);
        _ = ReadMusic(packaged);
        var parts = ReadParts(packaged);
        if (ResolveProjectileTextures(original, ReadProjectile(packaged)) is { } textures)
        {
            Copy(textures.Metal);
            Copy(textures.Wood);
        }
        Copy(ResolveRoundTargetFace(original, ReadRoundTarget(packaged)));
        foreach (var texture in parts.SelectMany(part => part.Primitives).Select(primitive => primitive.TextureFile).OfType<string>().Distinct())
            Copy(ResolvePartTexture(original, texture));
        Copy(StartLogoPath(original.Id, ReadStartScreen(packaged)));
        foreach (var track in ReadMusic(packaged).Tracks)
            Copy(GetMusicPath(original.Id, track.Id));
        foreach (var effect in ThrowingGameEffects.Main(source.Side).Concat(ThrowingGameEffects.Optional))
        {
            var settings = ReadEffect(packaged, effect);
            if (settings.Enabled && settings.UseFile && settings.File is { } file)
                Copy(EffectPath(EffectDirectory(originalManifest), effect, file));
        }

        var calibration = groups[ExportCalibration]?.Deserialize<ThrowingGameCalibrationPose>(Json);
        var zones = await LoadObjectZonesAsync(source.Scene, token).ConfigureAwait(false);
        ThrowingGameSideRepairs? repairs = null;
        ThrowingGameSideSceneAssembly? assembly = null;
        if (source.SideData is { } sideData)
        {
            assembly = ThrowingGameSideSceneAssembly.Build(sideData, source.Terrain, token);
            repairs = ReadSideRepairs(original, ThrowingGameSideRepair.Fingerprint(source.Scene, assembly));
            foreach (var imagePath in new[] { repairs.Middle, repairs.Background }.OfType<string>())
                modelSources.Add(imagePath);
        }
        byte[]? accepted = null;
        if (source.Terrain is { } terrain)
        {
            modelSources.Add(terrain.HeightPath);
            modelSources.Add(terrain.DistancePath);
            if (!source.Side) accepted = ThrowingGameCollisionHeightmapArchive.ExportAcceptedMask(terrain, token);
        }
        var knownModels = ExportModels(modelSources).ToHashSet();
        if (ReadMusic(original).Tracks.Any(track => track.Enabled && track.Era is not null))
            knownModels.Add(new(MusicStudioRuntime.Variation, "YuE2 · Studio · Q8_0", "unknown", "music"));
        publicProvenance = publicProvenance with { Models = [.. knownModels.OrderBy(model => model.Role, StringComparer.Ordinal)
            .ThenBy(model => model.Id, StringComparer.Ordinal).ThenBy(model => model.Revision, StringComparer.Ordinal)] };
        _ = publicProvenance.Json();
        packaged = packaged with { Provenance = publicProvenance with { Scenario = Scenario } };
        SaveManifest(manifest, packaged);
        using (ManagedWorkStorage.Use(stagedStorage))
        {
            var stagedScene = await stagedStore.GetCollisionSceneAsync(packaged, token).ConfigureAwait(false);
            if (CollisionIdentity(source.Scene) with { SourceHash = stagedScene.SourceHash } != CollisionIdentity(stagedScene))
                throw new InvalidDataException("ThrowingGames.Export.SceneChanged");
            var stagedTerrain = source.Terrain is { } prepared
                ? ThrowingGameTerrainWork.CopyExportTerrain(prepared, stagedScene, accepted, token) : null;
            if (calibration is not null)
                await stagedStore.SaveCalibrationAsync(stagedScene, calibration, token).ConfigureAwait(false);
            if (zones is not null)
                await stagedStore.SaveObjectZonesAsync(stagedScene, zones, token).ConfigureAwait(false);
            if (source.SideData is { } dataToSave)
            {
                var settings = groups[ExportSideCollision]!.Deserialize<ThrowingGameSideCollisionSettings>(Json)!;
                var edited = dataToSave with { Settings = settings };
                var exportedAssembly = ThrowingGameSideSceneAssembly.Build(edited, stagedTerrain, token);
                if (exportedAssembly.Ground is not { IsValid: true }) throw new InvalidDataException("ThrowingGames.Export.InvalidNumber");
                await stagedStore.SaveSideCollisionAsync(stagedScene, edited, token).ConfigureAwait(false);
                if (repairs is not null && assembly is not null && assembly.Owners.AsSpan().SequenceEqual(exportedAssembly.Owners))
                {
                    var fingerprint = ThrowingGameSideRepair.Fingerprint(stagedScene, exportedAssembly);
                    if (repairs.Middle is { } middle)
                        ThrowingGameExportImage.Copy(middle, stagedStore.SideRepairPath(packaged, fingerprint, ThrowingGameSideRepairLayer.Middle), token);
                    if (repairs.Background is { } background)
                        ThrowingGameExportImage.Copy(background, stagedStore.SideRepairPath(packaged, fingerprint, ThrowingGameSideRepairLayer.Background), token);
                }
            }
            else if (stagedTerrain is { } topTerrain)
            {
                var settings = groups[ExportTopCollision]!.Deserialize<ThrowingGameTopCollisionSettings>(Json)!;
                await stagedStore.SaveTopCollisionAsync(stagedScene, topTerrain, settings, token).ConfigureAwait(false);
            }
        }
        var facts = new ThrowingGameExportManifest(1, projectId, language, options.GameVersion, options.Description, options.Studio,
            publicProvenance);
        await using var metadata = File.Create(Path.Combine(data, ThrowingGameExportManifest.FileName));
        await JsonSerializer.SerializeAsync(metadata, facts, Json, token).ConfigureAwait(false);

        void Copy(string? path)
        {
            token.ThrowIfCancellationRequested();
            if (path is null) return;
            var relative = Path.GetRelativePath(originalRoot, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("ThrowingGames.Export.SceneChanged");
            modelSources.Add(path);
            ThrowingGameExportImage.Copy(path, Path.Combine(directory, relative), token);
        }
    }

    private async Task<ExportScene> ReadExportSceneAsync(ThrowingGameProject project, CancellationToken token)
    {
        var scene = await GetCollisionSceneAsync(project, token).ConfigureAwait(false);
        var work = new ThrowingGameTerrainWork();
        if (scene.Camera.View == ThrowingGamePerspective.Side)
        {
            var sideTerrain = await work.FindSideGeometryAsync(project.Id, scene.SourcePath, scene.Layout, scene.Camera, token).ConfigureAwait(false);
            var side = await LoadSideCollisionAsync(scene, token).ConfigureAwait(false)
                ?? await LoadCompatibleSideCollisionAsync(scene, token).ConfigureAwait(false)
                ?? throw new InvalidDataException("ThrowingGames.Export.SceneMissing");
            return new(scene, sideTerrain, side, null, null);
        }
        var terrain = await work.FindLatestAsync(project.Id, scene.SourcePath, scene.Layout, scene.Camera, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("ThrowingGames.Export.SceneMissing");
        var top = await LoadTopCollisionAsync(scene, terrain, token).ConfigureAwait(false)
            ?? throw new InvalidDataException("ThrowingGames.Export.SceneMissing");
        var calibration = await LoadCalibrationAsync(scene, token).ConfigureAwait(false);
        return new(scene, terrain, null, top, calibration);
    }

    private sealed record ExportScene(ThrowingGameCollisionScene Scene, ThrowingGameTerrainResult? Terrain,
        ThrowingGameSideCollisionData? SideData, ThrowingGameTopCollisionSettings? Top, ThrowingGameCalibrationPose? Calibration)
    {
        internal bool Side => Scene.Camera.View == ThrowingGamePerspective.Side;
    }

    private static JsonObject ExportGroups(ThrowingGameProject project, ExportScene source)
    {
        var side = source.Side;
        var music = ReadMusic(project);
        var group = new JsonObject
        {
            [WorldKey] = Node(project.WorldLayout),
            [ExportTerrainScale] = Node(source.Terrain?.Scale),
            [ExportSideCollision] = Node(source.SideData?.Settings),
            [ExportTopCollision] = Node(source.Top),
            [ExportCalibration] = Node(source.Calibration),
            [ProjectileKey] = Node(ReadProjectile(project)),
            [RoundTargetKey] = Node(ReadRoundTarget(project)),
            [PartsKey] = JsonSerializer.SerializeToNode(ReadParts(project), PartJson),
            [side ? SideStandPlacementsKey : StandPlacementsKey] = Node(ReadStandPlacements(project, side)),
            [side ? SideCameraKey : CameraKey] = Node((ReadCamera(project, side) ?? new()) with { Thumbnails = null }),
            [side ? CannonKey : LauncherKey] = side ? Node(ReadCannon(project)) : Node(ReadLauncher(project)),
            [StartKey] = Node(ReadStartScreen(project)),
            [MusicKey] = Node(music with { Tracks = music.Tracks.Where(track => track.Enabled)
                .Select(track => track with { Era = null, Prompt = null }).ToArray() })
        };
        var effects = new JsonObject();
        foreach (var effect in ThrowingGameEffects.Main(side).Concat(ThrowingGameEffects.Optional))
        {
            var settings = ReadEffect(project, effect);
            if (!settings.Enabled || !settings.UseFile)
                settings = settings with { UseFile = false, File = null, Code = settings.Code ?? ThrowingGameEffects.Preset(effect) };
            effects[effect.ToString()] = Node(settings);
        }
        group[EffectsKey] = effects;
        return group;

        static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Json);
    }

    private static string Revision(JsonObject groups) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(groups, Json)));

    private static IEnumerable<(ThrowingGameExportNumber Field, JsonNode Parent, string Name)> Numbers(JsonObject groups)
    {
        foreach (var (key, value) in groups)
            foreach (var item in Walk(value, groups, key, key, key is not (WorldKey or ExportTerrainScale)))
                yield return item;

        static IEnumerable<(ThrowingGameExportNumber, JsonNode, string)> Walk(
            JsonNode? node, JsonNode parent, string name, string key, bool editable)
        {
            if (node is JsonValue value && value.GetValueKind() == JsonValueKind.Number)
            {
                var raw = value.ToJsonString();
                // Magnitudes expressed with a fractional type can currently have whole-number values.
                var integer = name is "volume" or "points" or "seed" or "count" or "steps" or "index";
                yield return (new(key, name, raw, integer, editable), parent, name);
            }
            else if (node is JsonObject obj)
            {
                foreach (var (child, data) in obj)
                    foreach (var item in Walk(data, obj, child, key + "/" + child,
                        editable && child is not ("file" or "atlas" or "placement")))
                        yield return item;
            }
            else if (node is JsonArray array)
            {
                for (var index = 0; index < array.Count; index++)
                {
                    var child = index.ToString(CultureInfo.InvariantCulture);
                    foreach (var item in Walk(array[index], array, child, key + "/" + child, editable))
                        yield return item;
                }
            }
        }
    }

    private static OutputModelUse[] ExportModels(IEnumerable<string?> paths)
    {
        var models = new HashSet<OutputModelUse>();
        foreach (var path in paths.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var fields = PngTextMetadata.Read(path);
                if (fields.TryGetValue("LOPATA.Provenance", out var raw)
                    && JsonSerializer.Deserialize<OutputProvenance>(raw) is { Models: not null } facts)
                {
                    _ = facts.Json();
                    models.UnionWith(facts.Models);
                }
                if (fields.TryGetValue("LOPATA", out var imageInfo) && JsonNode.Parse(imageInfo) is JsonObject image
                    && image["ModelId"]?.GetValue<string>() is { } id && image["Model"]?.GetValue<string>() is { } name)
                {
                    var model = new OutputModelUse(id, name, image["ModelRevision"]?.GetValue<string>() ?? "unknown", "image");
                    _ = new OutputProvenance { Models = [model] }.Json();
                    models.Add(model);
                }
            }
            catch (Exception error) when (IsUnreadableProject(error) || error is InvalidOperationException or NullReferenceException) { }
        }
        return [.. models];
    }
}
