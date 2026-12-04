using System.Diagnostics;
using System.IO;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed class ManagedTemporaryWorkspace(string path, IDisposable reservation) : IDisposable
{
    internal string Path { get; } = path;

    internal static ManagedTemporaryWorkspace Create(string family, long bytes)
    {
        string? folder = null;
        IDisposable? lease = null;
        try
        {
            using var pinned = ManagedWorkStorage.Current.PinSettings();
            var storage = ManagedWorkStorage.Current;
            folder = storage.ConfiguredRoot;
            folder = storage.Temporary(System.IO.Path.Combine(family, Guid.NewGuid().ToString("N")));
            lease = storage.Reserve(folder, bytes, temporary: true);
            Directory.CreateDirectory(folder);
            return new(folder, lease);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            lease?.Dispose();
            throw new TemporaryWorkspaceException(folder, error);
        }
    }

    public void Dispose()
    {
        try
        {
            SafeUpdatePath.RejectLinks(Path);
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Trace.TraceWarning("Temporary workspace cleanup for {0}: {1}", Path, error.Message);
        }
        finally { reservation.Dispose(); }
    }
}

internal sealed class TemporaryWorkspaceException(string? path, Exception cause) :
    IOException(path is null ? cause.Message : $"{path}{Environment.NewLine}{cause.Message}", cause);
