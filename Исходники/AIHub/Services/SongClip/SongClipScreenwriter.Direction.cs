using System.IO;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipScreenwriter
{
    private string? _storyFolder;
    internal SongClipDirectionStory? PendingStory { get; private set; }

    internal async Task<bool> RestoreStoryReviewAsync(CancellationToken token)
    {
        if (!attempt.NewDirection || State is not null ||
            !Directory.Exists(store.Resolve(attempt.ProjectId, "direction/review"))) return false;
        var source = await SongClipDirectionStory.InputKeyAsync(attempt, store, token);
        var folder = store.Resolve(attempt.ProjectId, "direction/review/" + source);
        var path = Path.Combine(folder, "story.json");
        if (!File.Exists(path)) return false;
        var saved = await SongClipDirectionFiles.ReadAsync<SongClipDirectionStory>(path, source, token);
        saved.Validate(source, false);
        if (saved.Approved) return false;
        _storyFolder = folder;
        PendingStory = saved;
        return true;
    }

    internal void SaveStory(string value, bool approve)
    {
        if (PendingStory is not { Approved: false } story || _storyFolder is null)
            throw new InvalidOperationException(SongClipMontageProtocol.Mismatch);
        var saved = story.SaveReview(_storyFolder, value, approve);
        PendingStory = approve ? null : saved;
    }

    // Return to the workspace before asking for approval. No background job or GPU waits for the user.
    internal async Task<bool> PrepareDirectionAsync(SongClipScreenwriterModel model, string planner, bool russian,
        Action<double, string> report, CancellationToken token)
    {
        await TryLoadAsync(token);
        if (State is not null) return true;
        var source = await SongClipDirectionStory.InputKeyAsync(attempt, store, token);
        var folder = _storyFolder = store.Resolve(attempt.ProjectId, "direction/review/" + source);
        var analysis = await H3MontageRunner.AnalyzeForScreenwriterAsync(attempt, store, folder, report, token);
        await model.DisposeAsync();
        var story = await SongClipDirectionStory.EnsureAsync(folder, source, attempt, analysis, true, russian, report, token);
        if (!story.Approved)
        {
            PendingStory = story;
            return false;
        }
        PendingStory = null;
        async Task<VideoPreparation.VideoStructuredAnswer> Generate(string system, string body, object schema,
            int reserve, CancellationToken ct)
        {
            await model.WarmAsync(attempt, planner, ct);
            return await model.GenerateAsync(system, body, schema, reserve, ct);
        }

        var production = await SongClipDirectionProduction.MakeBoardAsync(folder, story, attempt, analysis, planner,
            Generate, report, token);
        var prepared = production.Board.Analysis;
        var binding = await SourceBindingAsync(attempt, store, prepared, token);
        token.ThrowIfCancellationRequested();
        State = new()
        {
            Analysis = prepared, SourceBinding = binding, BindingSettings = PlanningInput(attempt.Settings),
            Direction = production
        };
        Save();
        return true;
    }
}
