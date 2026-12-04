using AIHub.Models;

namespace AIHub.Services;

public sealed class StorageSettingsStore
{
    public StorageSettings LoadOrCreate() => Read();

    internal StorageSettings Read() =>
        SetupConfigurationFile.Read<StorageSettings>(AppDataPaths.StorageSettingsPath, Valid) ?? new();

    public void Save(StorageSettings settings) => Save(settings, recover: false);

    internal void Save(StorageSettings settings, bool recover) =>
        SetupConfigurationFile.Save(AppDataPaths.StorageSettingsPath, settings, recover, Valid);

    private static bool Valid(StorageSettings settings) =>
        ValidCategory(settings.Models) && ValidCategory(settings.Results);

    private static bool ValidCategory(StorageCategorySettings? category) =>
        category?.Locations is { } locations && locations.All(location => location?.Path is not null);
}
