using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

// The form and imported image have already been saved. Only the optional observation
// belongs to this job. Never reopen the picker or recreate a character on resume.
internal sealed record SongClipReferenceVisionJob(
    string ProjectId, SongClipReference Reference, string SourceHash, bool Russian)
{
    internal const string Kind = "song.clip.direction.reference";
    internal const string Changed = "SongClip.DirRef.SourceChanged";

    internal static async Task<BackgroundOperationState> StartAsync(SongClipStore store, string projectId,
        SongClipReference reference, bool russian, string title, CancellationToken token)
    {
        SongClipDirectionReference.Validate(reference);
        var path = store.Resolve(projectId, reference.File);
        await using var file = File.OpenRead(path);
        if (file.Length is 0 or > ImageLayers.LayerSource.MaxInputBytes)
            throw new InvalidDataException("ImageLayers.InvalidImage");
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token));
        return new() { Kind = Kind, Title = title, Project = projectId,
            Input = JsonSerializer.SerializeToElement(new SongClipReferenceVisionJob(projectId, reference, hash, russian)) };
    }

    internal static SongClipReferenceVisionJob Read(BackgroundOperationState state)
    {
        if (state.Kind != Kind || !Guid.TryParseExact(state.Project, "N", out _)
            || state.Input.Deserialize<SongClipReferenceVisionJob>() is not { Reference.Direction: { Reading: null } } job
            || state.Project != job.ProjectId || job.SourceHash is not { Length: 64 }
            || string.IsNullOrWhiteSpace(job.Reference.File)) throw new InvalidDataException(Changed);
        SongClipDirectionReference.Validate(job.Reference);
        return job;
    }

    private SongClipReference WithReading(SongClipDirectionReading reading)
    {
        var result = Reference with { Direction = Reference.Direction! with { Reading = reading } };
        if (SongClipDirectionReference.Active(result, SourceHash) is null)
            throw new InvalidDataException(Changed);
        return result;
    }

    internal static SongClipReference Result(BackgroundOperationState state)
    {
        var job = Read(state);
        if (state.Phase != BackgroundOperationPhase.Completed ||
            state.Checkpoint?.Deserialize<SongClipDirectionReading>() is not { } reading)
            throw new InvalidDataException(Changed);
        return job.WithReading(reading);
    }

    private SongClipReference Current(SongClipStore store, SongClipDirectionReading? accepted)
    {
        var project = store.Load(ProjectId);
        var original = SongClipReferences.For(project).SingleOrDefault(item => item.File == Reference.File);
        if (project.NewDirection != true || original is null ||
            original != Reference && (accepted is null || original != WithReading(accepted)))
            throw new InvalidDataException(Changed);
        return original;
    }

    internal static async Task<SongClipReference> RunAsync(BackgroundOperationState state, SongClipStore store,
        ManagedModelLibraryStore library, Action<SongClipReference> commit, CancellationToken token,
        Func<SongClipReference, string, ManagedModelLibraryStore, bool, CancellationToken, Task<SongClipDirectionReading>>? analyze = null)
    {
        var job = Read(state);
        var accepted = state.Checkpoint?.Deserialize<SongClipDirectionReading>();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        return await ApplicationBackgroundOperations.RunAsync(Kind, state.Title, job.ProjectId, job, async attempt =>
        {
            try
            {
                var path = store.Resolve(job.ProjectId, job.Reference.File);
                // Keep the image stable until the checked card is saved. An image or
                // draft replaced during a pause cannot receive the old observation.
                await using var file = File.OpenRead(path);
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(file, attempt)) != job.SourceHash)
                    throw new InvalidDataException(Changed);
                job.Current(store, accepted);
                if (accepted is null)
                {
                    var read = analyze ?? SongClipDirectionReference.AnalyzeAsync;
                    var answer = await read(job.Reference, path, library, job.Russian, attempt);
                    job.WithReading(answer);
                    ApplicationBackgroundOperations.Current?.SaveCheckpoint(answer);
                    accepted = answer;
                }
                var result = job.WithReading(accepted);
                var current = job.Current(store, accepted);
                attempt.ThrowIfCancellationRequested();
                if (current != result) commit(result);
                return result;
            }
            catch (OperationCanceledException) when (!attempt.IsCancellationRequested)
            {
                // A declined licence prompt throws cancellation without cancelling
                // the attempt token. Treat this as a user stop, not a pending retry.
                lifetime.Cancel();
                throw;
            }
            // A refused optional reading must release the queue. The manual card is already on disk.
            catch (Exception error) when (error is InvalidDataException or TimeoutException or FileNotFoundException
                or LetItOutMemoryException or LetItOutChatContextException or LetItOutChatIncompleteException)
            {
                throw new BackgroundOperationFailedException(error.Message, error);
            }
        }, lifetime.Token, state);
    }
}
