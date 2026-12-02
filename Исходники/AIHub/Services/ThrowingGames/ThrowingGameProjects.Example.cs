using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameExample
{
    internal const string Id = "lopatomet-demo";
    private static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "Examples", "ThrowingGames");
    internal static string ArchivePath => Path.Combine(DirectoryPath, "project.zip");
    internal static string ExecutablePath => Path.Combine(DirectoryPath, "LOPATA-Lopatomet-Demo.exe");
}

internal sealed partial class ThrowingGameProjects
{
    private const string PreviousExampleSuffix = ".example-reset-previous";

    internal ThrowingGameProject CreateExample(string archive, CancellationToken token)
    {
        var work = storage ?? ManagedWorkStorage.Current;
        var id = Guid.NewGuid().ToString("N");
        var destination = work.Job(Family, id);
        return InstallExample(archive, destination, id, reset: false, token);
    }

    internal ThrowingGameProject ResetExample(string id, string archive, CancellationToken token)
    {
        var current = FindProjectFile(storage ?? ManagedWorkStorage.Current, id);
        return InstallExample(archive, Path.GetDirectoryName(current)!, id, reset: true, token);
    }

    private static ThrowingGameProject InstallExample(string archive, string destination, string id, bool reset,
        CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(archive);
        SafeUpdatePath.RejectLinks(destination);
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, ".example-" + Guid.NewGuid().ToString("N"));
        var previous = destination + PreviousExampleSuffix;
        Directory.CreateDirectory(staging);
        try
        {
            ZipFile.ExtractToDirectory(archive, staging);
            token.ThrowIfCancellationRequested();
            var seedPath = Path.Combine(staging, "game" + Extension);
            using var seed = OpenCollisionDocument(seedPath) ?? throw new InvalidDataException("Missing example manifest.");
            if (seed.Length is 0 or > MaxFileBytes
                || JsonSerializer.Deserialize<ThrowingGameProject>(seed, Json) is not { } parsed || !IsProjectId(parsed.Id))
                throw new InvalidDataException("Invalid example manifest.");
            seed.Dispose();
            var example = ReadProject(parsed.Id, seedPath);
            if (!IsSafeFileName(example.Title)) throw new InvalidDataException("Invalid example title.");

            RebaseExampleCollision(Path.Combine(staging, "collision"), example.Id, id, token);
            ThrowingGameTerrainWork.RebaseExampleTerrain(Path.Combine(staging, "terrain"), example.Id, id);

            using var projectLock = new ProjectExampleLock(id);
            var project = example with { Id = id, ExampleId = ThrowingGameExample.Id };
            var filename = example.Title + Extension;
            if (reset)
            {
                var oldPath = Directory.EnumerateFiles(destination, "*" + Extension).Single();
                var current = ReadProject(id, oldPath);
                if (current.ExampleId != ThrowingGameExample.Id)
                    throw new InvalidDataException("This project is not a copy of the bundled example.");
                filename = Path.GetFileName(oldPath);
                project = project with
                {
                    Title = current.Title,
                    Provenance = example.Provenance with { CreatedUtc = current.CreatedUtc }
                };
                var ranking = Path.Combine(destination, "local-ranking.json");
                SafeUpdatePath.RejectLinks(ranking);
                if (File.Exists(ranking)) File.Copy(ranking, Path.Combine(staging, "local-ranking.json"));
            }
            else
            {
                project = project with { Provenance = example.Provenance with { CreatedUtc = DateTimeOffset.UtcNow } };
            }

            File.Delete(seedPath);
            SaveManifest(Path.Combine(staging, filename), project);
            token.ThrowIfCancellationRequested();
            if (reset)
            {
                DiscardExampleStage(previous);
                Directory.Move(destination, previous);
            }
            try
            {
                Directory.Move(staging, destination);
            }
            catch
            {
                if (reset && !Directory.Exists(destination)) Directory.Move(previous, destination);
                throw;
            }
            if (reset) DiscardExampleStage(previous);
            return project;
        }
        finally { DiscardExampleStage(staging); }
    }

    private static void RebaseExampleCollision(string root, string sourceId, string projectId, CancellationToken token)
    {
        if (!Directory.Exists(root)) return;
        foreach (var directory in Directory.GetDirectories(root))
        {
            foreach (var path in Directory.GetFiles(directory))
            {
                switch (Path.GetFileName(path))
                {
                    case "masks.side": Rebase<CollisionSideHeader>(path); break;
                    case ObjectZonesFile: Rebase<ThrowingGameObjectZones>(path); break;
                    default: throw new InvalidDataException("Unexpected example collision file.");
                }
            }
            Directory.Delete(directory);
        }

        void Rebase<T>(string path) where T : class
        {
            using var input = File.OpenRead(path);
            Span<byte> prefix = stackalloc byte[CollisionMagic.Length + sizeof(int)];
            input.ReadExactly(prefix);
            var length = BinaryPrimitives.ReadInt32LittleEndian(prefix[CollisionMagic.Length..]);
            if (!prefix[..CollisionMagic.Length].SequenceEqual(CollisionMagic) || length is < 1 or > MaxFileBytes)
                throw new InvalidDataException("Invalid example collision header.");
            var header = new byte[length];
            input.ReadExactly(header);
            var document = JsonSerializer.Deserialize<CollisionDocument<T>>(header, Json);
            if (document?.Scene is not { } scene || scene.ProjectId != sourceId
                || CollisionKey(scene) != Path.GetFileName(Path.GetDirectoryName(path)))
                throw new InvalidDataException("Invalid example collision identity.");
            var payload = new byte[checked((int)(input.Length - input.Position))];
            input.ReadExactly(payload);
            input.Dispose();
            var copied = scene with { ProjectId = projectId };
            var destination = Path.Combine(root, CollisionKey(copied), Path.GetFileName(path));
            WriteCollisionDocument(destination, document with { Scene = copied }, payload, token);
            File.Delete(path);
        }
    }

    private static IEnumerable<string> RecoverableExampleIds(ManagedWorkStorage work)
    {
        var root = Path.GetDirectoryName(work.LegacyJob(Family, Guid.Empty.ToString("N")))!;
        return Directory.Exists(root)
            ? Directory.EnumerateDirectories(root, "*" + PreviousExampleSuffix)
                .Select(path => Path.GetFileName(path)[..^PreviousExampleSuffix.Length])
            : [];
    }

    private static void RecoverExampleReset(string directory, string id)
    {
        if (Directory.Exists(directory)) return;
        var previous = directory + PreviousExampleSuffix;
        if (!Directory.Exists(previous)) return;
        SafeUpdatePath.RejectLinks(previous);
        using var projectLock = new ProjectExampleLock(id);
        if (Directory.Exists(directory) || !Directory.Exists(previous)) return;
        var manifests = Directory.GetFiles(previous, "*" + Extension);
        if (manifests is not [var manifest] || ReadProject(id, manifest).ExampleId != ThrowingGameExample.Id)
            throw new InvalidDataException("Invalid example recovery directory.");
        Directory.Move(previous, directory);
    }

    private sealed class ProjectExampleLock : IDisposable
    {
        private readonly Mutex _mutex;

        internal ProjectExampleLock(string id)
        {
            _mutex = new(false, @"Local\LOPATA-ThrowingGameProject-" + id);
            try
            {
                if (_mutex.WaitOne(TimeSpan.FromSeconds(10))) return;
            }
            catch (AbandonedMutexException) { return; }
            _mutex.Dispose();
            throw new IOException("The example project is busy.");
        }

        public void Dispose()
        {
            _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }

    private static void DiscardExampleStage(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            SafeUpdatePath.RejectLinks(path);
            Directory.Delete(path, recursive: true);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Throwing game example cleanup: {0}.", error.GetType().Name);
        }
    }
}
