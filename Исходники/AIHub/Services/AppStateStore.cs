using AIHub.Models;

namespace AIHub.Services;

public sealed class AppStateStore
{
    public AppState LoadOrCreate() => SetupConfigurationFile.Read<AppState>(AppDataPaths.StatePath) ?? new();

    public void Save(AppState state) => Save(state, recover: false);

    internal void Save(AppState state, bool recover) => SetupConfigurationFile.Save(AppDataPaths.StatePath, state, recover);
}
