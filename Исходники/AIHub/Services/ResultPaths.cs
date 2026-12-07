using System.IO;
using AIHub.Models;

namespace AIHub.Services;

internal static class ResultPaths
{
    internal static string Preferred(ResultKind kind, string? fallback = null)
    {
        try
        {
            var configured = new StorageSettingsStore().Read().ResultFolder(kind);
            if (Directory.Exists(configured)) return configured;
        }
        catch (SetupConfigurationReadException) { }
        return fallback ?? string.Empty;
    }
}
