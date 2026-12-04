using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed class SetupConfigurationReadException(string path, bool damaged, Exception cause) :
    IOException(damaged ? "Invalid configuration: " + path : "Configuration is unavailable: " + path, cause)
{
    internal string ConfigurationPath { get; } = path;
    internal bool Damaged { get; } = damaged;
}

internal static class SetupConfigurationFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    internal static T? Read<T>(string path, Func<T, bool>? validate = null) where T : class
    {
        try
        {
            SafeUpdatePath.RejectLinks(path);
            using var file = File.OpenRead(path);
            var value = JsonSerializer.Deserialize<T>(file, Options);
            if (value is null || validate?.Invoke(value) == false)
                throw new JsonException("Invalid configuration values.");
            return value;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException error) { throw new SetupConfigurationReadException(path, damaged: true, error); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { throw new SetupConfigurationReadException(path, damaged: false, error); }
    }

    internal static void Save<T>(string path, T value, bool recover, Func<T, bool>? validate = null) where T : class
    {
        if (validate?.Invoke(value) == false) throw new InvalidDataException("Invalid configuration values.");
        SafeUpdatePath.RejectLinks(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string? preserved = null;
        var exists = true;
        try { exists = Read(path, validate) is not null; }
        catch (SetupConfigurationReadException error) when (recover && error.Damaged)
        { preserved = path + ".damaged-" + Guid.NewGuid().ToString("N"); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, value, Options);
                output.Flush(true);
            }
            if (preserved is not null) File.Replace(temporary, path, preserved);
            else File.Move(temporary, path, overwrite: exists);
        }
        finally { File.Delete(temporary); }
    }
}
