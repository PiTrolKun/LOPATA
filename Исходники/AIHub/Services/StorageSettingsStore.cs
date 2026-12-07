using AIHub.Models;

namespace AIHub.Services;

public sealed class StorageSettingsStore
{
    public StorageSettings LoadOrCreate() => Read();

    internal StorageSettings Read()
    {
        var settings = SetupConfigurationFile.Read<StorageSettings>(AppDataPaths.StorageSettingsPath, Valid) ?? new();
        RemoveObsoleteLimits(settings);
        return settings;
    }

    public void Save(StorageSettings settings) => Save(settings, recover: false);

    internal void Save(StorageSettings settings, bool recover)
    {
        RemoveObsoleteLimits(settings);
        SetupConfigurationFile.Save(AppDataPaths.StorageSettingsPath, settings, recover, Valid);
    }

    private static void RemoveObsoleteLimits(StorageSettings settings)
    {
        foreach (var category in new[] { settings.Models, settings.Results })
        {
            category.TotalLimitGb = 0;
            category.TemporaryOverflowGb = 0;
            category.AllowTemporaryOverflow = false;
            foreach (var location in category.Locations) location.LimitGb = 0;
        }
    }

    private static bool Valid(StorageSettings settings) =>
        ValidCategory(settings.Models) && ValidCategory(settings.Results) && settings.ResultFolders is not null;

    private static bool ValidCategory(StorageCategorySettings? category) =>
        category?.Locations is { } locations && locations.All(location => location?.Path is not null);
}
