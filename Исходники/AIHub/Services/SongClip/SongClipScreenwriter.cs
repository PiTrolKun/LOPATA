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
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipMontageSlot[]? OriginalSlots { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipDirectionBoard.Prepared? ScoreBoard { get; init; }

    internal Task<SongClipMontagePlan> ValidateAsync(SongClipAttempt attempt, SongClipStore store, CancellationToken token)
        => ValidateWithSourceAsync(attempt, store, token, SongClipScreenwriter.SourceBindingAsync);

    internal Task<SongClipMontagePlan> ValidateForArchiveAsync(SongClipAttempt attempt, SongClipStore store, CancellationToken token)
        => ValidateWithSourceAsync(attempt, store, token, SongClipPortableCheckpoint.SourceBindingAsync);

    private async Task<SongClipMontagePlan> ValidateWithSourceAsync(SongClipAttempt attempt, SongClipStore store,
        CancellationToken token, Func<SongClipAttempt, SongClipStore, SongClipMontageAnalysis, CancellationToken, Task<string>> binding)
    {
        var source = OriginalSlots is null ? Analysis : Analysis with { Slots = OriginalSlots };
        if (!SongClipModes.IsDeno(attempt) || !SceneModels.All(SongClipMontageProtocol.KnownModel)
            || source.Slots is not { Length: > 0 } || Analysis.Slots is not { Length: > 0 }
            || Analysis.Slots.Length > source.Slots.Length
            || SourceBinding != await binding(attempt, store, source, token))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        if (OriginalSlots is not null) SongClipSceneTiming.Validate(Analysis);
        if (ScoreBoard is { } board)
        {
            if (!attempt.NewDirection || SongClipMontageProtocol.Hash(board.Analysis) != SongClipMontageProtocol.Hash(source))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            board.Validate(source);
            if (!SongClipScoreMemory.Enabled(board)) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        }
        var plan = SongClipMontageProtocol.Validate(Plan, attempt, Analysis, allowEditedPrompts: true, englishPrompts: EnglishPrompts);
        return SongClipDeno.IsSituational(attempt) ? SongClipSceneTurbo.Validate(plan) : plan;
    }
}

internal sealed record SongClipSceneRevision(string Text, OutputModelUse? Model)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipSceneBindings? Bindings { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChineseText { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RussianText { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OutputModelUse? RussianModel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OutputModelUse[]? RelatedModels { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OutputModelUse[]? RelatedRussianModels { get; init; }

    internal IEnumerable<OutputModelUse> EnglishModels => (RelatedModels ?? []).Prepend(Model).OfType<OutputModelUse>();
    internal IEnumerable<OutputModelUse> RussianModels => (RelatedRussianModels ?? []).Prepend(RussianModel).OfType<OutputModelUse>();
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
        if (revision.Bindings is null && Current.Bindings is { } bindings)
            revision = revision with { Bindings = bindings };
        if (revision == Current) return;
        Revisions.RemoveRange(Position + 1, Revisions.Count - Position - 1);
        Revisions.Add(revision);
        Position = Revisions.Count - 1;
    }
}

internal sealed partial class SongClipScriptVersion
{
    private bool _checkedSavedProse;

    public List<SongClipScoreChange> ScoreChanges { get; set; } = [];
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Model { get; init; }
    public SongClipMontagePlan? BasePlan { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipSettings? PlanningSettings { get; set; }
    public List<SongClipSceneHistory> Scenes { get; init; } = [];
    public bool Complete { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reasoning { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipTimingHistory? Timing { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipTimingRevision? MergedLayout { get; set; }

    internal bool HasAdjustedLayout => Timing is not null || MergedLayout is not null;
    internal int[] UnreviewedTiming => Timing?.Current.Unreviewed ?? MergedLayout?.Unreviewed ?? [];
    internal SongClipMontageSlot[] Slots(SongClipMontageAnalysis source) =>
        Timing?.Current.Slots ?? MergedLayout?.Slots ?? source.Slots;

    internal bool HasCompletePlan(SongClipMontageAnalysis source) =>
        Complete && Scenes.Count > 0 && Scenes.Count == BasePlan?.Shots.Length && Scenes.Count == Slots(source).Length;

    internal SongClipMontageShot[]? RevisedShots()
    {
        if (BasePlan is null) return null;
        return BasePlan.Shots.Take(Scenes.Count).Where(s =>
        {
            var revision = Scenes[s.Index - 1].Current;
            // Removing padding does not change the outcome of an earlier scene.
            return revision.Bindings is not null || revision.Text != s.Prompt
                && revision.Text != SongClipGeneratedProse.WithoutQuoteTail(s.Prompt);
        }).Select(s => CurrentShot(s.Index)).ToArray();
    }

    internal void AcceptPrefix(SongClipMontagePlan plan)
    {
        // A replay of persisted groups may arrive after a manual edit. Keep the revision history.
        // The last group can also have been saved just before the editor itself was closed.
        if (!Complete && !_checkedSavedProse && BasePlan is not null && plan.Shots.Length >= Scenes.Count)
        {
            for (var i = 0; i < Scenes.Count; ++i)
                SongClipGeneratedProse.RecoverTail(Scenes[i], plan.Shots[i].Prompt);
            _checkedSavedProse = true;
        }
        if (plan.ScoreChanges is { } journal)
            ScoreChanges.AddRange(journal.Where(edit => edit.Scene > Scenes.Count && edit.Scene <= plan.Shots.Length));
        foreach (var shot in plan.Shots.Skip(Scenes.Count))
            Scenes.Add(new() { Revisions = [plan.TranslatedScenes?.GetValueOrDefault(shot.Index) ?? new(shot.Prompt, plan.Assistants[0])] });
        if (BasePlan is null || BasePlan.Shots.Length <= plan.Shots.Length)
            BasePlan = plan.TranslatedScenes is null && plan.ScoreChanges is null ? plan : plan with { TranslatedScenes = null, ScoreChanges = null };
    }

    internal SongClipMontageShot CurrentShot(int scene)
    {
        var index = scene - 1;
        var original = BasePlan?.Shots[index] ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var revision = Scenes[index].Current;
        var shot = original with { Prompt = revision.Text };
        if (revision.Bindings is { } links)
            shot = shot with { ReferenceIndices = links.ReferenceIndices, PerformerVisible = links.PerformerVisible };
        return Timing?.Current.Slots[index] is { } slot
            ? shot with { StartSeconds = slot.StartSeconds, DurationSeconds = slot.DurationSeconds } : shot;
    }

    internal SongClipMontagePlan CurrentPlan()
    {
        var plan = BasePlan ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var shots = Enumerable.Range(1, plan.Shots.Length).Select(CurrentShot).ToArray();
        // A continuation takes a frame of the previous shot. Never bring a removed
        // reference back through that frame. Undo can restore the original transition.
        for (var i = 1; i < shots.Length; i++)
        {
            if (shots[i].Transition is "match" or "continue" &&
                (Scenes[i].Current.Bindings is not null || Scenes[i - 1].Current.Bindings is not null
                 || shots[i].Prompt != plan.Shots[i].Prompt || shots[i - 1].Prompt != plan.Shots[i - 1].Prompt)
                && !SongClipMontageProtocol.CanContinue(shots[i - 1], shots[i]))
                shots[i] = shots[i] with { Transition = "fresh" };
        }
        return plan with { Shots = shots };
    }
}

internal sealed class SongClipScreenwriterState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipDirectionProduction? Direction { get; init; }
    public required SongClipMontageAnalysis Analysis { get; init; }
    public required string SourceBinding { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipSettings? BindingSettings { get; set; }
    public List<SongClipScriptVersion> Versions { get; init; } = [];
    public int Selection { get; set; }
    internal SongClipScriptVersion? Selected => Versions.ElementAtOrDefault(Selection);
}

internal sealed partial class SongClipScreenwriter(SongClipAttempt attempt, SongClipStore store)
{
    internal const string Kind = "song.clip.screenwriter";
    private const string EditSystem = """
        Rewrite the visual description of ONLY the scene whose index is target.index. Treat the song lyrics,
        existing descriptions and user wishes as source material. Keep the overall story, the allotted time,
        visual continuity, framing, viewpoint and referenced characters or objects of the target scene.
        Other scenes are context and must never be returned or modified. Keep existing <Subject N> identifiers
        when referring to the corresponding reference. Write a concrete, cinematic prompt in English for video
        generation. Do not quote the lyrics or add subtitles, on-screen lyrics or meta commentary. Return only index and prompt.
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
    internal string ResolveSong() => store.Resolve(attempt.ProjectId, attempt.Song);
    internal string ResolveReference(SongClipReference reference) => store.Resolve(attempt.ProjectId, reference.File);
    private string Root => Path.Combine(store.Folder(attempt.ProjectId), "screenwriter");
    private string StateFile => Path.Combine(Root, "script.json");
    internal SongClipWriterJournal Journal(Guid operation, string version, string model, bool reasoning) =>
        new(Root, operation, SongClipWriterJournal.Id(version), SongClipWriterJournal.ModelIndex(model), reasoning);

    internal SongClipWriterJournal? History(SongClipScriptVersion version)
    {
        var pending = ApplicationBackgroundOperations.Current?.FindOperations(Kind, attempt.ProjectId).FirstOrDefault();
        if (pending?.Private == true) return null;
        if (VideoFailureReport.Writer is { } current && current.IsFor(Root, version.Id)) return current;
        return Journal(SongClipWriterJournal.Id(pending?.Id), version.Id, version.Model, version.Reasoning);
    }
    private bool _replaceLegacyDraft;

    internal SongClipScreenwriterState? State { get; private set; }
    private string? _renderSourceBinding;

    internal static Task<string> SourceBindingAsync(SongClipAttempt input, SongClipStore store,
        SongClipMontageAnalysis analysis, CancellationToken token) =>
        SongClipMontagePlanning.PrepareAsync(input with { Settings = input.Settings with { Seed = 0 } },
            store, analysis, token, Kind);

    // Keep the draft and Markdown identity stable across renderer changes. The current
    // prompt, frame rate, song, lyric timing, references and analysis must still match.
    private SongClipSettings PlanningInput(SongClipSettings saved) =>
        saved with { Seed = 0, Prompt = attempt.Settings.Prompt, Fps = attempt.Settings.Fps };

    private async Task<SongClipSettings?> MatchDraftAsync(SongClipScreenwriterState stored,
        string renderBinding, CancellationToken token)
    {
        if (stored.SourceBinding == renderBinding) return PlanningInput(attempt.Settings);
        var saved = stored.BindingSettings;
        if (saved is null && attempt.Settings.Deno?.UltraProfile is not null
            && File.Exists(Path.Combine(store.Folder(attempt.ProjectId), "project.json")))
            saved = store.Load(attempt.ProjectId).LegacySettings;
        if (saved?.Motion.Mode != SongClipDeno.Mode || !SongClipModes.IsDeno(attempt)) return null;

        async Task<bool> Matches(SongClipSettings settings) => stored.SourceBinding ==
            await SourceBindingAsync(attempt with { Settings = settings }, store, stored.Analysis, token);
        var original = PlanningInput(saved);
        if (await Matches(original)) return original;
        // SelectStartAttempt supplies Gentle for new work without rewriting the legacy draft.
        if (stored.BindingSettings is null && original.Deno?.LipSync is null)
        {
            original.Deno = (original.Deno ?? new()) with { LipSync = SongClipLipSync.Gentle };
            if (await Matches(original)) return original;
        }
        return null;
    }

    internal async Task TryLoadAsync(CancellationToken token)
    {
        if (State is not null || !File.Exists(StateFile)) return;
        var stored = JsonSerializer.Deserialize<SongClipScreenwriterState>(await File.ReadAllTextAsync(StateFile, token))
            ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        // A legacy plan has no Filmier story or storyboard. Keep the old file untouched
        // until a replacement is ready, even if the user cancels or stops during analysis.
        _replaceLegacyDraft = attempt.NewDirection && stored.Direction is null;
        if (_replaceLegacyDraft) return;
        var renderBinding = await SourceBindingAsync(attempt, store, stored.Analysis, token);
        var original = await MatchDraftAsync(stored, renderBinding, token);
        if (original is null) return;
        if (attempt.NewDirection)
        {
            if (stored.Direction is not { } direction ||
                SongClipMontageProtocol.Hash(direction.Board.Analysis) != SongClipMontageProtocol.Hash(stored.Analysis))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            direction.Story.Validate(await SongClipDirectionStory.InputKeyAsync(attempt, store, token), true);
            direction.Board.Validate(stored.Analysis);
        }
        foreach (var version in stored.Versions)
        {
            ValidateSavedBindings(version);
            ValidateScoreJournal(version);
            if (version.MergedLayout is { } layout)
                ValidateTiming(stored.Analysis, version, layout);
            if (version.Timing is not { } timing) continue;
            if (timing.Previous is not { Length: > 0 }) throw InvalidTiming();
            ValidateTiming(stored.Analysis, version, timing.Current);
        }
        if (stored.BindingSettings is null)
        {
            // Migrate once, only after validating the old binding and edited scene boundaries.
            stored.BindingSettings = original;
            token.ThrowIfCancellationRequested();
            SongClipStore.Atomic(StateFile, stored);
        }
        _renderSourceBinding = renderBinding;
        State = stored;
    }

    internal async Task PrepareAsync(Action<double, string> report, CancellationToken token)
    {
        await TryLoadAsync(token);
        if (State is not null) return;
        if (attempt.NewDirection) throw new InvalidOperationException("SongClip.Direction.Pending");
        Directory.CreateDirectory(Root);
        var job = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        var analysis = await H3MontageRunner.AnalyzeForScreenwriterAsync(attempt, store, job, report, token);
        State = new()
        {
            Analysis = analysis, SourceBinding = await SourceBindingAsync(attempt, store, analysis, token),
            BindingSettings = PlanningInput(attempt.Settings)
        };
        Save();
    }

    internal void Save()
    {
        if (State is not { } state) return;
        if (_replaceLegacyDraft)
        {
            File.Copy(StateFile, Path.Combine(Root, $"script.before-direction-{Guid.NewGuid():N}.json"));
            _replaceLegacyDraft = false;
        }
        SongClipStore.Atomic(StateFile, state);
    }

    internal void SaveRevisions(SongClipScriptVersion version, IReadOnlyList<(int Scene, SongClipSceneRevision Revision)> revisions)
    {
        if (revisions.Count == 0) return;
        var changes = revisions.Select(edit =>
        {
            var index = edit.Scene - 1;
            var previous = version.Scenes[index];
            var updated = new SongClipSceneHistory { Revisions = [.. previous.Revisions], Position = previous.Position,
                TurboOverride = previous.TurboOverride };
            updated.Add(edit.Revision);
            if (attempt.NewDirection && previous.Current.Text != updated.Current.Text)
            {
                var shot = version.CurrentShot(edit.Scene) with { Prompt = updated.Current.Text };
                if (updated.Current.Bindings is { } links)
                    shot = shot with { ReferenceIndices = links.ReferenceIndices, PerformerVisible = links.PerformerVisible };
                SongClipMontageProtocol.ValidateEditedShot(shot, version.BasePlan!.ReferenceRoles);
                CheckStaging(version, shot);
            }
            return (index, previous, updated);
        }).ToArray();
        foreach (var (index, _, updated) in changes) version.Scenes[index] = updated;
        try { Save(); }
        catch
        {
            foreach (var (index, previous, _) in changes) version.Scenes[index] = previous;
            throw;
        }
        foreach (var (index, previous, _) in changes)
            History(version)?.Revision(SongClipWriterJournal.Action.SaveEdit, version, index + 1, previous.Position);
    }

    private void CheckStaging(SongClipScriptVersion version, SongClipMontageShot shot)
    {
        SongClipSceneCast.Check(attempt, shot);
        if (State is { Direction.Board.VocalPolicy: not null } state)
            SongClipVocalFrame.Validate(attempt, state.Direction.Board, shot, version.Slots(state.Analysis)[shot.Index - 1]);
    }

    internal async Task GenerateAsync(SongClipScriptVersion version, SongClipScreenwriterModel model,
        Action<double, string> progress, Action<SongClipMontagePlan> accepted, Action<int, int> working, CancellationToken token)
    {
        var state = State ?? throw new InvalidOperationException();
        var job = RuntimeFileAudit.Contained(Root, Guid.ParseExact(version.Id, "N").ToString("N"));
        Directory.CreateDirectory(job);
        // A new version sees today's frame format. A partial version must replay the
        // exact planning input whose hash is stored in its completed batches.
        if (version.PlanningSettings is null && version.BasePlan is null
            && !Directory.EnumerateFileSystemEntries(job).Any() && PlanningInput(attempt.Settings) != state.BindingSettings)
        {
            version.PlanningSettings = PlanningInput(attempt.Settings);
            Save();
        }
        var input = attempt with { Settings = PlanningInput(version.PlanningSettings ?? state.BindingSettings ?? attempt.Settings) };
        var binding = state.Direction is null ? SongClipMontageProtocol.Hash(new { state.SourceBinding, version.Model })
            : SongClipMontageProtocol.Hash(new { state.SourceBinding, version.Model, state.Direction });
        await SongClipMontagePlanning.EnsureCoreAsync(input, job, state.Analysis, binding,
            (system, body, schema, ct) => model.GenerateAsync(system, body, schema, SongClipPlannerRecovery.Reserve(body), ct, version.Reasoning),
            progress, token, prepareStory: true, growBatches: true, acceptedPrefix: accepted, workingRange: working,
            plannerId: version.Model, englishPrompts: true,
            translate: (system, body, schema, reserve, ct) => model.GenerateAsync(system, body, schema, reserve, ct),
            direction: state.Direction, latestRevisions: version.RevisedShots,
            revisionPosition: index => version.Scenes.ElementAtOrDefault(index - 1)?.Position ?? -1);
    }

    internal async Task<SongClipSceneRevision> EditAsync(SongClipMontagePlan plan, int index, string wishes,
        SongClipScreenwriterModel model, CancellationToken token, bool reasoning = false)
    {
        var offset = index - 1;
        var target = plan.Shots[offset];
        var source = Lyrics;
        var slot = new SongClipMontageSlot(index, target.StartSeconds, target.StartSeconds + target.DurationSeconds);
        var direction = SongClipVocalDirection.For(source, slot);
        var writer = State?.Direction?.Board is { } board && SongClipScoreMemory.Enabled(board)
            ? SongClipScoreWriter.For(board, slot, State.Selected?.RevisedShots(), attempt) : null;
        var relevantLyrics = SongClipSceneTiming.Lines(source, slot).Concat(target.LyricAnchors).Distinct().ToArray();
        string Body(bool full) => JsonSerializer.Serialize(new
        {
            target, wishes, creativeDirection = attempt.Settings.Prompt,
            vocalDirection = writer is null ? direction.Instruction : direction.ScoreInstruction, plan.GlobalStyle, plan.ReferenceRoles,
            lyrics = full ? source.Lines : relevantLyrics,
            context = full ? plan.Shots : plan.Shots.Where(shot => Math.Abs(shot.Index - index) == 1).ToArray()
        });
        var repairDraft = new SongClipDraftRepair(target);
        SongClipRecovery.Current?.Work("writer", index, plan.Shots.Length);
        bool repairing = false;
        string Context(bool full) => repairDraft.Input(writer?.Input(Body(full)) ?? Body(full), repairing,
            plan.ReferenceRoles, offset > 0 ? plan.Shots[offset - 1] : null, index);
        var schema = writer?.Schema(EditSchema, edit: true) ?? EditSchema;
        int replyBudget = writer is null ? 1600 : Math.Min(4096, 1600 + 320 * writer.Score.Phases.Length);
        var system = EditSystem + "\n" + (writer is null ? SongClipVocalDirection.Rules :
            SongClipVocalDirection.ScoreRules + "\n" + SongClipScoreWriter.Rules);
        if (State?.Direction is { } film)
            system += "\n" + SongClipDirectionProduction.Instructions + "\n" + film.Context(attempt, [slot])
                + "\nPrioritize the user's current revision for this shot while respecting the cast.";
        // A single-scene rewrite bypasses the batch planner. Give a malformed field
        // one targeted retry before reporting failure, without committing either draft.
        async Task<SongClipSceneRevision> RewriteAsync(string instructions)
        {
            VideoStructuredAnswer answer;
            var format = schema;
            if (writer is not null && repairing)
                (instructions, format) = repairDraft.Review(instructions, schema, writer.Score.Phases.Length, plan.ReferenceRoles);
            try { answer = await model.GenerateAsync(instructions, Context(true), format, replyBudget, token, reasoning); }
            catch (VideoStructuredContextException)
            { answer = await model.GenerateAsync(instructions, Context(false), format, replyBudget, token, reasoning); }
            repairDraft.Remember(answer.Text);
            repairDraft.Audit(repairing ? 2 : 1, plan.ReferenceRoles, offset > 0 ? plan.Shots[offset - 1] : null, index);
            var raw = answer.Text;
            if (writer is not null && !answer.IsPartial)
                answer = answer with { Text = writer.Assemble(repairDraft.WithoutReview(raw), edit: true, vocals: direction) };
            var revision = await ReadEditAsync(answer, target, plan.ReferenceRoles, source,
                (request, body, format, reserve, ct) => model.GenerateAsync(request, body, format, reserve, ct), token,
                scored: writer is not null);
            repairDraft.CheckReview(raw, target with { Prompt = revision.Text }, plan.ReferenceRoles);
            SongClipSceneCast.Check(attempt, target with { Prompt = revision.Text });
            SongClipVocalFrame.Validate(attempt, State?.Direction?.Board, target with { Prompt = revision.Text }, slot);
            return revision;
        }

        async Task<SongClipSceneRevision> LoggedRewriteAsync(string instructions)
        {
            var journal = VideoFailureReport.Writer;
            var pass = repairing ? 2 : 1;
            journal?.Record(SongClipWriterJournal.Action.Request, index, 1, pass);
            try { return await RewriteAsync(instructions); }
            catch (Exception error) when (SongClipPlannerIssue.From(error) is not null)
            {
                journal?.Reject(error, scene: index, count: 1, pass: pass);
                throw;
            }
        }

        try { return await LoggedRewriteAsync(system); }
        catch (Exception error) when (SongClipPlannerRecovery.IsRecoverableReply(error))
        {
            token.ThrowIfCancellationRequested();
            if (!SongClipRecovery.BeginRepair(error)) throw;
            repairing = true;
            return await LoggedRewriteAsync(system + "\n" + SongClipDraftRepair.Rules + "\n"
                + (error.Data[SongClipPlannerRecovery.RepairInstruction] as string ?? "Check the required fields."));
        }
    }

    internal static async Task<SongClipSceneRevision> ReadEditAsync(VideoStructuredAnswer answer, SongClipMontageShot target,
        SongClipReferenceRole[]? roles, SongClipLyricSource source,
        Func<string, string, object, int, CancellationToken, Task<VideoStructuredAnswer>> generate, CancellationToken token,
        bool scored = false)
    {
        var index = target.Index;
        var slot = new SongClipMontageSlot(index, target.StartSeconds, target.StartSeconds + target.DurationSeconds);
        using var json = JsonDocument.Parse(answer.Text);
        var value = json.RootElement;
        if (answer.IsPartial)
            throw SongClipPlannerIssue.Error(SongClipPlannerRule.IncompleteJson, index, SongClipPlannerField.Reply);
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2)
            throw SongClipPlannerIssue.Error(SongClipPlannerRule.Schema, index, SongClipPlannerField.Reply);
        if (!value.TryGetProperty("index", out var returnedIndex) || returnedIndex.ValueKind != JsonValueKind.Number
            || !returnedIndex.TryGetInt32(out var id) || id != index)
            throw SongClipPlannerIssue.Error(SongClipPlannerRule.WrongOrder, index, SongClipPlannerField.Index);
        if (!value.TryGetProperty("prompt", out var prompt) || prompt.ValueKind != JsonValueKind.String)
            throw SongClipPlannerIssue.Error(SongClipPlannerRule.WrongType, index);
        var text = SongClipGeneratedProse.CheckQuotes(prompt.GetString()!.Trim());
        text = SongClipSubjectSyntax.Draft(text, target.ReferenceIndices, index);
        text = SongClipMontageProtocol.SeparateQuotedLyrics(text, SongClipMontageProtocol.Anchors(source, slot));
        var translated = await SongClipScenePromptTranslation.TranslateAsync(target with { Prompt = text }, roles, source,
            answer.Model, generate, token);
        text = translated?.Text ?? text;
        if (target.PerformerVisible && !scored) text = SongClipVocalDirection.For(source, slot).CheckDraft(index, text, retry: true);
        SongClipMontageProtocol.ValidateEditedShot(target with { Prompt = text }, roles);
        SongClipScreenwriterTranslation.RequireEnglish(text);
        return translated is null ? new(text, answer.Model) : translated with { Text = text };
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
        if (!version.HasCompletePlan(state.Analysis)
            || version.Scenes.Any(scene => scene.PendingRussian is not null))
            throw new InvalidOperationException("SongClip.PlanNotReady");
        var analysis = version.HasAdjustedLayout ? state.Analysis with { Slots = version.Slots(state.Analysis) } : state.Analysis;
        if (version.HasAdjustedLayout) SongClipSceneTiming.Validate(analysis);
        var plan = CurrentPlan(version) with { InputHash = SongClipMontageProtocol.InputHash(attempt, analysis) };
        plan = SongClipMontageProtocol.Validate(plan, attempt, analysis, allowEditedPrompts: true, englishPrompts: true);
        foreach (var shot in plan.Shots)
        {
            SongClipSubjectSyntax.Check(shot.Prompt, shot.Index);
            SongClipSceneCast.Check(attempt, shot);
        }
        SongClipVocalFrame.Validate(attempt, state.Direction?.Board, plan, analysis);
        if (SongClipDeno.IsSituational(attempt))
            plan = plan with { Shots = plan.Shots.Select((shot, index) => shot with
                { SceneAcceleration = SongClipSceneTurbo.Choose(shot, version.Scenes[index].TurboOverride) }).ToArray() };
        var models = version.Scenes.SelectMany(scene => scene.Current.EnglishModels)
            .Concat(state.Direction?.Models(attempt) ?? []).Distinct().ToArray();
        return attempt with { InspectionNotes = state.Direction?.Story is { Approved: true } story
                ? new(story.Text, new Dictionary<int, string>()) : null,
            ApprovedScript = new(analysis, plan, _renderSourceBinding ?? state.SourceBinding, models)
            { EnglishPrompts = true, OriginalSlots = version.HasAdjustedLayout ? state.Analysis.Slots : null,
                ScoreBoard = attempt.NewDirection && state.Direction?.Board is { } board && SongClipScoreMemory.Enabled(board) ? board : null } };
    }
}
