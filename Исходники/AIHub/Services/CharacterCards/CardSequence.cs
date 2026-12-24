using System.IO;
using AIHub.Models;

namespace AIHub.Services.CharacterCards;

// A generated frame is durable before inspection. Only a verified frame can become the next reference.
internal sealed class CardSequence(CardWork work, CardProject project, CardCheckpoint state,
    Func<int, string, CancellationToken, Task<CardInspection>> inspect,
    Func<int, string, string?, CancellationToken, Task<string>> draw,
    Action<CardCheckpoint> checkpoint, Action<int, string> publish)
{
    internal async Task<CardSource> CheckInputAsync(int index, CancellationToken token)
    {
        if (work.Sources[index] is not { } source) throw new InvalidDataException("Visual.MissingImage");
        var cached = state.Inspected[index] ?? source;
        if (cached.Path == source.Path && cached.IsCurrent(project))
            return state.Inspected[index] = cached;
        token.ThrowIfCancellationRequested();
        var result = await inspect(index, source.Path, token);
        var verified = source with { Age = project.Age, Gender = project.Gender, Beige = project.Beige, Check = result };
        state.Inspected[index] = verified;
        checkpoint(state);
        return verified;
    }

    private async Task<string> DrawCheckedAsync(int index, string path, string? traits, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (state.Rendered[index] is null)
            {
                state.Rendered[index] = await draw(index, path, traits, token);
                checkpoint(state);
            }
            token.ThrowIfCancellationRequested();
            var frame = state.Rendered[index]!;
            var review = await inspect(index, frame, token);
            if (review.Matches) return frame;
            var retries = state.RetryCount(index);
            if (retries >= CardCheckpoint.MaxAttempts - 1)
                throw new BackgroundOperationFailedException(review.Reason) { Data = { [nameof(CardSequence)] = index } };

            // Commit a new draw before honouring a pause. Never feed a rejected frame to the artist.
            state.Retries[index] = retries + 1;
            state.Rendered[index] = null;
            checkpoint(state);
        }
    }

    internal async Task<string[]> RunAsync(CancellationToken token)
    {
        int first = Array.FindIndex(work.Sources, s => s is not null);
        if (first < 0 || (work.Sources.Any(s => s?.Photo == true) && work.Sources.Count(s => s is not null) != 1))
            throw new InvalidDataException("Visual.MissingImage");
        for (int i = 0; i < 3; i++)
            if (work.Sources[i] is not null) await CheckInputAsync(i, token);
        for (int i = 0; i < 3; i++)
        {
            token.ThrowIfCancellationRequested();
            if (state.Approved[i] is not { } approved)
            {
                var supplied = state.Inspected[i] is { Photo: false } input ? input : null;
                if (supplied is { Photo: false, Check.Matches: true })
                    approved = supplied.Path;
                else
                {
                    var reference = supplied ?? (i == 0 ? state.Inspected[first] : null);
                    var path = reference?.Path ?? state.Approved[i - 1]!;
                    // The image advances each time. Keep distinctive traits even if an intermediate view hides them.
                    var traits = reference?.Check?.Description;
                    if (string.IsNullOrWhiteSpace(traits)) traits = state.Inspected[first]?.Check?.Description;
                    approved = await DrawCheckedAsync(i, path, traits, token);
                }
                state.Approved[i] = approved;
                checkpoint(state);
            }
            publish(i, approved);
        }
        return state.Approved.Select(path => path!).ToArray();
    }
}
