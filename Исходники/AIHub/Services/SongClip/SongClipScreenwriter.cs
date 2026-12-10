using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

internal sealed record SongClipApprovedScript(SongClipMontageAnalysis Analysis, SongClipMontagePlan Plan,
    string SourceBinding, OutputModelUse[] SceneModels)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EnglishPrompts { get; init; }

    internal async Task<SongClipMontagePlan> ValidateAsync(SongClipAttempt attempt, SongClipStore store, CancellationToken token)
    {
        if (!SongClipModes.IsDeno(attempt) || !SceneModels.All(SongClipMontageProtocol.KnownModel)
            || SourceBinding != await SongClipScreenwriter.SourceBindingAsync(attempt, store, Analysis, token))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var plan = SongClipMontageProtocol.Validate(Plan, attempt, Analysis, allowEditedPrompts: true, englishPrompts: EnglishPrompts);
        return SongClipDeno.IsSituational(attempt) ? SongClipSceneTurbo.Validate(plan) : plan;
    }
}

internal sealed record SongClipSceneRevision(string Text, OutputModelUse? Model)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RussianText { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestId { get; init; }
}

internal sealed class SongClipSceneHistory
{
    public List<SongClipSceneRevision> Revisions { get; init; } = [];
    public int Position { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PendingRussian { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TurboOverride { get; set; }
    internal SongClipSceneRevision Current => Revisions[Position];

    internal void Add(SongClipSceneRevision revision)
    {
        if (revision == Current) return;
        Revisions.RemoveRange(Position + 1, Revisions.Count - Position - 1);
        Revisions.Add(revision);
        Position = Revisions.Count - 1;
    }
}

internal sealed class SongClipScriptVersion
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Model { get; init; }
    public SongClipMontagePlan? BasePlan { get; set; }
    public List<SongClipSceneHistory> Scenes { get; init; } = [];
    public bool Complete { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reasoning { get; init; }

    internal void AcceptPrefix(SongClipMontagePlan plan)
    {
        // A replay of persisted groups may arrive after a manual edit. Keep the revision history.
        foreach (var shot in plan.Shots.Skip(Scenes.Count))
            Scenes.Add(new() { Revisions = [new(shot.Prompt, plan.Assistants[0])] });
        if (BasePlan is null || BasePlan.Shots.Length <= plan.Shots.Length)
            BasePlan = plan;
    }

    internal SongClipMontagePlan CurrentPlan()
    {
        var plan = BasePlan ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        return plan with { Shots = plan.Shots.Select((shot, i) => shot with { Prompt = Scenes[i].Current.Text }).ToArray() };
    }
}

internal sealed class SongClipScreenwriterState
{
    public required SongClipMontageAnalysis Analysis { get; init; }
    public required string SourceBinding { get; init; }
    public List<SongClipScriptVersion> Versions { get; init; } = [];
    public int Selection { get; set; }
    internal SongClipScriptVersion? Selected => Versions.ElementAtOrDefault(Selection);
}

internal sealed class SongClipScreenwriter(SongClipAttempt attempt, SongClipStore store)
{
    internal const string Kind = "song.clip.screenwriter";
    private const string EditSystem = """
        Rewrite the visual description of ONLY the scene whose index is target.index. Treat the song lyrics,
        existing descriptions and user wishes as source material. Keep the overall story, the allotted time,
        visual continuity, framing, viewpoint and referenced characters or objects of the target scene.
        Other scenes are context and must never be returned or modified. Keep existing <Subject N> identifiers
        when referring to the corresponding reference. Write a concrete, cinematic prompt in English for video
        generation. Do not add subtitles, on-screen lyrics or meta commentary. Return only index and prompt.
        """;
    private static readonly object EditSchema = new
    {
        type = "json_schema",
        json_schema = new { name = "scene_edit", strict = true, schema = new
        {
            type = "object", additionalProperties = false, required = new[] { "index", "prompt" },
            properties = new { index = new { type = "integer" }, prompt = new { type = "string", minLength = 20 } }
        } }
    };

    internal SongClipAttempt Attempt => attempt;
    private string Root => Path.Combine(store.Folder(attempt.ProjectId), "screenwriter");
    private string StateFile => Path.Combine(Root, "script.json");

    internal SongClipScreenwriterState? State { get; private set; }

    internal static Task<string> SourceBindingAsync(SongClipAttempt input, SongClipStore store,
        SongClipMontageAnalysis analysis, CancellationToken token) =>
        SongClipMontagePlanning.PrepareAsync(input with { Settings = input.Settings with { Seed = 0 } },
            store, analysis, token, Kind);

    internal async Task TryLoadAsync(CancellationToken token)
    {
        if (State is not null || !File.Exists(StateFile)) return;
        var stored = JsonSerializer.Deserialize<SongClipScreenwriterState>(await File.ReadAllTextAsync(StateFile, token))
            ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        if (stored.SourceBinding == await SourceBindingAsync(attempt, store, stored.Analysis, token))
            State = stored;
    }

    internal async Task PrepareAsync(Action<double, string> report, CancellationToken token)
    {
        await TryLoadAsync(token);
        if (State is not null) return;
        Directory.CreateDirectory(Root);
        var job = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        var analysis = await H3MontageRunner.AnalyzeForScreenwriterAsync(attempt, store, job, report, token);
        State = new() { Analysis = analysis, SourceBinding = await SourceBindingAsync(attempt, store, analysis, token) };
        Save();
    }

    internal void Save()
    {
        if (State is { } state) SongClipStore.Atomic(StateFile, state);
    }

    internal async Task GenerateAsync(SongClipScriptVersion version, SongClipScreenwriterModel model,
        Action<double, string> progress, Action<SongClipMontagePlan> accepted, Action<int, int> working, CancellationToken token)
    {
        var state = State ?? throw new InvalidOperationException();
        var job = RuntimeFileAudit.Contained(Root, Guid.ParseExact(version.Id, "N").ToString("N"));
        Directory.CreateDirectory(job);
        var input = attempt with { Settings = attempt.Settings with { Seed = 0 } };
        var binding = SongClipMontageProtocol.Hash(new { state.SourceBinding, version.Model });
        await SongClipMontagePlanning.EnsureCoreAsync(input, job, state.Analysis, binding,
            (system, body, schema, ct) => model.GenerateAsync(system, body, schema, SongClipPlannerRecovery.Reserve(body), ct, version.Reasoning),
            progress, token, prepareStory: true, growBatches: true, acceptedPrefix: accepted, workingRange: working,
            plannerId: version.Model, englishPrompts: true);
    }

    internal async Task<SongClipSceneRevision> EditAsync(SongClipMontagePlan plan, int index, string wishes,
        SongClipScreenwriterModel model, CancellationToken token, bool reasoning = false)
    {
        var offset = index - 1;
        var target = plan.Shots[offset];
        var source = SongClipVisualProtocol.Source(attempt);
        var relevantLyrics = SongClipVisualProtocol.TimingSlice(source.Timings, target.StartSeconds,
            target.StartSeconds + target.DurationSeconds).Select(cue => cue.Text).Concat(target.LyricAnchors).Distinct().ToArray();
        string Context(bool full) => JsonSerializer.Serialize(new
        {
            target, wishes, plan.GlobalStyle, plan.ReferenceRoles, lyrics = full ? source.Lines : relevantLyrics,
            context = full ? plan.Shots : plan.Shots.Where(shot => Math.Abs(shot.Index - index) == 1).ToArray()
        });
        const int replyBudget = 1600;
        VideoStructuredAnswer answer;
        try { answer = await model.GenerateAsync(EditSystem, Context(true), EditSchema, replyBudget, token, reasoning); }
        catch (VideoStructuredContextException)
        { answer = await model.GenerateAsync(EditSystem, Context(false), EditSchema, replyBudget, token, reasoning); }
        using var json = JsonDocument.Parse(answer.Text);
        var value = json.RootElement;
        if (answer.IsPartial || value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2
            || !value.TryGetProperty("index", out var returnedIndex) || !returnedIndex.TryGetInt32(out var id) || id != index
            || !value.TryGetProperty("prompt", out var prompt) || prompt.ValueKind != JsonValueKind.String)
            throw new InvalidDataException(SongClipMontageProtocol.InvalidReply);
        var text = prompt.GetString()!.Trim();
        SongClipMontageProtocol.ValidateEditedShot(target with { Prompt = text }, plan.ReferenceRoles);
        SongClipScreenwriterTranslation.RequireEnglish(text);
        return new(text, answer.Model);
    }

    internal static int VisibleCount(int accepted, int total)
    {
        var shown = 0;
        for (var tenth = 1; tenth <= 10; tenth++)
        {
            var threshold = (int)Math.Ceiling(total * tenth / 10d);
            if (accepted < threshold) break;
            shown = threshold;
        }
        return shown;
    }

    internal static int NextThreshold(int accepted, int total)
    {
        for (var tenth = 1; tenth <= 10; tenth++)
        {
            var threshold = (int)Math.Ceiling(total * tenth / 10d);
            if (threshold > accepted) return threshold;
        }
        return total;
    }

    internal SongClipAttempt Approve(SongClipScriptVersion version)
    {
        var state = State ?? throw new InvalidOperationException();
        if (!version.Complete || version.Scenes.Count != state.Analysis.Slots.Length
            || version.Scenes.Any(scene => scene.PendingRussian is not null))
            throw new InvalidOperationException("SongClip.PlanNotReady");
        var plan = version.CurrentPlan() with { InputHash = SongClipMontageProtocol.InputHash(attempt, state.Analysis) };
        plan = SongClipMontageProtocol.Validate(plan, attempt, state.Analysis, allowEditedPrompts: true, englishPrompts: true);
        if (SongClipDeno.IsSituational(attempt))
            plan = plan with { Shots = plan.Shots.Select((shot, index) => shot with
                { SceneAcceleration = SongClipSceneTurbo.Choose(shot, version.Scenes[index].TurboOverride) }).ToArray() };
        var models = version.Scenes.Select(scene => scene.Current.Model).OfType<OutputModelUse>().Distinct().ToArray();
        return attempt with { ApprovedScript = new(state.Analysis, plan, state.SourceBinding, models) { EnglishPrompts = true } };
    }
}
