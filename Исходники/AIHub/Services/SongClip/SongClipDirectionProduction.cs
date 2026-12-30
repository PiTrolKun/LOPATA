using System.IO;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

internal sealed record SongClipDirectionProduction(SongClipDirectionStory Story,
    SongClipDirectionBoard.Prepared Board)
{
    internal const string Instructions = """
        Follow each slot's approvedScene. Use its medium and show its action in that slot only. The full story
        supplies context, never a request to retell the ending in each batch. Do not advance to future events.
        H3 renders one uninterrupted shot at a time.
        It sees only that shot, the shared style, its audio, selected images and sometimes the previous frame.
        Express the current action and all visible consequences of earlier changes explicitly in this shot.
        Never put internal IDs, camera instructions for other shots, speaker labels, notes or story text into a prompt.
        Keep globalStyle compatible with every scene. Put each intended style change in the individual shots.
        User constraints and the timed vocal direction take priority over a conflicting suggestion in the story.
        Honor strict reference traits across styles. If the user requests a change, keep the changed state.
        Show the performer only where the current action needs them. Use the actual subject index for each image.
        For a portrait linked to a group, tag each visible participant at their entrance, including a partner who
        appears later in the shot. Omit any absent partner's picture and tag in solo views. Cut on cast changes.
        For inserts showing isolated clothing or objects without a person, describe the materials directly.
        Do not name an absent performer or select their portrait even if the clothes belong to them.
        """;
    internal string Context(SongClipAttempt attempt, SongClipMontageSlot[]? slots = null) =>
        "Approved story for the whole film:\n" + Story.Text
        + "\nReference constraints:\n" + SongClipDirectionReference.Context(attempt)
        + (slots is null ? "" : "\nCurrent approvedScene:\n" + Board.Hints(slots));

    internal static async Task<SongClipDirectionProduction> MakeBoardAsync(string folder,
        SongClipDirectionStory story, SongClipAttempt attempt, SongClipMontageAnalysis analysis,
        string planner, Func<string, string, object, int, CancellationToken, Task<VideoStructuredAnswer>> generate,
        Action<double, string> report, CancellationToken token)
    {
        story.Validate(story.Source, true);
        var key = SongClipMontageProtocol.Hash(new { story, analysis, planner, attempt.ConfirmedTiming, version = 1 });
        var boardFile = Path.Combine(folder, key + ".board.json");
        var partialFile = Path.Combine(folder, key + ".progress.json");
        if (File.Exists(boardFile))
        {
            var loaded = await SongClipDirectionFiles.ReadAsync<SongClipDirectionBoard.Prepared>(boardFile, key, token);
            loaded.Validate(analysis);
            return new(story, loaded);
        }
        report(0, "SongClip.Direction.Board");
        var unfinished = File.Exists(partialFile)
            ? await SongClipDirectionFiles.ReadAsync<SongClipDirectionBoard.Partial>(partialFile, key, token) : null;
        var policy = unfinished is null
            ? await SongClipVocalFrame.ReadPolicyAsync(attempt, story, generate, token)
            : unfinished.VocalPolicy;
        var board = await SongClipDirectionBoard.CreateAsync(attempt, analysis, story.Text,
            SongClipDirectionReference.Context(attempt), generate, token, unfinished,
            part => SongClipDirectionFiles.Write(partialFile, key, part), report, requireScore: true, vocalPolicy: policy);
        board.Validate(analysis);
        token.ThrowIfCancellationRequested();
        SongClipDirectionFiles.Write(boardFile, key, board);
        return new(story, board);
    }

    private static string AutoFolder(SongClipAttempt attempt, SongClipStore store) =>
        store.Resolve(attempt.ProjectId, "direction/" + Guid.ParseExact(attempt.Id, "N").ToString("N"));

    internal static async Task<SongClipMontagePlan> AutomaticAsync(SongClipAttempt attempt, SongClipStore store,
        string job, SongClipMontageAnalysis analysis, string? plannerId, Action<double, string> report, CancellationToken token)
    {
        var folder = AutoFolder(attempt, store);
        var input = await SongClipMontagePlanning.PrepareAsync(attempt, store, analysis, token, plannerId);
        var story = await SongClipDirectionStory.EnsureAsync(folder, input, attempt, analysis, false, false, report, token);
        SongClipInspectionFeed.For(attempt)?.Story(story);
        SongClipPlannerSession? session = null;
        async Task<VideoStructuredAnswer> Generate(string system, string body, object schema, int maxTokens, CancellationToken ct)
        {
            session ??= await SongClipPlannerModel.OpenForPlanningAsync(attempt, report, ct, plannerId);
            return await session.GenerateAsync(system, body, schema, maxTokens, ct);
        }

        try
        {
            var production = await MakeBoardAsync(folder, story, attempt, analysis,
                plannerId ?? SongClipPlannerModel.ModelIdFor(attempt), Generate, report, token);
            var fingerprint = SongClipMontageProtocol.Hash(new { input, production });
            var plan = await SongClipMontagePlanning.EnsureCoreAsync(attempt, job, production.Board.Analysis, fingerprint,
                (system, body, schema, ct) => Generate(system, body, schema, SongClipPlannerRecovery.Reserve(body), ct),
                report, token, growBatches: true, plannerId: plannerId, translate: Generate, direction: production);
            SongClipDirectionFiles.Write(Path.Combine(folder, "render.json"), plan.InputHash, production);
            return plan;
        }
        finally { if (session is not null) await session.DisposeAsync(); }
    }

    internal static async Task<SongClipDirectionProduction> RenderInputAsync(SongClipAttempt attempt,
        SongClipStore store, SongClipMontagePlan plan, CancellationToken token)
    {
        var production = await SongClipDirectionFiles.ReadAsync<SongClipDirectionProduction>(
            Path.Combine(AutoFolder(attempt, store), "render.json"), plan.InputHash, token);
        if (SongClipMontageProtocol.InputHash(attempt, production.Board.Analysis) != plan.InputHash)
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        return production;
    }

    internal IEnumerable<OutputModelUse> Models(SongClipAttempt attempt) =>
        SongClipDirectionReference.Models(attempt).Append(Story.Model).Append(Board.Model).Distinct();

    // A cutaway may have a performer picture left over in the index list. An explicit
    // marker still requires normal validation or repair. Never edit approved/user text.
    internal static SongClipMontageShot ResolveCutaway(SongClipMontageShot shot, SongClipReferenceRole[]? roles)
    {
        if (shot.PerformerVisible || roles is null || shot.ReferenceIndices.Length == 0
            || string.IsNullOrEmpty(shot.Prompt)
            || !shot.ReferenceIndices.SequenceEqual(shot.ReferenceIndices.Distinct().Order())) return shot;
        var named = SongClipSubjectVariants.Markers().Matches(shot.Prompt)
            .Select(SongClipSubjectVariants.SourceIndex).ToHashSet();
        var keep = shot.ReferenceIndices.Where(index => named.Contains(index)
            || !roles.Any(role => role.Index == index && role.Kind == "performer")).ToArray();
        return keep.Length == shot.ReferenceIndices.Length ? shot : shot with { ReferenceIndices = keep };
    }

    // Apply reference constraints after a possible user edit. Do not copy the history into H3 prompts.
    internal static SongClipMontagePlan ForRender(SongClipAttempt attempt, SongClipMontagePlan plan)
    {
        if (!attempt.NewDirection) return plan;
        return plan with { Shots = plan.Shots.Select(shot =>
        {
            var instruction = SongClipDirectionReference.H3(attempt, shot);
            return string.IsNullOrWhiteSpace(instruction) ? shot :
                shot with { Prompt = shot.Prompt + " " + instruction.Trim() };
        }).ToArray() };
    }
}
